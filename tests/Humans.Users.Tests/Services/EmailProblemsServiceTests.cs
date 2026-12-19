using AwesomeAssertions;
using System.Net;
using DnsClient;
using DnsClient.Protocol;
using Humans.Users.Contracts;
using Humans.Users.Tests.Infrastructure;
using NodaTime;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Humans.Users.Services;

namespace Humans.Users.Tests.Services;

public sealed class EmailProblemsServiceTests : ServiceTestHarness
{
    private readonly IUserEmailService _userEmailService = Substitute.For<IUserEmailService>();
    private readonly IUserManagement _userService = Substitute.For<IUserManagement>();
    private readonly ILookupClient _dns = Substitute.For<ILookupClient>();

    private readonly List<UserInfo> _allInfos = [];

    public EmailProblemsServiceTests()
        : base(Instant.FromUtc(2026, 5, 5, 12, 0))
    {
        _userService.GetAllUserInfosAsync(Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult<IReadOnlyCollection<UserInfo>>([.. _allInfos]));
    }

    private EmailProblemsService Sut => new(
        _userEmailService, _userService, Clock, _dns,
        NullLogger<EmailProblemsService>.Instance);

    private static UserEmail Email(Guid userId, string address,
        bool isVerified = true, bool isPrimary = false) =>
        new()
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Email = address,
            IsVerified = isVerified,
            IsPrimary = isPrimary,
        };

    private static Profile MakeProfile(Guid userId) =>
        new()
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            CreatedAt = Instant.FromUtc(2026, 1, 1, 0, 0),
            UpdatedAt = Instant.FromUtc(2026, 1, 1, 0, 0),
        };

    private static UserInfo MakeInfo(Guid userId, params UserEmail[] emails)
    {
        var user = new User
        {
            Id = userId,
            DisplayName = "Test User",
            PreferredLanguage = "en",
            CreatedAt = Instant.FromUtc(2026, 1, 1, 0, 0),
        };
        return UserInfoFactory.Create(
            user: user,
            userEmails: emails,
            externalLogins: [],
            profile: MakeProfile(userId),
            contactFields: [],
            profileLanguages: [],
            volunteerHistory: []);
    }

    private void AddInfo(UserInfo info)
    {
        _allInfos.Add(info);
        _userService.GetUserInfoAsync(info.Id, Arg.Any<CancellationToken>())
            .Returns(new ValueTask<UserInfo?>(info));
    }

    private void SetOrphans(params UserEmailOrphan[] orphans) =>
        _userEmailService.GetOrphanUserEmailsAsync(Arg.Any<CancellationToken>())
            .Returns(orphans);

    private void SetGhosts(params Guid[] ghostUserIds) =>
        _userService.GetLoginUsersWithoutEmailsAsync(Arg.Any<CancellationToken>())
            .Returns(ghostUserIds);

    [HumansFact]
    public async Task ScanAsync_ExcludesPerUserHygieneProblemsForTombstones()
    {
        // Per-user hygiene problems must not be reported for merge-source / GDPR-deleted tombstones:
        // their scrubbed sentinel emails (…@merged.local / …@deleted.local) yield only false
        // ZeroIsPrimary / Unverified positives.
        var liveId = Guid.NewGuid();
        AddInfo(MakeInfo(liveId, emails:
        [
            Email(liveId, "live@x.com", isVerified: true), // real ZeroIsPrimary problem
        ]));

        var mergedId = Guid.NewGuid();
        var mergedUser = new User
        {
            Id = mergedId,
            DisplayName = "Test User",
            PreferredLanguage = "en",
            CreatedAt = Instant.FromUtc(2026, 1, 1, 0, 0),
            MergedAt = Instant.FromUtc(2026, 2, 1, 0, 0),
            MergedToUserId = Guid.NewGuid(),
            State = UserState.Merged,
        };
        AddInfo(UserInfoStubHelpers.FromEntities(
            mergedUser,
            MakeProfile(mergedId),
            [Email(mergedId, "merged-1@merged.local", isVerified: false)]));

        var deletedId = Guid.NewGuid();
        var deletedUser = new User
        {
            Id = deletedId,
            DisplayName = "Deleted User",
            PreferredLanguage = "en",
            CreatedAt = Instant.FromUtc(2026, 1, 1, 0, 0),
            Email = $"deleted-{deletedId:N}@deleted.local",
            State = UserState.Deleted,
        };
        AddInfo(UserInfoStubHelpers.FromEntities(
            deletedUser,
            MakeProfile(deletedId),
            [Email(deletedId, "deleted-1@deleted.local", isVerified: false)]));

        SetOrphans();
        SetGhosts();

        var report = await Sut.ScanAsync();

        report.Problems.Should().NotContain(p => p.UserId == mergedId);
        report.Problems.Should().NotContain(p => p.UserId == deletedId);
        // The live account's hygiene problem is untouched.
        report.Problems.Should().Contain(p =>
            p.Kind == EmailProblemKind.ZeroIsPrimary && p.UserId == liveId);
    }

    [HumansFact]
    public async Task ScanAsync_TombstoneOrphanRows_AreKept()
    {
        // A UserEmail row or external login still pointing at a tombstone is real leftover data,
        // and this page is the only place an admin can clean it up: the tombstone suppression
        // covers per-user hygiene noise only.
        var mergedId = Guid.NewGuid();
        var mergedUser = new User
        {
            Id = mergedId,
            DisplayName = "Test User",
            PreferredLanguage = "en",
            CreatedAt = Instant.FromUtc(2026, 1, 1, 0, 0),
            MergedAt = Instant.FromUtc(2026, 2, 1, 0, 0),
            MergedToUserId = Guid.NewGuid(),
        };
        AddInfo(UserInfoStubHelpers.FromEntities(mergedUser, MakeProfile(mergedId)));

        var ghostId = Guid.NewGuid();
        var ghostUser = new User
        {
            Id = ghostId,
            DisplayName = "Test User",
            PreferredLanguage = "en",
            CreatedAt = Instant.FromUtc(2026, 1, 1, 0, 0),
            MergedAt = Instant.FromUtc(2026, 2, 1, 0, 0),
            MergedToUserId = Guid.NewGuid(),
        };
        AddInfo(UserInfoFixtures.FromUser(ghostUser));

        var orphanEmailId = Guid.NewGuid();
        SetOrphans(new UserEmailOrphan(mergedId, orphanEmailId, "leftover@merged.local"));
        SetGhosts(ghostId);

        var report = await Sut.ScanAsync();

        report.Problems.Should().Contain(p =>
            p.Kind == EmailProblemKind.OrphanUserEmail
            && p.UserId == mergedId
            && p.UserEmailId == orphanEmailId);
        report.Problems.Should().Contain(p =>
            p.Kind == EmailProblemKind.GhostExternalLogins && p.UserId == ghostId);
    }

    [HumansFact]
    public async Task EmptySnapshot_ReturnsEmptyReport()
    {
        SetOrphans();
        SetGhosts();

        var report = await Sut.ScanAsync();

        report.Problems.Should().BeEmpty();
    }

    [HumansFact]
    public async Task ScanAsync_MultiplePrimaries_AreDetected()
    {
        var userId = Guid.NewGuid();
        AddInfo(MakeInfo(userId, emails:
        [
            Email(userId, "a@x.com", isVerified: true, isPrimary: true),
            Email(userId, "b@x.com", isVerified: true, isPrimary: true),
        ]));
        SetOrphans();
        SetGhosts();

        var report = await Sut.ScanAsync();

        report.Problems.Should().ContainSingle(p =>
            p.Kind == EmailProblemKind.MultipleIsPrimary && p.UserId == userId);
    }

    [HumansFact]
    public async Task DetectsZeroIsPrimary_WhenUserHasVerifiedEmails()
    {
        var userId = Guid.NewGuid();
        AddInfo(MakeInfo(userId, emails:
        [
            Email(userId, "a@x.com", isVerified: true),
            Email(userId, "b@x.com", isVerified: true),
        ]));
        SetOrphans();
        SetGhosts();

        var report = await Sut.ScanAsync();

        report.Problems.Should().ContainSingle(p =>
            p.Kind == EmailProblemKind.ZeroIsPrimary && p.UserId == userId);
    }

    [HumansFact]
    public async Task ScanAsync_NoVerifiedEmails_SkipsZeroPrimaryFlag()
    {
        var userId = Guid.NewGuid();
        AddInfo(MakeInfo(userId, emails:
        [
            Email(userId, "a@x.com", isVerified: false),
        ]));
        SetOrphans();
        SetGhosts();

        var report = await Sut.ScanAsync();

        report.Problems.Should().NotContain(p => p.Kind == EmailProblemKind.ZeroIsPrimary);
    }

    [HumansFact]
    public async Task DetectsUnverifiedEmail_RegardlessOfFlags()
    {
        var userId = Guid.NewGuid();
        var unverified = Email(userId, "a@x.com", isVerified: false);
        AddInfo(MakeInfo(userId, emails: [unverified]));
        SetOrphans();
        SetGhosts();

        var report = await Sut.ScanAsync();

        report.Problems.Should().ContainSingle(p =>
            p.Kind == EmailProblemKind.Unverified
            && p.UserId == userId
            && p.UserEmailId == unverified.Id
            && p.Email == "a@x.com");
    }

    [HumansFact]
    public async Task ScanAsync_OrphanUserEmail_IsDetected()
    {
        var deadUserId = Guid.NewGuid();
        var emailId = Guid.NewGuid();
        SetOrphans(new UserEmailOrphan(deadUserId, emailId, "ghost@x.com"));
        SetGhosts();

        var report = await Sut.ScanAsync();

        report.Problems.Should().ContainSingle(p =>
            p.Kind == EmailProblemKind.OrphanUserEmail
            && p.UserEmailId == emailId
            && p.UserId == deadUserId
            && p.Email == "ghost@x.com");
    }

    [HumansFact]
    public async Task ScanAsync_GhostExternalLogin_IsDetected()
    {
        var ghostUserId = Guid.NewGuid();
        SetOrphans();
        SetGhosts(ghostUserId);

        var report = await Sut.ScanAsync();

        report.Problems.Should().ContainSingle(p =>
            p.Kind == EmailProblemKind.GhostExternalLogins && p.UserId == ghostUserId);
    }

    private void SetDns(string domain, QueryType type, ushort responseCode = 0, params DnsResourceRecord[] answers)
    {
        var response = Substitute.For<IDnsQueryResponse>();
        response.Header.Returns(new DnsResponseHeader(1, responseCode, 1, answers.Length, 0, 0));
        response.HasError.Returns(responseCode != 0);
        response.Answers.Returns(answers);
        _dns.QueryAsync(domain, type, Arg.Any<QueryClass>(), Arg.Any<CancellationToken>()).Returns(response);
    }

    private static MxRecord Mx(string domain, string exchange) =>
        new(new ResourceRecordInfo(domain, ResourceRecordType.MX, QueryClass.IN, 300, 0), 10, DnsString.Parse(exchange));

    private static ARecord A(string domain) =>
        new(new ResourceRecordInfo(domain, ResourceRecordType.A, QueryClass.IN, 300, 0), IPAddress.Loopback);

    private Guid AddLiveEmail(string address)
    {
        var id = Guid.NewGuid();
        AddInfo(MakeInfo(id, emails: [Email(id, address)]));
        return id;
    }

    [HumansFact]
    public async Task CheckMailDomainsAsync_NonExistentDomain_FlagsDomainNotFound()
    {
        var id = AddLiveEmail("ka@gnail.con");
        SetDns("gnail.con", QueryType.MX, responseCode: 3);

        var problems = await Sut.CheckMailDomainsAsync();

        problems.Should().ContainSingle().Which.Should().Match<EmailProblem>(p =>
            p.Kind == EmailProblemKind.DomainNotFound && p.UserId == id && p.Email == "ka@gnail.con");
    }

    [HumansFact]
    public async Task CheckMailDomainsAsync_DomainWithMx_NotFlagged()
    {
        AddLiveEmail("a@Example.org");
        SetDns("example.org", QueryType.MX, answers: Mx("example.org", "mx.example.org"));

        (await Sut.CheckMailDomainsAsync()).Should().BeEmpty();
    }

    [HumansFact]
    public async Task CheckMailDomainsAsync_NoMxButAddress_NotFlagged()
    {
        AddLiveEmail("a@example.org");
        SetDns("example.org", QueryType.MX);
        SetDns("example.org", QueryType.A, answers: A("example.org"));

        (await Sut.CheckMailDomainsAsync()).Should().BeEmpty();
    }

    [HumansFact]
    public async Task CheckMailDomainsAsync_NoRecords_FlagsNoMailServer()
    {
        AddLiveEmail("a@example.org");
        SetDns("example.org", QueryType.MX);
        SetDns("example.org", QueryType.A);
        SetDns("example.org", QueryType.AAAA);

        (await Sut.CheckMailDomainsAsync()).Should().ContainSingle()
            .Which.Kind.Should().Be(EmailProblemKind.DomainHasNoMailServer);
    }

    [HumansFact]
    public async Task CheckMailDomainsAsync_NullMx_FlagsNoMailServer()
    {
        AddLiveEmail("a@example.org");
        SetDns("example.org", QueryType.MX, answers: Mx("example.org", "."));

        (await Sut.CheckMailDomainsAsync()).Should().ContainSingle()
            .Which.Kind.Should().Be(EmailProblemKind.DomainHasNoMailServer);
    }

    [HumansFact]
    public async Task CheckMailDomainsAsync_LookupTimesOut_FlagsLookupFailed()
    {
        AddLiveEmail("a@example.org");
        _dns.QueryAsync("example.org", QueryType.MX, Arg.Any<QueryClass>(), Arg.Any<CancellationToken>())
            .Returns<IDnsQueryResponse>(_ => throw new DnsResponseException("timeout"));

        (await Sut.CheckMailDomainsAsync()).Should().ContainSingle()
            .Which.Kind.Should().Be(EmailProblemKind.DomainLookupFailed);
    }

    [HumansFact]
    public async Task CheckMailDomainsAsync_SharedDomain_QueriesOnceFlagsEach()
    {
        AddLiveEmail("a@gnail.con");
        AddLiveEmail("b@GNAIL.con");
        SetDns("gnail.con", QueryType.MX, responseCode: 3);

        (await Sut.CheckMailDomainsAsync()).Should().HaveCount(2);
        await _dns.Received(1).QueryAsync("gnail.con", QueryType.MX, Arg.Any<QueryClass>(), Arg.Any<CancellationToken>());
    }
}
