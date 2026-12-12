using AwesomeAssertions;
using Humans.Auth.Contracts;
using Humans.Base.Constants;
using Humans.Consent.Contracts;
using Humans.Consent.Services;
using Humans.Users.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NodaTime;
using NSubstitute;
using Xunit;

namespace Humans.Consent.Tests.Services;

public sealed class ConsentNotificationMetersTests : IDisposable
{
    private readonly IUserService _users = Substitute.For<IUserService>();
    private readonly IConsentService _consent = Substitute.For<IConsentService>();
    private readonly ISystemRoleService _roles = Substitute.For<ISystemRoleService>();
    private readonly ServiceProvider _localization = new ServiceCollection().AddLogging().AddLocalization().BuildServiceProvider();
    private readonly ConsentNotificationMeters _sut;

    public ConsentNotificationMetersTests()
    {
        _consent.GetConsentReviewsAsync(Arg.Any<CancellationToken>()).Returns(new Dictionary<Guid, ConsentReviewInfo>());
        _consent.GetConsentProgressAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(new ConsentProgress(0, []));
        _sut = new ConsentNotificationMeters(
            _users, _consent, _localization.GetRequiredService<IStringLocalizer<ConsentResource>>(), _roles);
    }

    public void Dispose() => _localization.Dispose();

    [HumansTheory]
    [InlineData(ConsentRoles.ConsentAdmin)]
    public async Task Reviewers_SeeThePendingCountExcludingApprovedMembers(string role)
    {
        var users = NeedsConsentReview(3);
        var approved = users.First().Id;
        _users.GetAllUserInfosAsync(Arg.Any<CancellationToken>()).Returns(users);
        _consent.GetConsentReviewsAsync(Arg.Any<CancellationToken>()).Returns(new Dictionary<Guid, ConsentReviewInfo>
        {
            [approved] = ConsentReviewInfo.None() with { Status = ConsentCheckStatus.Cleared, IsApproved = true },
        });

        var meters = await _sut.GetMetersAsync(Viewer(role));

        var meter = meters.Should().ContainSingle().Subject;
        meter.Title.Should().Be("Consent reviews pending");
        meter.Count.Should().Be(2);
        meter.ActionUrl.Should().Be("/Consent/ReviewQueue");
        meter.Audience.Should().Be("Consent Admins");
        meter.Priority.Should().Be(10);
    }

    [HumansFact]
    public async Task GetMeters_UnsignedVersion_MatchesBothPublicationPaths()
    {
        var viewer = Viewer();
        var id = Guid.NewGuid();
        _consent.GetConsentProgressAsync(viewer).Returns(new ConsentProgress(1, [id]));
        var meter = (await _sut.GetMetersAsync(viewer)).Should().ContainSingle().Subject;
        meter.Count.Should().Be(1);
        meter.PromptKeys.Should().Contain((ConsentNotificationSources.LegalDocumentPublished.Name, id.ToString()))
            .And.Contain((ConsentNotificationSources.ReConsentRequired.Name, id.ToString()));
    }

    [HumansTheory]
    [InlineData]
    [InlineData(RoleNames.Admin)]
    [InlineData(RoleNames.Board)]
    [InlineData("ShiftsAdmin")]
    public async Task Meters_OtherViewers_GetNone(params string[] roles)
    {
        var meters = await _sut.GetMetersAsync(Viewer(roles));

        meters.Should().BeEmpty();
        await _users.DidNotReceiveWithAnyArgs().GetAllUserInfosAsync();
    }

    [HumansFact]
    public async Task GetMeters_MultipleRoles_ShowsReviewQueueOnce()
    {
        _users.GetAllUserInfosAsync(Arg.Any<CancellationToken>()).Returns(NeedsConsentReview(1));

        var meters = await _sut.GetMetersAsync(Viewer(RoleNames.Admin, RoleNames.Board, ConsentRoles.ConsentAdmin));

        meters.Should().ContainSingle().Which.Title.Should().Be("Consent reviews pending");
    }

    [HumansFact]
    public async Task NothingPending_ShowsNoMeter()
    {
        _users.GetAllUserInfosAsync(Arg.Any<CancellationToken>()).Returns(Array.Empty<UserInfo>());

        var meters = await _sut.GetMetersAsync(Viewer(RoleNames.Admin, RoleNames.Board));

        meters.Should().BeEmpty();
    }

    private Guid Viewer(params string[] roles)
    {
        var id = Guid.NewGuid();
        _roles.IsUserAdminAsync(id, Arg.Any<CancellationToken>()).Returns(roles.Contains(RoleNames.Admin));
        _roles.IsUserBoardMemberAsync(id, Arg.Any<CancellationToken>()).Returns(roles.Contains(RoleNames.Board));
        foreach (var role in roles)
            _roles.HasActiveRoleAsync(id, role, Arg.Any<CancellationToken>()).Returns(true);
        return id;
    }

    private static IReadOnlyCollection<UserInfo> NeedsConsentReview(int count) =>
        Enumerable.Range(0, count).Select(_ => UserInfo.Create(
            user: new User
            {
                Id = Guid.NewGuid(),
                DisplayName = "U",
                PreferredLanguage = "en",
                CreatedAt = Instant.FromUtc(2026, 1, 1, 0, 0),
                BurnerName = "B",
                FirstName = "F",
                LastName = "L",
            },
            userEmails: [],
            externalLogins: [],
            profile: UserFixtures.Profile())).ToList();
}
