using AwesomeAssertions;
using Humans.Base.Interfaces;
using Humans.Didit.Contracts;
using Humans.Grants.Contracts;
using Humans.Settings.Contracts;
using Humans.YoungAdult.Services;
using Humans.Users.Contracts;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;

namespace Humans.YoungAdult.Tests;

/// <summary>The age rule at its edges, and what a finished Didit session leads to.</summary>
public sealed class YoungAdultServiceTests
{
    private static readonly LocalDate Today = new(2026, 12, 11);
    private static readonly LocalDate FirstDay = new(2027, 7, 7);
    private static readonly LocalDate Birth = new(2003, 5, 17);
    private static readonly Guid Member = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Someone = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid ProgramId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid EventId = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private const string SessionId = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";

    private readonly IDiditService _didit = Substitute.For<IDiditService>();
    private readonly IGrantService _grantReads = Substitute.For<IGrantService>();
    private readonly IGrantWrite _grants = Substitute.For<IGrantWrite>();
    private readonly ISettingsService _settings = Substitute.For<ISettingsService>();
    private readonly IUserService _users = Substitute.For<IUserService>();
    private readonly CapturingLogger<YoungAdultService> _logger = new();

    public YoungAdultServiceTests()
    {
        _grantReads.GetProgramSummariesAsync(Arg.Any<CancellationToken>()).Returns(
        [
            new GrantProgramSummary(ProgramId, "Young Adult", "2027", EventId, "young-adult", true),
        ]);
        _grantReads.GetActiveGrantsAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns([]);
        _settings.GetEventSettingsByIdAsync(EventId, Arg.Any<CancellationToken>()).Returns(new EventSettingsInfo(
            EventId, "2027", 2027, "Europe/Madrid", FirstDay, -14, 5, 8, new Dictionary<int, int>(), null, null));
        _grants.IssueAsync(Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<string?>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(new GrantIssueResult(Guid.NewGuid()));
    }

    private YoungAdultService NewService()
    {
        var zone = Substitute.For<IOrgTimeZone>();
        zone.Zone.Returns(DateTimeZoneProviders.Tzdb["Europe/Madrid"]);
        var clock = new FakeClock(Today.At(new LocalTime(12, 0)).InZoneStrictly(zone.Zone).ToInstant());
        return new YoungAdultService(_didit, _grantReads, _grants, _settings, _users, zone, clock, _logger);
    }

    private void DiditSays(Guid? userId, DiditStatus status, LocalDate? birth, bool nameMismatch = false) =>
        _didit.GetDecisionAsync(SessionId, Arg.Any<CancellationToken>())
            .Returns(new DiditDecision(SessionId, userId, status, birth, nameMismatch));

    [HumansFact]
    public void Judge_TurnsEighteenOnFirstDay_Qualifies() =>
        YoungAdultService.Judge(FirstDay.PlusYears(-18), FirstDay, Today).Should().Be(YoungAdultOutcome.Qualified);

    [HumansFact]
    public void Judge_TurnsEighteenDayAfterFirstDay_TooYoung() =>
        YoungAdultService.Judge(FirstDay.PlusYears(-18).PlusDays(1), FirstDay, Today).Should().Be(YoungAdultOutcome.TooYoung);

    [HumansFact]
    public void Judge_TurnsTwentySixToday_TooOld() =>
        YoungAdultService.Judge(Today.PlusYears(-26), FirstDay, Today).Should().Be(YoungAdultOutcome.TooOld);

    [HumansFact]
    public void Judge_TurnsTwentySixTomorrow_Qualifies() =>
        YoungAdultService.Judge(Today.PlusYears(-26).PlusDays(1), FirstDay, Today).Should().Be(YoungAdultOutcome.Qualified);

    [HumansFact]
    public async Task Complete_Passed_IssuesGrantWithSessionRef()
    {
        DiditSays(Member, DiditStatus.Approved, Birth);

        var outcome = await NewService().CompleteAsync(Member, SessionId);

        outcome.Should().Be(YoungAdultOutcome.Qualified);
        await _grants.Received(1).IssueAsync("young-adult", Member, SessionId, Member, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task Complete_Passed_LogsNoBirthDate()
    {
        DiditSays(Member, DiditStatus.Approved, Birth);

        await NewService().CompleteAsync(Member, SessionId);

        _logger.Entries.Should().NotBeEmpty();
        _logger.Entries.Should().AllSatisfy(e => e.Message.Should().NotContain("2003").And.NotContain("17"));
    }

    [HumansFact]
    public async Task Complete_AnotherUsersSession_RefusedWithoutGrant()
    {
        DiditSays(Someone, DiditStatus.Approved, Birth);

        var outcome = await NewService().CompleteAsync(Member, SessionId);

        outcome.Should().Be(YoungAdultOutcome.NotYours);
        await _grants.DidNotReceiveWithAnyArgs().IssueAsync(default!, default, default, default);
    }

    [HumansFact]
    public async Task Complete_NameMismatch_RefusedWithoutGrant()
    {
        DiditSays(Member, DiditStatus.Pending, Birth, nameMismatch: true);

        var outcome = await NewService().CompleteAsync(Member, SessionId);

        outcome.Should().Be(YoungAdultOutcome.NameMismatch);
        await _grants.DidNotReceiveWithAnyArgs().IssueAsync(default!, default, default, default);
    }

    [HumansFact]
    public async Task Complete_TooOld_RefusedWithoutGrant()
    {
        DiditSays(Member, DiditStatus.Approved, Today.PlusYears(-30));

        var outcome = await NewService().CompleteAsync(Member, SessionId);

        outcome.Should().Be(YoungAdultOutcome.TooOld);
        await _grants.DidNotReceiveWithAnyArgs().IssueAsync(default!, default, default, default);
    }

    [HumansFact]
    public async Task Complete_InReview_Pending()
    {
        DiditSays(Member, DiditStatus.Pending, null);

        (await NewService().CompleteAsync(Member, SessionId)).Should().Be(YoungAdultOutcome.Pending);
    }

    [HumansFact]
    public async Task Complete_Declined_CheckFailed()
    {
        DiditSays(Member, DiditStatus.Declined, null);

        (await NewService().CompleteAsync(Member, SessionId)).Should().Be(YoungAdultOutcome.CheckFailed);
    }

    [HumansFact]
    public async Task Complete_UnknownSession_CheckFailed()
    {
        (await NewService().CompleteAsync(Member, SessionId)).Should().Be(YoungAdultOutcome.CheckFailed);
    }

    [HumansFact]
    public async Task Complete_GrantsRefuses_Unavailable()
    {
        DiditSays(Member, DiditStatus.Approved, Birth);
        _grants.IssueAsync(Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<string?>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(new GrantIssueResult(Guid.Empty, GrantWriteRefusal.NoOpenProgram));

        (await NewService().CompleteAsync(Member, SessionId)).Should().Be(YoungAdultOutcome.Unavailable);
    }

    [HumansFact]
    public async Task Offers_ProgramClosed_False()
    {
        _grantReads.GetProgramSummariesAsync(Arg.Any<CancellationToken>()).Returns(
        [
            new GrantProgramSummary(ProgramId, "Young Adult", "2027", EventId, "young-adult", false),
        ]);

        (await NewService().OffersCheckAsync(Member)).Should().BeFalse();
    }

    [HumansFact]
    public async Task Offers_HoldsGrant_False()
    {
        _grantReads.GetActiveGrantsAsync(Member, Arg.Any<CancellationToken>())
            .Returns([new ActiveGrantInfo(ProgramId, EventId, Instant.FromUtc(2026, 12, 1, 0, 0))]);

        (await NewService().OffersCheckAsync(Member)).Should().BeFalse();
    }

    [HumansFact]
    public async Task Start_Offered_SendsLegalNameToDidit()
    {
        _users.GetUserInfoAsync(Member, Arg.Any<CancellationToken>()).Returns(new ValueTask<UserInfo?>(
            UserFixtures.MakeUserInfo(Member) with { FirstName = "Ana", LastName = "García López" }));
        _didit.StartAsync(Arg.Any<DiditSessionRequest>(), Arg.Any<CancellationToken>())
            .Returns(new DiditSession(SessionId, new Uri("https://verify.didit.me/session/x")));
        var back = new Uri("https://humans.test/YoungAdult/Result");

        var url = await NewService().StartAsync(Member, back, "es");

        url.Should().Be(new Uri("https://verify.didit.me/session/x"));
        await _didit.Received(1).StartAsync(
            new DiditSessionRequest(Member, "Ana", "García López", back, "es"), Arg.Any<CancellationToken>());
    }
}
