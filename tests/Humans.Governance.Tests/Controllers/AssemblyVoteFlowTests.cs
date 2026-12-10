using System.Security.Claims;
using AwesomeAssertions;
using Humans.Governance.Controllers;
using Humans.Governance.Data;
using Humans.Governance.Domain;
using Humans.Governance.Models;
using Humans.Governance.Services;
using Humans.Governance.Services.Dtos;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using NSubstitute;

namespace Humans.Governance.Tests.Controllers;

/// <summary>The guided assembly voting flow: which item comes next, and where the flow sends a member.</summary>
public sealed class AssemblyVoteFlowTests
{
    private static readonly Instant ClosesAt = Instant.FromUtc(2026, 12, 9, 0, 0);
    private readonly Guid _assemblyId = Guid.NewGuid();
    private readonly Guid _userId = Guid.NewGuid();
    private readonly IAssemblyVoteService _votes = Substitute.For<IAssemblyVoteService>();
    private readonly Guid _a = Guid.NewGuid();
    private readonly Guid _b = Guid.NewGuid();
    private readonly Guid _c = Guid.NewGuid();

    [HumansFact]
    public void Next_FirstPass_ReturnsFollowingUnvotedItem()
    {
        var steps = Steps(Mine(_a, hasBallot: true), Mine(_b), Mine(_c));

        steps.Next(_a)!.VoteId.Should().Be(_b);
    }

    [HumansFact]
    public void Next_NothingUnvotedAfter_ReturnsSkippedEarlierItem()
    {
        var steps = Steps(Mine(_a), Mine(_b, hasBallot: true), Mine(_c, hasBallot: true));

        steps.Next(_c)!.VoteId.Should().Be(_a);
    }

    [HumansFact]
    public void Next_AllVoted_ReturnsNull()
    {
        var steps = Steps(Mine(_a, hasBallot: true), Mine(_b, hasBallot: true), Mine(_c, hasBallot: true));

        steps.Next(_b).Should().BeNull();
    }

    [HumansFact]
    public void For_OffItemVoterList_LeavesItemOut()
    {
        var steps = Steps(Mine(_a, onRoster: false), Mine(_b), Mine(_c, onRoster: false));

        steps.All.Should().ContainSingle().Which.Should().Be(new AssemblyVoteStep(_b, 2, "Item", HasBallot: false));
    }

    [HumansFact]
    public async Task Start_FirstItemVoted_RedirectsToSecond()
    {
        Arrange(Mine(_a, hasBallot: true), Mine(_b), Mine(_c));

        var result = await Controller().Start(_assemblyId);

        var redirect = result.Should().BeOfType<RedirectToActionResult>().Subject;
        redirect.ActionName.Should().Be(nameof(GovernanceVotesController.Item));
        redirect.RouteValues!["voteId"].Should().Be(_b);
    }

    [HumansFact]
    public async Task Start_OnNoVoterList_RedirectsToAgenda()
    {
        Arrange(Mine(_a, onRoster: false), Mine(_b, onRoster: false), Mine(_c, onRoster: false));

        var result = await Controller().Start(_assemblyId);

        var redirect = result.Should().BeOfType<RedirectToActionResult>().Subject;
        redirect.ActionName.Should().Be(nameof(GovernanceController.Assembly));
        redirect.ControllerName.Should().Be("Governance");
    }

    [HumansFact]
    public async Task Ballot_FlowLastUnvotedItem_RedirectsToSummary()
    {
        Arrange(Mine(_a, hasBallot: true), Mine(_b, hasBallot: true), Mine(_c, hasBallot: true));
        _votes.GetVoteForMemberAsync(_c, _userId, Arg.Any<CancellationToken>()).Returns(Detail(_c));
        _votes.CastBallotAsync(_c, _userId, AssemblyBallotChoice.Yes, null, Arg.Any<CancellationToken>())
            .Returns(BallotSubmissionOutcome.Recorded);

        var result = await Controller().Ballot(_c, new AssemblyBallotFormViewModel
        {
            VoteId = _c,
            Choice = AssemblyBallotChoice.Yes,
            Flow = true
        });

        result.Should().BeOfType<RedirectToActionResult>()
            .Which.ActionName.Should().Be(nameof(GovernanceVotesController.Summary));
    }

    [HumansFact]
    public async Task Ballot_FlowDuplicateRanks_KeepsEnteredRanks()
    {
        Arrange(Mine(_a), Mine(_b), Mine(_c));
        _votes.GetVoteForMemberAsync(_b, _userId, Arg.Any<CancellationToken>())
            .Returns(Detail(_b, AssemblyVoteKind.RankedChoice));

        var result = await Controller().Ballot(_b, new AssemblyBallotFormViewModel
        {
            VoteId = _b,
            Choice = AssemblyBallotChoice.Ranked,
            Flow = true,
            RankedOptions = [new() { OptionKey = "ana", Selection = 1 }, new() { OptionKey = "ben", Selection = 1 }]
        });

        var screen = result.Should().BeOfType<ViewResult>().Which.Model
            .Should().BeOfType<AssemblyVoteItemViewModel>().Subject;
        screen.Ballot.RankedOptions.Select(o => o.Selection).Should().Equal(1, 1);
        await _votes.DidNotReceiveWithAnyArgs().CastBallotAsync(default, default, default, default);
    }

    [HumansFact]
    public async Task Index_OpenItems_OrdersByMeetingThenAgendaOrder()
    {
        var later = Guid.NewGuid();
        AssemblyVoteListItem Item(Guid assemblyId, int order) =>
            Mine(Guid.NewGuid()) with { GeneralAssemblyId = assemblyId, AgendaOrder = order };
        var laterFirst = Item(later, 1);
        var soonSecond = Item(_assemblyId, 2);
        var soonFirst = Item(_assemblyId, 1);
        _votes.GetVotesForMemberAsync(_userId, Arg.Any<CancellationToken>()).Returns([laterFirst, soonSecond, soonFirst]);
        _votes.GetAssembliesAsync(Arg.Any<CancellationToken>()).Returns(
        [
            new GeneralAssemblyListItem(later, ClosesAt + Duration.FromDays(30), "Online", null, "", null, 1, null, 0),
            new GeneralAssemblyListItem(_assemblyId, ClosesAt, "Online", null, "", null, 2, null, 0)
        ]);

        var result = await Controller().Index();

        result.Should().BeOfType<ViewResult>().Which.Model.Should().BeOfType<AssemblyVoteListViewModel>()
            .Which.Votes.Should().Equal(soonFirst, soonSecond, laterFirst);
    }

    private AssemblyVoteSteps Steps(params AssemblyVoteListItem[] mine) =>
        AssemblyVoteSteps.For(Agenda(mine.Select(m => m.Id).ToArray()), mine);

    private void Arrange(params AssemblyVoteListItem[] mine)
    {
        _votes.GetAgendaAsync(_assemblyId, Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(Agenda(mine.Select(m => m.Id).ToArray()));
        _votes.GetVotesForMemberAsync(_userId, Arg.Any<CancellationToken>()).Returns(mine);
    }

    private GeneralAssemblyAgenda Agenda(params Guid[] voteIds) =>
        new(_assemblyId, ClosesAt, "Online", null, string.Empty, ClosesAt,
            [.. voteIds.Select((id, i) => new GeneralAssemblyAgendaItem(
                id, i + 1, "Item", "Text", "en", false, AssemblyVoteKind.YesNo, RequiredMajority.Simple, null,
                AssemblyVoteStatus.Open, []))], ClosesAt);

    private AssemblyVoteListItem Mine(Guid voteId, bool onRoster = true, bool hasBallot = false) =>
        new(voteId, "Item", AssemblyVoteStatus.Open, AssemblyVoteKind.YesNo, ClosesAt, null,
            IsOnRoster: onRoster, IsOfficial: true, HasBallot: hasBallot, Participation(), _assemblyId);

    private AssemblyVoteDetail Detail(Guid voteId, AssemblyVoteKind kind = AssemblyVoteKind.YesNo) =>
        new(voteId, "Item", "Text", "en", false, null, kind, RequiredMajority.Simple, AssemblyVoteStatus.Open,
            ClosesAt, null, null, IsOnRoster: true, IsOfficial: true, CanCastBallot: true,
            kind == AssemblyVoteKind.RankedChoice ? [new("ana", "Ana", 0), new("ben", "Ben", 1)] : [],
            null, Participation(), _assemblyId);

    private static AssemblyVoteParticipation Participation() => new(0, 0, 0, 0, 0, 0, null);

    private GovernanceVotesController Controller()
    {
        var localizer = Substitute.For<IStringLocalizer<GovernanceResource>>();
        localizer[Arg.Any<string>()].Returns(call => new LocalizedString(call.Arg<string>(), call.Arg<string>()));
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, _userId.ToString())], "test"))
        };
        return new GovernanceVotesController(Substitute.For<IUserService>(), _votes, localizer,
            NullLogger<GovernanceVotesController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = http },
            TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>())
        };
    }
}
