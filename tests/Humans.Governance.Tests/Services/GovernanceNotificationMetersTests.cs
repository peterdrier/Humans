using Humans.Governance.Contracts;
using Humans.Governance.Domain;
using Humans.Governance.Services.Dtos;
using NodaTime;
using NodaTime.Testing;
using AwesomeAssertions;
using Humans.Auth.Contracts;
using Humans.Base.Constants;
using Humans.Governance.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NSubstitute;
using Xunit;

namespace Humans.Governance.Tests.Services;

public sealed class GovernanceNotificationMetersTests : IDisposable
{
    private readonly IGovernanceManagement _applications = Substitute.For<IGovernanceManagement>();
    private readonly ISystemRoleService _roles = Substitute.For<ISystemRoleService>();
    private readonly ServiceProvider _localization = new ServiceCollection().AddLogging().AddLocalization().BuildServiceProvider();
    private readonly GovernanceNotificationMeters _sut;

    private readonly IAssemblyVoteService _votes = Substitute.For<IAssemblyVoteService>();

    private readonly FakeClock _clock = new(Instant.FromUtc(2027, 11, 1, 0, 0));

    public GovernanceNotificationMetersTests()
    {
        _applications.GetUserApplicationsAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns([]);
        _votes.GetOutstandingVotesAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns([]);
        _sut = new GovernanceNotificationMeters(
            _applications, _localization.GetRequiredService<IStringLocalizer<GovernanceResource>>(), _roles, _votes, _clock);
    }

    [HumansFact]
    public async Task GetMeters_EligibleVoter_MatchesOpenBallot()
    {
        var user = Guid.NewGuid();
        var vote = Guid.NewGuid();
        _votes.GetOutstandingVotesAsync(user, default).Returns([vote]);
        var meter = (await _sut.GetMetersAsync(user)).Should().ContainSingle().Subject;
        meter.PromptKeys.Should().Contain((GovernanceNotificationSources.AssemblyVoteOpened.Name, vote.ToString()));
        meter.ActionUrl.Should().Be($"/Governance/Votes/{vote}");
        _votes.GetOutstandingVotesAsync(user, default).Returns([]);
        (await _sut.GetMetersAsync(user)).Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetMeters_RenewalSubmitted_EndsPrompt()
    {
        var user = Guid.NewGuid();
        var term = new UserApplicationSnapshot(Guid.NewGuid(), ApplicationStatus.Approved, MembershipTier.Asociado,
            _clock.GetCurrentInstant(), null, new LocalDate(2027, 12, 31));
        _applications.GetUserApplicationsAsync(user).Returns([term]);
        var meter = (await _sut.GetMetersAsync(user)).Should().ContainSingle().Subject;
        meter.PromptKeys.Should().Contain((GovernanceNotificationSources.TermRenewalReminder.Name, term.Id.ToString()));
        _applications.GetUserApplicationsAsync(user).Returns([term, term with { Id = Guid.NewGuid(), Status = ApplicationStatus.Submitted }]);
        (await _sut.GetMetersAsync(user)).Should().BeEmpty();
    }

    public void Dispose() => _localization.Dispose();

    [HumansTheory]
    [InlineData(RoleNames.Board, 3, 1)]
    [InlineData(RoleNames.Board, 0, 0)]
    [InlineData(RoleNames.Admin, 3, 0)]
    public async Task GetMetersAsync_ShowsTheBoardMemberTheirOwnUnvotedCount(string role, int unvoted, int expectedMeters)
    {
        var userId = Guid.NewGuid();
        _applications.GetUnvotedApplicationCountAsync(userId, Arg.Any<CancellationToken>()).Returns(unvoted);
        _roles.IsUserBoardMemberAsync(userId, Arg.Any<CancellationToken>()).Returns(string.Equals(role, RoleNames.Board, StringComparison.Ordinal));

        var meters = await _sut.GetMetersAsync(userId);

        meters.Should().HaveCount(expectedMeters);
        if (expectedMeters == 1)
        {
            meters[0].Count.Should().Be(unvoted);
            meters[0].Title.Should().Be("Applications pending your vote");
            meters[0].Audience.Should().Be("the Board");
            meters[0].ActionUrl.Should().Be("/Governance/BoardVoting");
        }
    }
}
