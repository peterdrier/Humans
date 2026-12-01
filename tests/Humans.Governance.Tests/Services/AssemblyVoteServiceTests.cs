using Humans.Governance.Contracts;
using Humans.Base.Extensions;
using AwesomeAssertions;
using System.Security.Claims;
using System.Globalization;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;
using Humans.Base.Constants;
using Humans.Governance.Controllers;
using Humans.Governance.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Localization;
using Humans.Email.Contracts;
using Humans.Governance.Domain;
using Humans.Governance.Data;
using Microsoft.Extensions.Logging.Abstractions;
using Humans.Governance.Services;
using Humans.Governance.Services.Dtos;
using Humans.Governance.Tests.Infrastructure;
using Humans.Notifications.Contracts;
using Humans.Users.Contracts;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using NSubstitute;

using Xunit;

namespace Humans.Governance.Tests.Services;

/// <summary>
/// Ballot casting/changing, lifecycle transitions, the lapse sweep, and GDPR erasure — see
/// <c>Docs/features/assembly-votes.md</c>'s Implementation checklist.
/// </summary>
public sealed class AssemblyVoteServiceTests : IDisposable
{
    public enum AssemblyEmailPhase { Opened, Reminder, Cancelled }

    public enum AdminOperation
    {
        Create,
        Edit,
        Delete,
        Open,
        Stop,
        Extend,
        Cancel,
        Peek,
        Ballots
    }

    public enum MemberOperation
    {
        Index,
        Details,
        Ballot,
        Results,
        ResultsCsv
    }

    private readonly AssemblyVoteServiceFixture _fx = new();

    public void Dispose() => _fx.Dispose();

    [HumansTheory]
    [InlineData(AdminOperation.Create, AccountScenario.Merged)]
    [InlineData(AdminOperation.Create, AccountScenario.Missing)]
    [InlineData(AdminOperation.Create, AccountScenario.Cancelled)]
    [InlineData(AdminOperation.Edit, AccountScenario.Merged)]
    [InlineData(AdminOperation.Edit, AccountScenario.Missing)]
    [InlineData(AdminOperation.Edit, AccountScenario.Cancelled)]
    [InlineData(AdminOperation.Delete, AccountScenario.Merged)]
    [InlineData(AdminOperation.Delete, AccountScenario.Missing)]
    [InlineData(AdminOperation.Delete, AccountScenario.Cancelled)]
    [InlineData(AdminOperation.Open, AccountScenario.Merged)]
    [InlineData(AdminOperation.Open, AccountScenario.Missing)]
    [InlineData(AdminOperation.Open, AccountScenario.Cancelled)]
    [InlineData(AdminOperation.Stop, AccountScenario.Merged)]
    [InlineData(AdminOperation.Stop, AccountScenario.Missing)]
    [InlineData(AdminOperation.Stop, AccountScenario.Cancelled)]
    [InlineData(AdminOperation.Extend, AccountScenario.Merged)]
    [InlineData(AdminOperation.Extend, AccountScenario.Missing)]
    [InlineData(AdminOperation.Extend, AccountScenario.Cancelled)]
    [InlineData(AdminOperation.Cancel, AccountScenario.Merged)]
    [InlineData(AdminOperation.Cancel, AccountScenario.Missing)]
    [InlineData(AdminOperation.Cancel, AccountScenario.Cancelled)]
    [InlineData(AdminOperation.Peek, AccountScenario.Merged)]
    [InlineData(AdminOperation.Peek, AccountScenario.Missing)]
    [InlineData(AdminOperation.Peek, AccountScenario.Cancelled)]
    [InlineData(AdminOperation.Ballots, AccountScenario.Merged)]
    [InlineData(AdminOperation.Ballots, AccountScenario.Missing)]
    [InlineData(AdminOperation.Ballots, AccountScenario.Cancelled)]
    public async Task AdminOperations_ResolveTheActorBeforeCallingTheVoteService(AdminOperation action, AccountScenario account)
    {
        using var request = new CancellationTokenSource();
        var cookieId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        var users = Substitute.For<IUserService>();
        users.GetUserInfoAsync(cookieId, Arg.Any<CancellationToken>()).Returns(call =>
        {
            call.Arg<CancellationToken>().ThrowIfCancellationRequested();
            return new ValueTask<UserInfo?>(account == AccountScenario.Missing
                ? null : UserInfo.Create(new User { Id = actorId }, [], [], null));
        });
        var votes = Substitute.For<IAssemblyVoteService>();
        votes.GetBallotsForBoardAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns((IReadOnlyList<AssemblyBallotDisclosureRow>?)null);
        var http = new DefaultHttpContext
        {
            RequestAborted = request.Token,
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, cookieId.ToString())], "test"))
        };
        var controller = new GovernanceVotesAdminController(users, votes, FixedOrgTimeZone.Madrid,
            Substitute.For<IStringLocalizer<GovernanceResource>>(), NullLogger<GovernanceVotesAdminController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = http },
            TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>()),
            Url = Substitute.For<IUrlHelper>()
        };
        var voteId = Guid.NewGuid();
        var draft = new AssemblyVoteDraftFormViewModel { ClosesAt = new DateTime(2026, 12, 1) };
        Func<Task<IActionResult>> run = () => action switch
        {
            AdminOperation.Create => controller.Create(draft, null, request.Token),
            AdminOperation.Edit => controller.Edit(voteId, draft, null, request.Token),
            AdminOperation.Delete => controller.Delete(voteId, request.Token),
            AdminOperation.Open => controller.Open(voteId, request.Token),
            AdminOperation.Stop => controller.Stop(voteId, request.Token),
            AdminOperation.Extend => controller.Extend(voteId, new AssemblyVoteExtendFormModel { NewClosesAt = new DateTime(2026, 12, 2) }, request.Token),
            AdminOperation.Cancel => controller.Cancel(voteId, new AssemblyVoteCancelFormModel { Reason = "reason" }, request.Token),
            AdminOperation.Peek => controller.Peek(voteId, request.Token),
            AdminOperation.Ballots => controller.Ballots(voteId, request.Token),
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };
        if (account == AccountScenario.Cancelled)
        {
            await request.CancelAsync();
            await run.Should().ThrowAsync<OperationCanceledException>();
        }
        else
        {
            var result = await run();
            if (account == AccountScenario.Missing) result.Should().BeOfType<ChallengeResult>();
            // A rejected draft re-renders the form: why it was refused and the assembly select are actor-free reads.
            else votes.ReceivedCalls()
                .Where(c => c.GetMethodInfo().Name is not (nameof(IAssemblyVoteService.GetAssembliesAsync)
                    or nameof(IAssemblyVoteService.FindDraftProblemAsync)))
                .Should().ContainSingle().Which.GetArguments().OfType<Guid>().Last().Should().Be(actorId);
        }
        if (account != AccountScenario.Merged) votes.ReceivedCalls().Should().BeEmpty();
    }

    [HumansTheory]
    [InlineData(MemberOperation.Index, AccountScenario.Merged)]
    [InlineData(MemberOperation.Index, AccountScenario.Missing)]
    [InlineData(MemberOperation.Index, AccountScenario.Cancelled)]
    [InlineData(MemberOperation.Details, AccountScenario.Merged)]
    [InlineData(MemberOperation.Details, AccountScenario.Missing)]
    [InlineData(MemberOperation.Details, AccountScenario.Cancelled)]
    [InlineData(MemberOperation.Ballot, AccountScenario.Merged)]
    [InlineData(MemberOperation.Ballot, AccountScenario.Missing)]
    [InlineData(MemberOperation.Ballot, AccountScenario.Cancelled)]
    [InlineData(MemberOperation.Results, AccountScenario.Merged)]
    [InlineData(MemberOperation.Results, AccountScenario.Missing)]
    [InlineData(MemberOperation.Results, AccountScenario.Cancelled)]
    [InlineData(MemberOperation.ResultsCsv, AccountScenario.Merged)]
    [InlineData(MemberOperation.ResultsCsv, AccountScenario.Missing)]
    [InlineData(MemberOperation.ResultsCsv, AccountScenario.Cancelled)]
    public async Task MemberOperations_ResolveTheAccountBeforeCallingTheVoteService(MemberOperation action, AccountScenario account)
    {
        using var request = new CancellationTokenSource();
        var cookieId = Guid.NewGuid();
        var memberId = Guid.NewGuid();
        var users = Substitute.For<IUserService>();
        users.GetUserInfoAsync(cookieId, Arg.Any<CancellationToken>()).Returns(call =>
        {
            call.Arg<CancellationToken>().ThrowIfCancellationRequested();
            return new ValueTask<UserInfo?>(account == AccountScenario.Missing
                ? null : UserInfo.Create(new User { Id = memberId }, [], [], null));
        });
        var votes = Substitute.For<IAssemblyVoteService>();
        votes.CastBallotAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<AssemblyBallotChoice>(),
            Arg.Any<IReadOnlyList<string>?>(), Arg.Any<CancellationToken>()).Returns(BallotSubmissionOutcome.NotFound);
        var http = new DefaultHttpContext
        {
            RequestAborted = request.Token,
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, cookieId.ToString())], "test"))
        };
        var controller = new GovernanceVotesController(users, votes,
            Substitute.For<IStringLocalizer<GovernanceResource>>().AddFormatting(),
            NullLogger<GovernanceVotesController>.Instance)
        { ControllerContext = new ControllerContext { HttpContext = http } };
        var voteId = Guid.NewGuid();
        Func<Task<IActionResult>> run = () => action switch
        {
            MemberOperation.Index => controller.Index(request.Token),
            MemberOperation.Details => controller.Details(voteId, request.Token),
            MemberOperation.Ballot => controller.Ballot(voteId, new AssemblyBallotFormViewModel
            { VoteId = voteId, Choice = AssemblyBallotChoice.Yes }, request.Token),
            MemberOperation.Results => controller.Results(voteId, request.Token),
            MemberOperation.ResultsCsv => controller.ResultsCsv(voteId, request.Token),
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };
        if (account == AccountScenario.Cancelled)
        {
            await request.CancelAsync();
            await run.Should().ThrowAsync<OperationCanceledException>();
        }
        else
        {
            var result = await run();
            if (account == AccountScenario.Missing) result.Should().BeOfType<ChallengeResult>();
            else votes.ReceivedCalls().Should().ContainSingle().Which.GetArguments().OfType<Guid>().Last().Should().Be(memberId);
        }
        if (account != AccountScenario.Merged) votes.ReceivedCalls().Should().BeEmpty();
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task VoteLists_ApplyTheirDisplayOrder(bool admin)
    {
        var userId = Guid.NewGuid();
        _fx.Users.GetUserInfoAsync(userId, Arg.Any<CancellationToken>())
            .Returns(UserInfo.Create(new User { Id = userId }, [], [], null));
        var now = Instant.FromUtc(2026, 10, 1, 0, 0);
        AssemblyVoteListItem Item(AssemblyVoteStatus status, int days) =>
            new(Guid.NewGuid(), "Vote", status, AssemblyVoteKind.YesNo, now + Duration.FromDays(days),
                null, false, false, false, new(0, 0, 0, 0, 0, 0, null));
        var closed = Item(AssemblyVoteStatus.Closed, 3);
        var early = Item(AssemblyVoteStatus.Open, 1);
        var late = Item(AssemblyVoteStatus.Open, 2);
        var votes = Substitute.For<IAssemblyVoteService>();
        votes.GetVotesForMemberAsync(userId, Arg.Any<CancellationToken>()).Returns([closed, early, late]);
        votes.GetAllForAdminAsync(Arg.Any<CancellationToken>()).Returns([early, closed, late]);
        var context = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId.ToString())], "test"))
            }
        };
        IReadOnlyList<AssemblyVoteListItem> ordered;
        if (admin)
        {
            var controller = new GovernanceVotesAdminController(_fx.Users, votes, FixedOrgTimeZone.Madrid,
                Substitute.For<IStringLocalizer<GovernanceResource>>(), NullLogger<GovernanceVotesAdminController>.Instance)
            { ControllerContext = context };
            var view = (await controller.Index(TestContext.Current.CancellationToken))
                .Should().BeOfType<ViewResult>().Subject;
            ordered = view.Model.Should().BeAssignableTo<IReadOnlyList<AssemblyVoteListItem>>().Subject;
        }
        else
        {
            var controller = new GovernanceVotesController(_fx.Users, votes,
                Substitute.For<IStringLocalizer<GovernanceResource>>().AddFormatting(),
                NullLogger<GovernanceVotesController>.Instance)
            { ControllerContext = context };
            var view = (await controller.Index(TestContext.Current.CancellationToken))
                .Should().BeOfType<ViewResult>().Subject;
            ordered = view.Model.Should().BeAssignableTo<IReadOnlyList<AssemblyVoteListItem>>().Subject;
        }
        ordered.Select(v => v.Id).Should().Equal(admin
            ? [closed.Id, late.Id, early.Id] : new[] { late.Id, early.Id, closed.Id });
    }


    [HumansTheory]
    [InlineData("malformed")]
    [InlineData("missing-key")]
    [InlineData("blank")]
    [InlineData("abstain")]
    [InlineData("denied")]
    [InlineData("denied-malformed")]
    [InlineData("denied-duplicate")]
    public async Task BallotForm_MalformedRank_DoesNotReplaceTheStoredRanking(string scenario)
    {
        var ct = TestContext.Current.CancellationToken;
        var vote = await _fx.AddVoteAsync(kind: AssemblyVoteKind.RankedChoice, options: [("b", 1), ("a", 0)]);
        var userId = Guid.NewGuid();
        _fx.Users.GetUserInfoAsync(userId, Arg.Any<CancellationToken>())
            .Returns(UserInfo.Create(new User { Id = userId }, [], [], null));
        var denied = scenario.StartsWith("denied", StringComparison.Ordinal);
        if (!denied)
        {
            await _fx.AddRosterRowAsync(vote.Id, userId, isOfficial: true);
            await _fx.Service.CastBallotAsync(vote.Id, userId, AssemblyBallotChoice.Ranked, ["a", "b"], ct);
        }
        var historyBefore = await _fx.Db.AssemblyBallotHistories.CountAsync(ct);
        _fx.Audit.ClearReceivedCalls();
        var localizer = Substitute.For<IStringLocalizer<GovernanceResource>>().AddFormatting();
        localizer[Arg.Any<string>()].Returns(call => new LocalizedString(call.Arg<string>(), call.Arg<string>()));
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId.ToString())], "test"))
        };
        var controller = new GovernanceVotesController(_fx.Users, _fx.Service, localizer,
            NullLogger<GovernanceVotesController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = http },
            TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>()),
            Url = Substitute.For<IUrlHelper>()
        };
        var abstain = string.Equals(scenario, "abstain", StringComparison.Ordinal);
        var missingKey = string.Equals(scenario, "missing-key", StringComparison.Ordinal);
        var malformed = missingKey || string.Equals(scenario, "malformed", StringComparison.Ordinal)
            || string.Equals(scenario, "denied-malformed", StringComparison.Ordinal);
        if (malformed || abstain) controller.ModelState.AddModelError(
            missingKey ? "RankedOptions[1].OptionKey" : "RankedOptions[1].Selection", "Invalid value.");
        var form = new AssemblyBallotFormViewModel
        {
            VoteId = vote.Id,
            Choice = abstain ? AssemblyBallotChoice.Abstain : AssemblyBallotChoice.Ranked,
            RankedOptions = [new() { OptionKey = "a", Selection = 1 }, new() { OptionKey = "b", Selection = null }]
        };

        if (missingKey) form.RankedOptions[1].OptionKey = null!; // MVC can bind an empty non-nullable string as null.
        if (string.Equals(scenario, "denied-duplicate", StringComparison.Ordinal)) form.RankedOptions[1].Selection = 1;

        var result = await controller.Ballot(vote.Id, form, ct);

        if (denied)
        {
            result.Should().BeOfType<ForbidResult>();
            (await _fx.Db.AssemblyBallots.CountAsync(ct)).Should().Be(0);
            _fx.Audit.ReceivedCalls().Should().BeEmpty();
            return;
        }
        var ballot = await _fx.Db.AssemblyBallots.AsNoTracking().SingleAsync(ct);
        if (malformed)
        {
            ballot.Revision.Should().Be(1);
            ballot.Ranking.Should().Equal("a", "b");
            var redisplayed = result.Should().BeOfType<ViewResult>().Which.Model
                .Should().BeOfType<AssemblyVoteDetailViewModel>().Which;
            redisplayed.SelectedChoice.Should().Be(AssemblyBallotChoice.Ranked);
            redisplayed.RankedOptions.Select(option => option.OptionKey).Should().Equal("a", "b");
            controller.TempData[TempDataKeys.ErrorMessage].Should().Be("Governance_Votes_BallotInvalid");
            (await _fx.Db.AssemblyBallotHistories.CountAsync(ct)).Should().Be(historyBefore);
            _fx.Audit.ReceivedCalls().Should().BeEmpty();
        }
        else
        {
            result.Should().BeOfType<RedirectToActionResult>();
            ballot.Revision.Should().Be(2);
            ballot.Choice.Should().Be(form.Choice);
            if (abstain) ballot.Ranking.Should().BeNull();
            else ballot.Ranking.Should().Equal("a");
        }
    }

    [HumansFact]
    public async Task CastBallotAsync_RosterMember_Records()
    {
        var vote = await _fx.AddVoteAsync();
        var userId = Guid.NewGuid();
        await _fx.AddRosterRowAsync(vote.Id, userId, isOfficial: true);

        var outcome = await _fx.Service.CastBallotAsync(
            vote.Id, userId, AssemblyBallotChoice.Yes, null,
            TestContext.Current.CancellationToken);

        outcome.Should().Be(BallotSubmissionOutcome.Recorded);
        var ballot = await _fx.Db.AssemblyBallots
            .FirstAsync(b => b.VoteId == vote.Id, TestContext.Current.CancellationToken);
        ballot.Revision.Should().Be(1);
        ballot.Choice.Should().Be(AssemblyBallotChoice.Yes);
        await _fx.NotificationResolve.Received(1).ResolveBySourceAsync(
            userId, GovernanceNotificationSources.AssemblyVoteOpened, CancellationToken.None, vote.Id.ToString());
    }

    [HumansFact]
    public async Task CastBallotAsync_NotificationFailure_DoesNotLoseRecordedBallot()
    {
        var vote = await _fx.AddVoteAsync();
        var userId = Guid.NewGuid();
        await _fx.AddRosterRowAsync(vote.Id, userId, isOfficial: true);
        _fx.NotificationResolve.ResolveBySourceAsync(userId, GovernanceNotificationSources.AssemblyVoteOpened,
                Arg.Any<CancellationToken>(), vote.Id.ToString())
            .Returns(Task.FromException(new InvalidOperationException("inbox unavailable")));

        var outcome = await _fx.Service.CastBallotAsync(
            vote.Id, userId, AssemblyBallotChoice.Yes, null, TestContext.Current.CancellationToken);

        outcome.Should().Be(BallotSubmissionOutcome.Recorded);
        (await _fx.Db.AssemblyBallots.CountAsync(TestContext.Current.CancellationToken)).Should().Be(1);
    }

    [HumansFact]
    public async Task CastBallotAsync_NonRosterMember_IsRejected()
    {
        var vote = await _fx.AddVoteAsync();

        var outcome = await _fx.Service.CastBallotAsync(
            vote.Id, Guid.NewGuid(), AssemblyBallotChoice.Yes, null,
            TestContext.Current.CancellationToken);

        outcome.Should().Be(BallotSubmissionOutcome.NotOnRoster);
        await _fx.NotificationResolve.DidNotReceiveWithAnyArgs().ResolveBySourceAsync(default, default!);
        (await _fx.Db.AssemblyBallots.CountAsync(TestContext.Current.CancellationToken)).Should().Be(0);
    }

    [HumansFact]
    public async Task CastBallotAsync_ChangingABallot_BumpsRevisionAppendsHistoryAndKeepsOriginalCastAt()
    {
        var vote = await _fx.AddVoteAsync();
        var userId = Guid.NewGuid();
        await _fx.AddRosterRowAsync(vote.Id, userId, isOfficial: true);

        await _fx.Service.CastBallotAsync(
            vote.Id, userId, AssemblyBallotChoice.Yes, null, TestContext.Current.CancellationToken);
        var firstCastAt = (await _fx.Db.AssemblyBallots
            .AsNoTracking()
            .FirstAsync(b => b.VoteId == vote.Id, TestContext.Current.CancellationToken)).CastAt;

        _fx.Clock.AdvanceHours(1);
        var outcome = await _fx.Service.CastBallotAsync(
            vote.Id, userId, AssemblyBallotChoice.No, null, TestContext.Current.CancellationToken);

        outcome.Should().Be(BallotSubmissionOutcome.Recorded);
        var ballot = await _fx.Db.AssemblyBallots
            .AsNoTracking()
            .Include(b => b.History)
            .FirstAsync(b => b.VoteId == vote.Id, TestContext.Current.CancellationToken);
        ballot.Revision.Should().Be(2);
        ballot.Choice.Should().Be(AssemblyBallotChoice.No);
        ballot.CastAt.Should().Be(firstCastAt);
        ballot.UpdatedAt.Should().Be(_fx.Clock.GetCurrentInstant());
        ballot.History.Should().HaveCount(2);
        ballot.History.Select(h => h.Revision).Should().BeEquivalentTo([1, 2]);

        await _fx.Audit.Received(1).LogAsync(
            GovernanceAuditActions.AssemblyBallotCast,
            Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<string>(), userId,
            Arg.Any<Guid?>(), Arg.Any<string?>());
        await _fx.Audit.Received(1).LogAsync(
            GovernanceAuditActions.AssemblyBallotChanged,
            Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<string>(), userId,
            Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task CastBallotAsync_AuditEntry_NamesVoterButNeverTheChoice()
    {
        var vote = await _fx.AddVoteAsync();
        var userId = Guid.NewGuid();
        await _fx.AddRosterRowAsync(vote.Id, userId, isOfficial: true);

        await _fx.Service.CastBallotAsync(
            vote.Id, userId, AssemblyBallotChoice.Yes, null, TestContext.Current.CancellationToken);

        await _fx.Audit.Received().LogAsync(
            GovernanceAuditActions.AssemblyBallotCast,
            Arg.Any<string>(), Arg.Any<Guid>(),
            Arg.Is<string>(d => !d.Contains("Yes", StringComparison.Ordinal)),
            userId, Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task CastBallotAsync_AuditEntry_NamesTheVoteNeverTheBallotRow()
    {
        var vote = await _fx.AddVoteAsync();
        var userId = Guid.NewGuid();
        await _fx.AddRosterRowAsync(vote.Id, userId, isOfficial: true);

        await _fx.Service.CastBallotAsync(
            vote.Id, userId, AssemblyBallotChoice.Yes, null, TestContext.Current.CancellationToken);

        // An audit row keeps its ActorUserId forever, so naming the ballot id would leave a
        // permanent join from an erased person to the row holding their choice.
        await _fx.Audit.Received(1).LogAsync(
            GovernanceAuditActions.AssemblyBallotCast,
            "AssemblyVote", vote.Id, Arg.Any<string>(), userId,
            Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task CreateDraftAsync_WithAnOverlongOptionKey_IsRejected()
    {
        var vote = await _fx.AddVoteAsync(status: AssemblyVoteStatus.Draft);
        var draft = _fx.DraftFor(
            vote, AssemblyVoteKind.RankedChoice, ["a", new string('k', 101)]);

        var (voteId, _) = await _fx.Service.CreateDraftAsync(
            draft, Guid.NewGuid(), TestContext.Current.CancellationToken);

        voteId.Should().BeNull(
            "the key column is varchar(100) — an over-long key is a validation message, not a 500");
    }

    [HumansFact]
    public async Task CreateDraftAsync_WithAnOverlongTitle_IsRejected()
    {
        var vote = await _fx.AddVoteAsync(status: AssemblyVoteStatus.Draft);
        var draft = _fx.DraftFor(vote, AssemblyVoteKind.YesNo, []) with
        {
            Title = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["en"] = new string('t', 201)
            }
        };

        var (voteId, _) = await _fx.Service.CreateDraftAsync(
            draft, Guid.NewGuid(), TestContext.Current.CancellationToken);

        voteId.Should().BeNull(
            "the title is copied into the email subject and the notification title, both bounded, "
            + "and those writes happen after the vote is irreversibly Open");
    }

    [HumansFact]
    public async Task CreateDraftAsync_WithAnOverlongTranslatedTitle_IsRejected()
    {
        var vote = await _fx.AddVoteAsync(status: AssemblyVoteStatus.Draft);
        var draft = _fx.DraftFor(vote, AssemblyVoteKind.YesNo, []) with
        {
            Title = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["en"] = "Test vote",
                ["es"] = new string('t', 201)
            }
        };

        var (voteId, _) = await _fx.Service.CreateDraftAsync(
            draft, Guid.NewGuid(), TestContext.Current.CancellationToken);

        voteId.Should().BeNull(
            "every culture's title is a subject line — the official one is not the only one sent");
    }

    [HumansFact]
    public async Task FindDraftProblemAsync_EmptyOfficialText_NamesTheText()
    {
        var ct = TestContext.Current.CancellationToken;
        var vote = await _fx.AddVoteAsync(status: AssemblyVoteStatus.Draft);
        var draft = _fx.DraftFor(vote, AssemblyVoteKind.YesNo, []);

        (await _fx.Service.FindDraftProblemAsync(draft, ct)).Should().BeNull();
        (await _fx.Service.FindDraftProblemAsync(
                draft with { OfficialText = new Dictionary<string, string>(StringComparer.Ordinal) }, ct))
            .Should().Be($"The text is empty in the official language ({draft.OfficialCulture}).");
    }

    [HumansTheory]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("//example.org/motion", false)]
    [InlineData("https://example.org/motion?q=1#text", true)]
    [InlineData("  http://example.org/motion  ", true)]
    [InlineData(null, true)]
    public async Task DraftInformationLinks_RequireAbsoluteWebUrls(string? url, bool accepted)
    {
        var ct = TestContext.Current.CancellationToken;
        var vote = await _fx.AddVoteAsync(status: AssemblyVoteStatus.Draft);
        var draft = _fx.DraftFor(vote, AssemblyVoteKind.YesNo, []) with { InfoUrl = url };
        var (created, _) = await _fx.Service.CreateDraftAsync(draft, Guid.NewGuid(), ct);
        created.HasValue.Should().Be(accepted);
        var result = await _fx.Service.UpdateDraftAsync(vote.Id, draft, Guid.NewGuid(), ct);
        result.Should().Be(accepted ? AssemblyVoteActionResult.Ok : AssemblyVoteActionResult.Invalid);
        var stored = await _fx.Service.GetDraftAsync(vote.Id, ct);
        stored!.InfoUrl.Should().Be(accepted ? url?.Trim() : null);
    }

    [HumansTheory]
    [InlineData("javascript:alert(1)", null)]
    [InlineData("data:text/html,test", null)]
    [InlineData("https://example.org/motion", "https://example.org/motion")]
    public async Task MemberInformationLinks_FilterUnsafeStoredUrlsWithoutChangingTheRecord(string url, string? expected)
    {
        var ct = TestContext.Current.CancellationToken;
        var vote = await _fx.AddVoteAsync();
        _fx.Db.AssemblyVotes.Attach(vote);
        vote.InfoUrl = url;
        await _fx.Db.SaveChangesAsync(ct);
        _fx.Db.ChangeTracker.Clear();

        var detail = await _fx.Service.GetVoteForMemberAsync(vote.Id, Guid.NewGuid(), ct);

        detail!.InfoUrl.Should().Be(expected);
        (await _fx.Service.GetDraftAsync(vote.Id, ct))!.InfoUrl.Should().Be(url);
    }

    [HumansFact]
    public async Task CreateDraftAsync_WithAnOverlongInfoUrl_IsRejected()
    {
        var vote = await _fx.AddVoteAsync(status: AssemblyVoteStatus.Draft);
        var draft = _fx.DraftFor(vote, AssemblyVoteKind.YesNo, []) with
        {
            InfoUrl = "https://example.org/" + new string('u', 2000)
        };

        var (voteId, _) = await _fx.Service.CreateDraftAsync(
            draft, Guid.NewGuid(), TestContext.Current.CancellationToken);

        voteId.Should().BeNull(
            "the InfoUrl column is varchar(2000) — an over-long link is a validation message, not a 500");
    }

    [HumansFact]
    public async Task CreateDraftAsync_WithAnOverlongOfficialCulture_IsRejected()
    {
        var vote = await _fx.AddVoteAsync(status: AssemblyVoteStatus.Draft);
        var draft = _fx.DraftFor(vote, AssemblyVoteKind.YesNo, []) with
        {
            OfficialCulture = new string('x', 11)
        };

        var (voteId, _) = await _fx.Service.CreateDraftAsync(
            draft, Guid.NewGuid(), TestContext.Current.CancellationToken);

        voteId.Should().BeNull("the OfficialCulture column is varchar(10)");
    }

    [HumansFact]
    public async Task CreateDraftAsync_OnARankedDraftRequiringTwoThirds_IsRejected()
    {
        var vote = await _fx.AddVoteAsync(status: AssemblyVoteStatus.Draft);
        var draft = _fx.DraftFor(vote, AssemblyVoteKind.RankedChoice, ["a", "b"]) with
        {
            RequiredMajority = RequiredMajority.TwoThirds
        };

        var (voteId, _) = await _fx.Service.CreateDraftAsync(
            draft, Guid.NewGuid(), TestContext.Current.CancellationToken);

        voteId.Should().BeNull(
            "instant runoff has no 2/3 rule, so the pair would store an acta claiming a "
            + "threshold the count never applied");
    }

    [HumansFact]
    public async Task CreateDraftAsync_WithAnUndefinedKind_IsRejected()
    {
        var vote = await _fx.AddVoteAsync(status: AssemblyVoteStatus.Draft);
        var draft = _fx.DraftFor(vote, AssemblyVoteKind.YesNo, []) with
        {
            Kind = (AssemblyVoteKind)99
        };

        var (voteId, _) = await _fx.Service.CreateDraftAsync(
            draft, Guid.NewGuid(), TestContext.Current.CancellationToken);

        voteId.Should().BeNull(
            "an undefined kind stores no options but counts as instant-runoff, which opens a vote nobody can win");
    }

    [HumansFact]
    public async Task UpsertBallotAsync_OnAVoteThatHasClosed_WritesNothing()
    {
        var vote = await _fx.AddVoteAsync(status: AssemblyVoteStatus.Closed);
        var roster = await _fx.AddRosterRowAsync(vote.Id, Guid.NewGuid(), isOfficial: true);

        var ballot = await _fx.Repository.UpsertBallotAsync(
            vote.Id, roster.Id, AssemblyBallotChoice.Yes, null, _fx.Clock.GetCurrentInstant(),
            TestContext.Current.CancellationToken);

        ballot.Should().BeNull("closure persists the closed status before it counts the ballots");
        _fx.Db.AssemblyBallots.Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetResultsAsync_AfterACloseThatNeverStoredItsResult_FinishesTheClose()
    {
        var vote = await _fx.AddVoteAsync(status: AssemblyVoteStatus.Closed);
        var userId = Guid.NewGuid();
        var roster = await _fx.AddRosterRowAsync(vote.Id, userId, isOfficial: true);
        await _fx.AddBallotAsync(vote.Id, roster.Id, AssemblyBallotChoice.Yes);

        // Long enough ago that no request could still be finishing this close.
        _fx.Clock.AdvanceMinutes(10);

        var results = await _fx.Service.GetResultsAsync(
            vote.Id, userId, viewerIsBoardOrAdmin: false, TestContext.Current.CancellationToken);

        results.Should().NotBeNull("a process that died between the two writes must not leave the page blank forever");
        (await _fx.Db.AssemblyVotes.SingleAsync(v => v.Id == vote.Id, TestContext.Current.CancellationToken)).ResultJson.Should().NotBeNull();
    }

    [HumansFact]
    public async Task GetResultsAsync_AfterACloseThatNeverStoredItsResult_StillAuditsTheStop()
    {
        var adminId = Guid.NewGuid();
        var vote = await _fx.AddVoteAsync(status: AssemblyVoteStatus.Closed);
        vote.ClosedByUserId = adminId;
        _fx.Db.AssemblyVotes.Update(vote);
        await _fx.Db.SaveChangesAsync(TestContext.Current.CancellationToken);
        _fx.Db.ChangeTracker.Clear();
        _fx.Clock.AdvanceMinutes(10);

        await _fx.Service.GetResultsAsync(
            vote.Id, adminId, viewerIsBoardOrAdmin: false, TestContext.Current.CancellationToken);

        await _fx.Audit.Received(1).LogAsync(
            GovernanceAuditActions.AssemblyVoteStopped, GovernanceAuditSubjectTypes.AssemblyVote, vote.Id,
            Arg.Any<string>(), adminId);
    }

    [HumansFact]
    public async Task ContributeForUserAsync_IncludesTheVotesAnOfficerRanAndPeekedAt()
    {
        var officer = Guid.NewGuid();
        var vote = await _fx.AddVoteAsync(status: AssemblyVoteStatus.Closed);

        var tracked = await _fx.Db.AssemblyVotes.SingleAsync(
            v => v.Id == vote.Id, TestContext.Current.CancellationToken);
        tracked.OpenedByUserId = officer;
        tracked.ClosedByUserId = officer;
        _fx.Db.AssemblyVotePeeks.Add(new AssemblyVotePeek
        {
            Id = Guid.NewGuid(),
            VoteId = vote.Id,
            AdminUserId = officer,
            PeekedAt = _fx.Clock.GetCurrentInstant()
        });
        await _fx.Db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var slices = await _fx.Service.ContributeForUserAsync(
            officer, TestContext.Current.CancellationToken);

        // The officer is on no roster, so the voting-record slice is empty — without the
        // actor slice their activity would be missing from the export entirely.
        var actions = slices.Should()
            .ContainSingle(s => s.SectionName == AssemblyVoteService.AssemblyVoteActions)
            .Which.Data;
        var json = System.Text.Json.JsonSerializer.Serialize(actions);
        json.Should().Contain("Opened").And.Contain("Closed");

        // Instants are serialized by the export's plain System.Text.Json options, which know
        // nothing about NodaTime: an unformatted Instant lands in the file as "{}".
        json.Should().MatchRegex("\"PeekedAt\":\"[0-9]{4}-");
        json.Should().MatchRegex("\"ClosedAt\":\"[0-9]{4}-");
    }

    [HumansFact]
    public async Task ContributeForUserAsync_WritesBallotTimestampsAsText()
    {
        var vote = await _fx.AddVoteAsync();
        var userId = Guid.NewGuid();
        await _fx.AddRosterRowAsync(vote.Id, userId, isOfficial: true);
        await _fx.Service.CastBallotAsync(
            vote.Id, userId, AssemblyBallotChoice.Yes, null,
            TestContext.Current.CancellationToken);

        var slices = await _fx.Service.ContributeForUserAsync(
            userId, TestContext.Current.CancellationToken);

        var json = System.Text.Json.JsonSerializer.Serialize(
            slices.Single(x => string.Equals(
                x.SectionName, AssemblyVoteService.AssemblyVotes, StringComparison.Ordinal)).Data);
        json.Should().MatchRegex("\"CastAt\":\"[0-9]{4}-");
        json.Should().MatchRegex("\"ClosesAt\":\"[0-9]{4}-");
        json.Should().MatchRegex("\"RecordedAt\":\"[0-9]{4}-");
    }

    [HumansFact]
    public async Task CastBallotAsync_VoteNotOpen_IsRejected()
    {
        var vote = await _fx.AddVoteAsync(status: AssemblyVoteStatus.Closed);
        var userId = Guid.NewGuid();
        await _fx.AddRosterRowAsync(vote.Id, userId, isOfficial: true);

        var outcome = await _fx.Service.CastBallotAsync(
            vote.Id, userId, AssemblyBallotChoice.Yes, null, TestContext.Current.CancellationToken);

        outcome.Should().Be(BallotSubmissionOutcome.VoteNotOpen);
    }

    [HumansFact]
    public async Task CastBallotAsync_RankedVote_DuplicateKeysInRanking_IsRejected()
    {
        var vote = await _fx.AddVoteAsync(
            kind: AssemblyVoteKind.RankedChoice,
            options: [("a", 0), ("b", 1)]);
        var userId = Guid.NewGuid();
        await _fx.AddRosterRowAsync(vote.Id, userId, isOfficial: true);

        var outcome = await _fx.Service.CastBallotAsync(
            vote.Id, userId, AssemblyBallotChoice.Ranked, ["a", "a"],
            TestContext.Current.CancellationToken);

        outcome.Should().Be(BallotSubmissionOutcome.InvalidBallot);
    }

    [HumansFact]
    public async Task CastBallotAsync_RankedVote_UnknownOptionKey_IsRejected()
    {
        var vote = await _fx.AddVoteAsync(
            kind: AssemblyVoteKind.RankedChoice,
            options: [("a", 0), ("b", 1)]);
        var userId = Guid.NewGuid();
        await _fx.AddRosterRowAsync(vote.Id, userId, isOfficial: true);

        var outcome = await _fx.Service.CastBallotAsync(
            vote.Id, userId, AssemblyBallotChoice.Ranked, ["a", "nonexistent"],
            TestContext.Current.CancellationToken);

        outcome.Should().Be(BallotSubmissionOutcome.InvalidBallot);
    }

    [HumansFact]
    public async Task CastBallotAsync_YesNoVote_RankedChoice_IsRejected()
    {
        var vote = await _fx.AddVoteAsync(kind: AssemblyVoteKind.YesNo);
        var userId = Guid.NewGuid();
        await _fx.AddRosterRowAsync(vote.Id, userId, isOfficial: true);

        var outcome = await _fx.Service.CastBallotAsync(
            vote.Id, userId, AssemblyBallotChoice.Ranked, ["a"],
            TestContext.Current.CancellationToken);

        outcome.Should().Be(BallotSubmissionOutcome.InvalidBallot);
    }

    [HumansFact]
    public async Task CastBallotAsync_RankedVote_YesChoice_IsRejected()
    {
        var vote = await _fx.AddVoteAsync(
            kind: AssemblyVoteKind.RankedChoice,
            options: [("a", 0), ("b", 1)]);
        var userId = Guid.NewGuid();
        await _fx.AddRosterRowAsync(vote.Id, userId, isOfficial: true);

        var outcome = await _fx.Service.CastBallotAsync(
            vote.Id, userId, AssemblyBallotChoice.Yes, null,
            TestContext.Current.CancellationToken);

        outcome.Should().Be(BallotSubmissionOutcome.InvalidBallot);
    }

    [HumansFact]
    public async Task CastBallotAsync_RankedVote_PartialRanking_IsAccepted()
    {
        var vote = await _fx.AddVoteAsync(
            kind: AssemblyVoteKind.RankedChoice,
            options: [("a", 0), ("b", 1), ("c", 2)]);
        var userId = Guid.NewGuid();
        await _fx.AddRosterRowAsync(vote.Id, userId, isOfficial: true);

        var outcome = await _fx.Service.CastBallotAsync(
            vote.Id, userId, AssemblyBallotChoice.Ranked, ["b"],
            TestContext.Current.CancellationToken);

        outcome.Should().Be(BallotSubmissionOutcome.Recorded);
    }

    [HumansFact]
    public async Task Read_AfterClosesAtPasses_SettlesTheVoteClosedWithoutTheLapseJob()
    {
        var vote = await _fx.AddVoteAsync(
            closesAt: _fx.Clock.GetCurrentInstant() + Duration.FromMinutes(5));
        var userId = Guid.NewGuid();
        await _fx.AddRosterRowAsync(vote.Id, userId, isOfficial: true);

        _fx.Clock.AdvanceMinutes(10);

        var detail = await _fx.Service.GetVoteForMemberAsync(
            vote.Id, userId, TestContext.Current.CancellationToken);

        detail!.Status.Should().Be(AssemblyVoteStatus.Closed);
        var stored = await _fx.Db.AssemblyVotes
            .AsNoTracking()
            .FirstAsync(v => v.Id == vote.Id, TestContext.Current.CancellationToken);
        stored.Status.Should().Be(AssemblyVoteStatus.Closed);
        stored.ResultJson.Should().NotBeNull();
        stored.ClosedByUserId.Should().BeNull();
    }

    [HumansFact]
    public async Task Read_TwiceAfterLapse_DoesNotRecomputeOrDoubleStoreTheResult()
    {
        var vote = await _fx.AddVoteAsync(
            closesAt: _fx.Clock.GetCurrentInstant() + Duration.FromMinutes(5));
        var userId = Guid.NewGuid();
        await _fx.AddRosterRowAsync(vote.Id, userId, isOfficial: true);
        _fx.Clock.AdvanceMinutes(10);

        await _fx.Service.GetVoteForMemberAsync(vote.Id, userId, TestContext.Current.CancellationToken);
        var firstResultJson = (await _fx.Db.AssemblyVotes
            .AsNoTracking()
            .FirstAsync(v => v.Id == vote.Id, TestContext.Current.CancellationToken)).ResultJson;

        _fx.Clock.AdvanceMinutes(5);
        await _fx.Service.GetVoteForMemberAsync(vote.Id, userId, TestContext.Current.CancellationToken);

        var secondResultJson = (await _fx.Db.AssemblyVotes
            .AsNoTracking()
            .FirstAsync(v => v.Id == vote.Id, TestContext.Current.CancellationToken)).ResultJson;
        secondResultJson.Should().Be(firstResultJson);
        await _fx.Audit.Received(1).LogAsync(
            GovernanceAuditActions.AssemblyVoteClosed,
            Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task RunLapseAndReminderSweepAsync_ClosesLapsedVotes()
    {
        var vote = await _fx.AddVoteAsync(
            closesAt: _fx.Clock.GetCurrentInstant() + Duration.FromMinutes(5));
        _fx.Clock.AdvanceMinutes(10);

        var closedCount = await _fx.Service.RunSweepAsync(
            TestContext.Current.CancellationToken);

        closedCount.Should().Be(1);
        var stored = await _fx.Db.AssemblyVotes
            .AsNoTracking()
            .FirstAsync(v => v.Id == vote.Id, TestContext.Current.CancellationToken);
        stored.Status.Should().Be(AssemblyVoteStatus.Closed);
    }

    [HumansFact]
    public async Task StopAsync_AlreadyClosed_ReturnsWrongState()
    {
        var vote = await _fx.AddVoteAsync(status: AssemblyVoteStatus.Closed);

        var result = await _fx.Service.StopAsync(
            vote.Id, Guid.NewGuid(), TestContext.Current.CancellationToken);

        result.Should().Be(AssemblyVoteActionResult.WrongState);
    }

    [HumansFact]
    public async Task StopAsync_AlreadyCancelled_ReturnsWrongState()
    {
        var vote = await _fx.AddVoteAsync(status: AssemblyVoteStatus.Cancelled);

        var result = await _fx.Service.StopAsync(
            vote.Id, Guid.NewGuid(), TestContext.Current.CancellationToken);

        result.Should().Be(AssemblyVoteActionResult.WrongState);
    }

    [HumansFact]
    public async Task CancelAsync_AlreadyClosed_ReturnsWrongState()
    {
        var vote = await _fx.AddVoteAsync(status: AssemblyVoteStatus.Closed);

        var result = await _fx.Service.CancelAsync(
            vote.Id, "reason", Guid.NewGuid(), TestContext.Current.CancellationToken);

        result.Should().Be(AssemblyVoteActionResult.WrongState);
    }

    [HumansFact]
    public async Task ExtendAsync_AlreadyClosed_ReturnsWrongState()
    {
        var vote = await _fx.AddVoteAsync(status: AssemblyVoteStatus.Closed);

        var result = await _fx.Service.ExtendAsync(
            vote.Id, _fx.Clock.GetCurrentInstant() + Duration.FromDays(2), Guid.NewGuid(),
            TestContext.Current.CancellationToken);

        result.Should().Be(AssemblyVoteActionResult.WrongState);
    }

    [HumansFact]
    public async Task CastBallotAsync_OnCancelledVote_IsRejected()
    {
        var vote = await _fx.AddVoteAsync(status: AssemblyVoteStatus.Cancelled);
        var userId = Guid.NewGuid();
        await _fx.AddRosterRowAsync(vote.Id, userId, isOfficial: true);

        var outcome = await _fx.Service.CastBallotAsync(
            vote.Id, userId, AssemblyBallotChoice.Yes, null, TestContext.Current.CancellationToken);

        outcome.Should().Be(BallotSubmissionOutcome.VoteNotOpen);
    }

    [HumansFact]
    public async Task OpenAsync_NonDraftVote_ReturnsWrongStateAndNeverReopens()
    {
        var vote = await _fx.AddVoteAsync(status: AssemblyVoteStatus.Closed);

        var (result, _) = await _fx.Service.OpenAsync(
            vote.Id, Guid.NewGuid(), TestContext.Current.CancellationToken);

        result.Should().Be(AssemblyVoteActionResult.WrongState);
    }

    [HumansFact]
    public async Task EraseForUserAsync_TombstonesRosterRow_AndLeavesTheStoredResultIntact()
    {
        var vote = await _fx.AddVoteAsync(status: AssemblyVoteStatus.Closed);
        var userId = Guid.NewGuid();
        var roster = await _fx.AddRosterRowAsync(vote.Id, userId, isOfficial: true);
        await _fx.AddBallotAsync(vote.Id, roster.Id, AssemblyBallotChoice.Yes);

        // Close the vote for real so it carries a stored result to protect.
        _fx.Db.ChangeTracker.Clear();
        var stored = await _fx.Db.AssemblyVotes.FirstAsync(v => v.Id == vote.Id, TestContext.Current.CancellationToken);
        stored.ResultJson = "{\"official\":{}}";
        await _fx.Db.SaveChangesAsync(TestContext.Current.CancellationToken);
        _fx.Db.ChangeTracker.Clear();

        await _fx.Service.EraseForUserAsync(userId, TestContext.Current.CancellationToken);

        var rosterAfter = await _fx.Db.AssemblyVoteRosterEntries
            .AsNoTracking()
            .FirstAsync(r => r.Id == roster.Id, TestContext.Current.CancellationToken);
        rosterAfter.UserId.Should().BeNull();

        var voteAfter = await _fx.Db.AssemblyVotes
            .AsNoTracking()
            .FirstAsync(v => v.Id == vote.Id, TestContext.Current.CancellationToken);
        voteAfter.ResultJson.Should().Be("{\"official\":{}}");

        var ballotAfter = await _fx.Db.AssemblyBallots
            .AsNoTracking()
            .FirstAsync(b => b.RosterId == roster.Id, TestContext.Current.CancellationToken);
        ballotAfter.Choice.Should().Be(AssemblyBallotChoice.Yes);
    }

    [HumansFact]
    public void ErasureDeclaration_DeclaresPartialRetentionForAssemblyVotes()
    {
        _fx.Service.ErasureDeclaration.Should().ContainKey(
            AssemblyVoteService.AssemblyVotes);
    }

    // An elapsed vote is closed for every purpose, admin actions included.

    [HumansFact]
    public async Task CancelAsync_AfterClosesAtPasses_IsRejectedAndTheStoredResultSurvives()
    {
        var vote = await _fx.AddVoteAsync(
            closesAt: _fx.Clock.GetCurrentInstant() + Duration.FromMinutes(5));
        var userId = Guid.NewGuid();
        var roster = await _fx.AddRosterRowAsync(vote.Id, userId, isOfficial: true);
        await _fx.AddBallotAsync(vote.Id, roster.Id, AssemblyBallotChoice.Yes);

        _fx.Clock.AdvanceMinutes(10);

        var result = await _fx.Service.CancelAsync(
            vote.Id, "changed our minds", Guid.NewGuid(), TestContext.Current.CancellationToken);

        result.Should().Be(AssemblyVoteActionResult.WrongState);
        var stored = await _fx.Db.AssemblyVotes
            .AsNoTracking()
            .FirstAsync(v => v.Id == vote.Id, TestContext.Current.CancellationToken);
        stored.Status.Should().Be(AssemblyVoteStatus.Closed);
        stored.ResultJson.Should().NotBeNull();
        stored.CancelReason.Should().BeNull();
    }

    [HumansFact]
    public async Task StopAsync_AfterClosesAtPasses_IsRejectedAndTheLapseIsNotAttributedToTheAdmin()
    {
        var vote = await _fx.AddVoteAsync(
            closesAt: _fx.Clock.GetCurrentInstant() + Duration.FromMinutes(5));
        var adminId = Guid.NewGuid();

        _fx.Clock.AdvanceMinutes(10);

        var result = await _fx.Service.StopAsync(
            vote.Id, adminId, TestContext.Current.CancellationToken);

        result.Should().Be(AssemblyVoteActionResult.WrongState);
        var stored = await _fx.Db.AssemblyVotes
            .AsNoTracking()
            .FirstAsync(v => v.Id == vote.Id, TestContext.Current.CancellationToken);
        stored.Status.Should().Be(AssemblyVoteStatus.Closed);
        stored.ClosedByUserId.Should().BeNull();
    }

    [HumansTheory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task DraftForm_MalformedKind_DoesNotCreateOrReplaceRankedOptions(bool edit, bool malformed)
    {
        var ct = TestContext.Current.CancellationToken;
        var vote = await _fx.AddVoteAsync(status: AssemblyVoteStatus.Draft,
            kind: AssemblyVoteKind.RankedChoice, options: [("a", 0), ("b", 1)]);
        var draft = _fx.DraftFor(vote, AssemblyVoteKind.RankedChoice, ["a", "b"]);
        var model = AssemblyVoteDraftFormViewModel.FromDraft(vote.Id,
            draft with { Options = draft.Options.Reverse().ToList() }, FixedOrgTimeZone.Madrid.Zone);
        model.Options.Select(option => option.Key).Should().Equal("a", "b");
        model.Kind = AssemblyVoteKind.YesNo; // The default left by a failed Kind binding is itself valid.
        var actorId = Guid.NewGuid();
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, actorId.ToString())], "test"))
        };
        _fx.Users.GetUserInfoAsync(actorId, Arg.Any<CancellationToken>())
            .Returns(UserInfo.Create(new User { Id = actorId }, [], [], null));
        var controller = new GovernanceVotesAdminController(_fx.Users, _fx.Service, FixedOrgTimeZone.Madrid,
            Substitute.For<IStringLocalizer<GovernanceResource>>(), NullLogger<GovernanceVotesAdminController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = http },
            TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>())
        };
        if (malformed) controller.ModelState.AddModelError(nameof(model.Kind), "Invalid value.");
        _fx.Audit.ClearReceivedCalls();

        var result = edit
            ? await controller.Edit(vote.Id, model, null, ct)
            : await controller.Create(model, null, ct);

        if (malformed) result.Should().BeOfType<ViewResult>().Which.Model.Should().BeSameAs(model);
        else result.Should().BeOfType<RedirectToActionResult>();
        (await _fx.Db.AssemblyVotes.CountAsync(ct)).Should().Be(1);
        var stored = await _fx.Db.AssemblyVotes.AsNoTracking().SingleAsync(ct);
        stored.Kind.Should().Be(malformed ? AssemblyVoteKind.RankedChoice : AssemblyVoteKind.YesNo);
        var keys = await _fx.Db.AssemblyVoteOptions.AsNoTracking().Where(o => o.VoteId == vote.Id)
            .Select(o => o.Key).ToListAsync(ct);
        keys.Should().BeEquivalentTo(malformed ? ["a", "b"] : Array.Empty<string>());
        if (malformed) _fx.Audit.ReceivedCalls().Should().BeEmpty();
    }

    [HumansTheory]
    [InlineData(false, "Kind", true)]
    [InlineData(true, "Kind", true)]
    [InlineData(false, "RequiredMajority", false)]
    [InlineData(true, "RequiredMajority", false)]
    [InlineData(false, "IndicativeAudience", false)]
    [InlineData(true, "IndicativeAudience", false)]
    [InlineData(false, "BallotDisclosure", false)]
    [InlineData(true, "BallotDisclosure", false)]
    [InlineData(false, "OfficialCulture", false)]
    [InlineData(true, "OfficialCulture", false)]
    [InlineData(false, "", false)]
    [InlineData(true, "", false)]
    [InlineData(false, "", true)]
    [InlineData(true, "", true)]
    public async Task Draft_forms_require_explicit_voting_rules_and_binding_culture(bool edit, string omitted, bool ranked)
    {
        var ct = TestContext.Current.CancellationToken;
        var actor = Guid.NewGuid();
        var zeroChoices = omitted.Length == 0 && !ranked;
        var kind = ranked ? AssemblyVoteKind.RankedChoice : AssemblyVoteKind.YesNo;
        var majority = ranked || zeroChoices ? RequiredMajority.Simple : RequiredMajority.TwoThirds;
        var audience = zeroChoices ? IndicativeAudience.None : IndicativeAudience.AllMembers;
        var disclosure = zeroChoices ? BallotDisclosure.BoardOnly : BallotDisclosure.RosterSeesNames;
        var culture = zeroChoices ? "en" : "es";
        var baseline = new AssemblyVoteDraftFormViewModel
        {
            Title = new(StringComparer.Ordinal) { ["en"] = "Existing", ["es"] = "Anterior" },
            OfficialText = new(StringComparer.Ordinal) { ["en"] = "Motion", ["es"] = "Moción" },
            OfficialCulture = culture,
            Kind = kind,
            RequiredMajority = majority,
            IndicativeAudience = audience,
            BallotDisclosure = disclosure,
            ClosesAt = new DateTime(2026, 9, 2, 15, 0, 0),
            Options = [new() { Key = "a", Label = new(StringComparer.Ordinal) { ["en"] = "A", ["es"] = "A" } },
                new() { Key = "b", Label = new(StringComparer.Ordinal) { ["en"] = "B", ["es"] = "B" } }]
        };
        var voteId = edit ? (await _fx.Service.CreateDraftAsync(baseline.ToDraft(FixedOrgTimeZone.Madrid.Zone), actor, ct)).VoteId : null;
        if (edit) voteId.Should().NotBeNull();
        var registrations = new ServiceCollection().AddLogging();
        registrations.AddControllers();
        using var services = registrations.BuildServiceProvider();
        var http = new DefaultHttpContext
        {
            RequestServices = services,
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, actor.ToString())], "test"))
        };
        _fx.Users.GetUserInfoAsync(actor, Arg.Any<CancellationToken>())
            .Returns(UserInfo.Create(new User { Id = actor }, [], [], null));
        var controller = new GovernanceVotesAdminController(_fx.Users, _fx.Service, FixedOrgTimeZone.Madrid,
            Substitute.For<IStringLocalizer<GovernanceResource>>(), NullLogger<GovernanceVotesAdminController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = http },
            TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>()),
            Url = Substitute.For<IUrlHelper>()
        };
        var fields = new Dictionary<string, StringValues>(StringComparer.Ordinal)
        {
            ["Title[en]"] = "Changed",
            ["Title[es]"] = "Cambiada",
            ["OfficialText[en]"] = "Motion",
            ["OfficialText[es]"] = "Moción",
            ["OfficialCulture"] = culture,
            ["Kind"] = ((int)kind).ToString(CultureInfo.InvariantCulture),
            ["RequiredMajority"] = ((int)majority).ToString(CultureInfo.InvariantCulture),
            ["IndicativeAudience"] = ((int)audience).ToString(CultureInfo.InvariantCulture),
            ["BallotDisclosure"] = ((int)disclosure).ToString(CultureInfo.InvariantCulture),
            ["ClosesAt"] = "2026-09-02T15:00",
            ["Options[0].Key"] = "a",
            ["Options[0].Label[en]"] = "A",
            ["Options[0].Label[es]"] = "A",
            ["Options[1].Key"] = "b",
            ["Options[1].Label[en]"] = "B",
            ["Options[1].Label[es]"] = "B"
        };
        if (omitted.Length > 0) fields.Remove(omitted);
        var metadata = services.GetRequiredService<IModelMetadataProvider>().GetMetadataForType(typeof(AssemblyVoteDraftFormViewModel));
        var binder = services.GetRequiredService<IModelBinderFactory>().CreateBinder(new ModelBinderFactoryContext
        {
            Metadata = metadata,
            CacheToken = typeof(AssemblyVoteDraftFormViewModel)
        });
        var binding = DefaultModelBindingContext.CreateBindingContext(controller.ControllerContext,
            new FormValueProvider(BindingSource.Form, new FormCollection(fields), CultureInfo.InvariantCulture),
            metadata, bindingInfo: null, modelName: "");
        await binder.BindModelAsync(binding);
        var model = (AssemblyVoteDraftFormViewModel)binding.Result.Model!;
        services.GetRequiredService<IObjectModelValidator>().Validate(controller.ControllerContext, binding.ValidationState, "", model);
        model.Title.Should().ContainKey("en").WhoseValue.Should().Be("Changed");
        model.OfficialText.Should().ContainKey("es").WhoseValue.Should().Be("Moción");
        model.ClosesAt.Should().Be(new DateTime(2026, 9, 2, 15, 0, 0));
        if (omitted.Length == 0) controller.ModelState.IsValid.Should().BeTrue();
        _fx.Audit.ClearReceivedCalls();

        var result = edit ? await controller.Edit(voteId!.Value, model, null, ct) : await controller.Create(model, null, ct);

        var refused = omitted.Length > 0;
        if (refused)
        {
            result.Should().BeOfType<ViewResult>().Which.Model.Should().BeSameAs(model);
            controller.ModelState[omitted]!.Errors.Should().ContainSingle();
            _fx.Audit.ReceivedCalls().Should().BeEmpty();
        }
        else result.Should().BeOfType<RedirectToActionResult>();
        var votes = await _fx.Db.AssemblyVotes.AsNoTracking().ToListAsync(ct);
        votes.Should().HaveCount(refused && !edit ? 0 : 1);
        if (votes.Count == 0) return;
        var stored = votes.Single();
        stored.Title.Resolve("en", stored.OfficialCulture).Should().Be(refused ? "Existing" : "Changed");
        stored.Kind.Should().Be(kind);
        stored.RequiredMajority.Should().Be(majority);
        stored.IndicativeAudience.Should().Be(audience);
        stored.BallotDisclosure.Should().Be(disclosure);
        stored.OfficialCulture.Should().Be(culture);
        (await _fx.Db.AssemblyVoteOptions.AsNoTracking().Where(o => o.VoteId == stored.Id).Select(o => o.Key).ToListAsync(ct))
            .Should().BeEquivalentTo(ranked ? ["a", "b"] : Array.Empty<string>());
    }

    [HumansFact]
    public async Task UpdateDraftAsync_OnARankedDraft_ReplacesTheOptions()
    {
        var vote = await _fx.AddVoteAsync(
            status: AssemblyVoteStatus.Draft,
            kind: AssemblyVoteKind.RankedChoice,
            options: [("a", 0), ("b", 1)]);

        var result = await _fx.Service.UpdateDraftAsync(
            vote.Id,
            _fx.DraftFor(vote, AssemblyVoteKind.RankedChoice, ["c", "d"]),
            Guid.NewGuid(),
            TestContext.Current.CancellationToken);

        result.Should().Be(AssemblyVoteActionResult.Ok);
        var keys = await _fx.Db.AssemblyVoteOptions
            .AsNoTracking()
            .Where(o => o.VoteId == vote.Id)
            .Select(o => o.Key)
            .ToListAsync(TestContext.Current.CancellationToken);
        keys.Should().BeEquivalentTo(["c", "d"]);
    }

    [HumansFact]
    public async Task Read_AfterClosesAtPasses_StampsTheAnnouncedClosingTimeNotTheObservation()
    {
        var closesAt = _fx.Clock.GetCurrentInstant() + Duration.FromMinutes(5);
        var vote = await _fx.AddVoteAsync(closesAt: closesAt);

        // Nobody looks for 45 minutes. The acta must still say the vote closed when it said
        // it would, not when the sweep got round to it.
        _fx.Clock.AdvanceMinutes(50);

        await _fx.Service.GetVoteForMemberAsync(
            vote.Id, Guid.NewGuid(), TestContext.Current.CancellationToken);

        var stored = await _fx.Db.AssemblyVotes
            .AsNoTracking()
            .FirstAsync(v => v.Id == vote.Id, TestContext.Current.CancellationToken);
        stored.ClosedAt.Should().Be(closesAt);
    }

    [HumansFact]
    public async Task StopAsync_StampsTheMomentTheAdminStopped()
    {
        var vote = await _fx.AddVoteAsync(
            closesAt: _fx.Clock.GetCurrentInstant() + Duration.FromHours(6));
        var adminId = Guid.NewGuid();

        var result = await _fx.Service.StopAsync(
            vote.Id, adminId, TestContext.Current.CancellationToken);

        result.Should().Be(AssemblyVoteActionResult.Ok);
        var stored = await _fx.Db.AssemblyVotes
            .AsNoTracking()
            .FirstAsync(v => v.Id == vote.Id, TestContext.Current.CancellationToken);
        stored.ClosedAt.Should().Be(_fx.Clock.GetCurrentInstant(),
            "an Admin stop really does close the vote now, unlike a lapse");
    }

    [HumansFact]
    public async Task StoredResult_RoundTripsItsComputedAtInstant()
    {
        var vote = await _fx.AddVoteAsync(
            closesAt: _fx.Clock.GetCurrentInstant() + Duration.FromMinutes(5));
        var userId = Guid.NewGuid();
        var roster = await _fx.AddRosterRowAsync(vote.Id, userId, isOfficial: true);
        await _fx.AddBallotAsync(vote.Id, roster.Id, AssemblyBallotChoice.Yes);

        _fx.Clock.AdvanceMinutes(10);

        var results = await _fx.Service.GetResultsAsync(
            vote.Id, userId, viewerIsBoardOrAdmin: false, TestContext.Current.CancellationToken);

        results!.Result.ComputedAt.Should().NotBe(Instant.MinValue,
            "an Instant needs NodaTime's converters — the default ones silently read back MinValue");
        results.Result.ComputedAt.Should().Be(_fx.Clock.GetCurrentInstant());
    }

    [HumansFact]
    public async Task CreateDraftAsync_OnARankedDraftWithAnUnlabelledOption_IsRejected()
    {
        var draft = new AssemblyVoteDraft(
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["en"] = "Test vote" },
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["en"] = "Text" },
            "en",
            null,
            AssemblyVoteKind.RankedChoice,
            RequiredMajority.Simple,
            IndicativeAudience.None,
            BallotDisclosure.BoardOnly,
            null,
            _fx.Clock.GetCurrentInstant() + Duration.FromDays(1),
            [
                new AssemblyVoteDraftOption("a", 0,
                    new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["en"] = "Option A" }),
                new AssemblyVoteDraftOption("b", 1,
                    new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase))
            ]);

        var (voteId, _) = await _fx.Service.CreateDraftAsync(
            draft, Guid.NewGuid(), TestContext.Current.CancellationToken);

        voteId.Should().BeNull(
            "an option with a key but no label would open as a blank line on a binding ballot");
    }

    [HumansFact]
    public async Task ReassignAsync_AuditsEveryVoteTheMergedAccountWasRosteredOn()
    {
        var vote = await _fx.AddVoteAsync();
        var source = Guid.NewGuid();
        var target = Guid.NewGuid();
        var sourceRoster = await _fx.AddRosterRowAsync(vote.Id, source, isOfficial: true);
        await _fx.AddRosterRowAsync(vote.Id, target, isOfficial: true);
        await _fx.AddBallotAsync(vote.Id, sourceRoster.Id, AssemblyBallotChoice.Yes);

        var actor = Guid.NewGuid();
        await _fx.Service.ReassignAsync(
            source, target, actor, _fx.Clock.GetCurrentInstant(),
            TestContext.Current.CancellationToken);

        // The merge leaves the roster row and the ballot alone, so the visible record that
        // it found them is the audit entry — on the vote, which is the entity a Board member
        // can actually open.
        await _fx.Audit.Received(1).LogAsync(
            GovernanceAuditActions.AssemblyVoteRosterMerged,
            "AssemblyVote",
            vote.Id,
            Arg.Is<string>(d => d.Contains(source.ToString(), StringComparison.Ordinal)),
            actor,
            vote.Id,
            "AssemblyVote");
    }

    [HumansFact]
    public async Task PreFillTranslationsAsync_FillsBlanksAndLeavesAuthoredTextAlone()
    {
        var vote = await _fx.AddVoteAsync(
            status: AssemblyVoteStatus.Draft,
            kind: AssemblyVoteKind.RankedChoice,
            options: [("a", 0), ("b", 1)]);

        // The author already wrote the Spanish title themselves; only the blanks may be filled.
        var tracked = await _fx.Db.AssemblyVotes.SingleAsync(
            v => v.Id == vote.Id, TestContext.Current.CancellationToken);
        tracked.Title = new GovernanceLocalizedText(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["en"] = "Test vote",
            ["es"] = "Mi propio título"
        });
        await _fx.Db.SaveChangesAsync(TestContext.Current.CancellationToken);
        _fx.Db.ChangeTracker.Clear();

        StubTranslation("es");

        var filled = await _fx.Service.PreFillTranslationsAsync(
            vote.Id, ["en", "es"], Guid.NewGuid(), TestContext.Current.CancellationToken);

        // Official text and the two option labels — the authored Spanish title is not one of them.
        filled.Should().Be(3);

        var stored = await _fx.Db.AssemblyVotes
            .Include(v => v.Options)
            .AsNoTracking()
            .SingleAsync(v => v.Id == vote.Id, TestContext.Current.CancellationToken);

        stored.Title.Resolve("es", "en").Should().Be("Mi propio título",
            "a machine translation never overwrites what the Board wrote");
        stored.Title.Resolve("en", "en").Should().Be("Test vote");
        stored.OfficialText.Resolve("es", "en").Should().Be("ES:Text");
        stored.Options.Single(o => string.Equals(o.Key, "a", StringComparison.Ordinal))
            .Label.Resolve("es", "en").Should().Be("ES:a");
        stored.Options.Single(o => string.Equals(o.Key, "b", StringComparison.Ordinal))
            .Label.Resolve("es", "en").Should().Be("ES:b");
    }

    [HumansFact]
    public async Task PreFillTranslationsAsync_OnAnOpenVote_ChangesNothing()
    {
        var vote = await _fx.AddVoteAsync(status: AssemblyVoteStatus.Open);
        StubTranslation("es");

        var filled = await _fx.Service.PreFillTranslationsAsync(
            vote.Id, ["en", "es"], Guid.NewGuid(), TestContext.Current.CancellationToken);

        filled.Should().Be(0,
            "translating a motion the electorate is already voting on would change what some members read");
        await _fx.Translation.DidNotReceive().TranslateAsync(
            Arg.Any<IReadOnlyList<string>>(), Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<CancellationToken>());

        var stored = await _fx.Db.AssemblyVotes.AsNoTracking()
            .SingleAsync(v => v.Id == vote.Id, TestContext.Current.CancellationToken);
        stored.Title.HasCulture("es").Should().BeFalse();
    }

    [HumansFact]
    public async Task PreFillTranslationsAsync_WhenTheDraftIsEditedWhileTranslating_WritesNothing()
    {
        var vote = await _fx.AddVoteAsync(status: AssemblyVoteStatus.Draft);

        // The Board rewrites the motion while the translator is waiting on Google. The draft
        // is still a draft, so only the revision it was read at can catch this.
        _fx.Translation.TranslateAsync(
                Arg.Any<IReadOnlyList<string>>(), "en", "es", Arg.Any<CancellationToken>())
            .Returns(async ci =>
            {
                var tracked = await _fx.Db.AssemblyVotes.SingleAsync(
                    v => v.Id == vote.Id, TestContext.Current.CancellationToken);
                tracked.Title = new GovernanceLocalizedText(
                    new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["en"] = "The motion the Board actually wants"
                    });
                tracked.UpdatedAt = _fx.Clock.GetCurrentInstant() + Duration.FromMinutes(5);
                await _fx.Db.SaveChangesAsync(TestContext.Current.CancellationToken);
                _fx.Db.ChangeTracker.Clear();

                return [.. ci.Arg<IReadOnlyList<string>>().Select(t => "ES:" + t)];
            });

        var filled = await _fx.Service.PreFillTranslationsAsync(
            vote.Id, ["en", "es"], Guid.NewGuid(), TestContext.Current.CancellationToken);

        filled.Should().Be(0, "nothing was stored, so nothing was filled");

        var stored = await _fx.Db.AssemblyVotes.AsNoTracking()
            .SingleAsync(v => v.Id == vote.Id, TestContext.Current.CancellationToken);
        stored.Title.Resolve("en", "en").Should().Be("The motion the Board actually wants",
            "the Board's own wording outranks a machine translation of the wording it replaced");
        stored.Title.HasCulture("es").Should().BeFalse();
    }

    /// <summary>Echoes each source string back prefixed, so a filled blank is recognisable.</summary>
    private void StubTranslation(string target)
    {
        var prefix = target.ToUpperInvariant() + ":";
        _fx.Translation.TranslateAsync(
                Arg.Any<IReadOnlyList<string>>(), "en", target, Arg.Any<CancellationToken>())
            .Returns(ci => Task.FromResult<IReadOnlyList<string>>(
                [.. ci.Arg<IReadOnlyList<string>>().Select(t => prefix + t)]));
    }

    // Post-transition side effects are never allowed to undo the transition.

    [HumansFact]
    public async Task OpenAsync_Succeeds_EvenWhenRecipientLookupThrows()
    {
        var vote = await _fx.AddVoteAsync(status: AssemblyVoteStatus.Draft);
        var asociado = Guid.NewGuid();
        _fx.StubActiveUsers(asociado);
        _fx.Applications.GetActiveApprovedTierUserIdsAsync(
                MembershipTier.Asociado, Arg.Any<LocalDate>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Guid>>([asociado]));

        // Resolving recipients happens after the vote is already persisted Open, and Open is
        // irreversible with no retry path.
        var infos = await _fx.Users.GetUserInfosAsync([asociado], TestContext.Current.CancellationToken);
        _fx.Users.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(call => ResolveRecipientsAsync(call.Arg<CancellationToken>()));

        async ValueTask<IReadOnlyDictionary<Guid, UserInfo>> ResolveRecipientsAsync(CancellationToken ct)
        {
            var lookupVote = await _fx.Db.AssemblyVotes.AsNoTracking().SingleAsync(v => v.Id == vote.Id, ct);
            if (lookupVote.Status == AssemblyVoteStatus.Open)
                throw new InvalidOperationException("recipient lookup is down");
            return infos;
        }

        var (result, _) = await _fx.Service.OpenAsync(
            vote.Id, Guid.NewGuid(), TestContext.Current.CancellationToken);

        result.Should().Be(AssemblyVoteActionResult.Ok);

        var stored = await _fx.Db.AssemblyVotes.AsNoTracking()
            .SingleAsync(v => v.Id == vote.Id, TestContext.Current.CancellationToken);
        stored.Status.Should().Be(AssemblyVoteStatus.Open,
            "the roster is snapshotted and the vote is open — a failed lookup cannot unwind that");
    }

    [HumansFact]
    public async Task CancelAsync_WithAnOverlongReason_IsRejected()
    {
        var vote = await _fx.AddVoteAsync();

        var result = await _fx.Service.CancelAsync(
            vote.Id, new string('x', 4001), Guid.NewGuid(),
            TestContext.Current.CancellationToken);

        result.Should().Be(AssemblyVoteActionResult.Invalid,
            "the column is varchar(4000) — an over-long reason is a rejection, not a 500");

        var stored = await _fx.Db.AssemblyVotes.AsNoTracking()
            .SingleAsync(v => v.Id == vote.Id, TestContext.Current.CancellationToken);
        stored.Status.Should().Be(AssemblyVoteStatus.Open);
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelAsync_WithANearMaximumReason_PreservesTheFullAuditReason(bool splitPair)
    {
        var vote = await _fx.AddVoteAsync();
        var prefix = $"Cancelled assembly vote {vote.Id}: ";
        var reason = splitPair
            ? new string('x', 3998 - prefix.Length) + "😀" + new string('y', prefix.Length)
            : new string('x', 4000);
        var expectedDescription = prefix + reason;

        await _fx.Service.CancelAsync(
            vote.Id, reason, Guid.NewGuid(), TestContext.Current.CancellationToken);

        await _fx.Audit.Received(1).LogAsync(
            GovernanceAuditActions.AssemblyVoteCancelled, Arg.Any<string>(), Arg.Any<Guid>(),
            Arg.Is<string>(d => string.Equals(d, expectedDescription, StringComparison.Ordinal)), Arg.Any<Guid>(),
            Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task ReassignAsync_MovesTheVoteActorReferencesToTheSurvivingAccount()
    {
        var source = Guid.NewGuid();
        var target = Guid.NewGuid();
        var vote = await _fx.AddVoteAsync(status: AssemblyVoteStatus.Closed);

        var tracked = await _fx.Db.AssemblyVotes.SingleAsync(
            v => v.Id == vote.Id, TestContext.Current.CancellationToken);
        tracked.CreatedByUserId = source;
        tracked.OpenedByUserId = source;
        tracked.ClosedByUserId = source;
        _fx.Db.AssemblyVotePeeks.Add(new AssemblyVotePeek
        {
            Id = Guid.NewGuid(),
            VoteId = vote.Id,
            AdminUserId = source,
            PeekedAt = _fx.Clock.GetCurrentInstant()
        });
        await _fx.Db.SaveChangesAsync(TestContext.Current.CancellationToken);
        _fx.Db.ChangeTracker.Clear();

        await _fx.Service.ReassignAsync(
            source, target, Guid.NewGuid(), _fx.Clock.GetCurrentInstant(),
            TestContext.Current.CancellationToken);

        var stored = await _fx.Db.AssemblyVotes.AsNoTracking()
            .SingleAsync(v => v.Id == vote.Id, TestContext.Current.CancellationToken);
        stored.ClosedByUserId.Should().Be(target,
            "the acta names the closer, and the source account is about to become a tombstone");
        stored.OpenedByUserId.Should().Be(target);
        stored.CreatedByUserId.Should().Be(target,
            "otherwise the author's GDPR export loses every vote they drafted");

        var peek = await _fx.Db.AssemblyVotePeeks.AsNoTracking()
            .SingleAsync(p => p.VoteId == vote.Id, TestContext.Current.CancellationToken);
        peek.AdminUserId.Should().Be(target,
            "the peek list is published on the results page and must name the surviving human");
    }

    /// <summary>
    /// One actor column per vote, which is the shape a real merge meets: a motion is usually
    /// drafted by one admin, opened by another and stopped by a third. The test above puts the
    /// merged account in all three columns of one row, so it passes even if the query that
    /// selects the rows stops looking at one of the columns — that row still loads through
    /// another. Here each row has exactly one way in.
    /// </summary>
    [HumansFact]
    public async Task ReassignAsync_MovesEachActorColumn_WhenItIsTheOnlyOneOnTheVote()
    {
        var source = Guid.NewGuid();
        var target = Guid.NewGuid();
        var other = Guid.NewGuid();

        var drafted = await _fx.AddVoteAsync(status: AssemblyVoteStatus.Closed);
        var opened = await _fx.AddVoteAsync(status: AssemblyVoteStatus.Closed);
        var closed = await _fx.AddVoteAsync(status: AssemblyVoteStatus.Closed);

        var ct = TestContext.Current.CancellationToken;

        var draftedRow = await _fx.Db.AssemblyVotes.SingleAsync(v => v.Id == drafted.Id, ct);
        draftedRow.CreatedByUserId = source;
        draftedRow.OpenedByUserId = other;
        draftedRow.ClosedByUserId = other;

        var openedRow = await _fx.Db.AssemblyVotes.SingleAsync(v => v.Id == opened.Id, ct);
        openedRow.CreatedByUserId = other;
        openedRow.OpenedByUserId = source;
        openedRow.ClosedByUserId = null;

        var closedRow = await _fx.Db.AssemblyVotes.SingleAsync(v => v.Id == closed.Id, ct);
        closedRow.CreatedByUserId = other;
        closedRow.OpenedByUserId = null;
        closedRow.ClosedByUserId = source;

        await _fx.Db.SaveChangesAsync(ct);
        _fx.Db.ChangeTracker.Clear();

        await _fx.Service.ReassignAsync(
            source, target, Guid.NewGuid(), _fx.Clock.GetCurrentInstant(), ct);

        var storedDrafted = await _fx.Db.AssemblyVotes.AsNoTracking()
            .SingleAsync(v => v.Id == drafted.Id, ct);
        storedDrafted.CreatedByUserId.Should().Be(target);
        storedDrafted.OpenedByUserId.Should().Be(other, "only the merged account's columns move");
        storedDrafted.ClosedByUserId.Should().Be(other);

        var storedOpened = await _fx.Db.AssemblyVotes.AsNoTracking()
            .SingleAsync(v => v.Id == opened.Id, ct);
        storedOpened.OpenedByUserId.Should().Be(target);
        storedOpened.CreatedByUserId.Should().Be(other);
        storedOpened.ClosedByUserId.Should().BeNull();

        var storedClosed = await _fx.Db.AssemblyVotes.AsNoTracking()
            .SingleAsync(v => v.Id == closed.Id, ct);
        storedClosed.ClosedByUserId.Should().Be(target,
            "otherwise the acta loses the closer's name on exactly the votes a real merge touches");
        storedClosed.CreatedByUserId.Should().Be(other);
        storedClosed.OpenedByUserId.Should().BeNull();
    }

    // A snapshot taken before somebody else's transition never undoes it.

    [HumansFact]
    public async Task UpdateAsync_WithASnapshotTakenBeforeTheVoteClosed_WritesNothing()
    {
        var vote = await _fx.AddVoteAsync(
            closesAt: _fx.Clock.GetCurrentInstant() + Duration.FromHours(6));

        // What an Admin's Extend or Cancel form would be holding: the vote as it was Open.
        var stale = await _fx.Repository.GetByIdAsync(
            vote.Id, TestContext.Current.CancellationToken);
        _fx.Db.ChangeTracker.Clear();

        await _fx.Service.StopAsync(
            vote.Id, Guid.NewGuid(), TestContext.Current.CancellationToken);
        _fx.Db.ChangeTracker.Clear();

        var written = await _fx.Repository.UpdateAsync(
            stale!, AssemblyVoteStatus.Open, ct: TestContext.Current.CancellationToken);

        written.Should().BeFalse();
        var stored = await _fx.Db.AssemblyVotes.AsNoTracking()
            .SingleAsync(v => v.Id == vote.Id, TestContext.Current.CancellationToken);
        stored.Status.Should().Be(AssemblyVoteStatus.Closed,
            "a closed vote never reopens, whatever an earlier read was holding");
        stored.ResultJson.Should().NotBeNull("and its stored tally is not blanked either");
    }

    [HumansFact]
    public async Task UpdateAsync_WithALapseCloseReadBeforeAnExtend_WritesNothing()
    {
        var closesAt = _fx.Clock.GetCurrentInstant() + Duration.FromHours(1);
        var vote = await _fx.AddVoteAsync(closesAt: closesAt);

        var stale = await _fx.Repository.GetByIdAsync(
            vote.Id, TestContext.Current.CancellationToken);
        _fx.Db.ChangeTracker.Clear();

        await _fx.Service.ExtendAsync(
            vote.Id, closesAt + Duration.FromHours(4), Guid.NewGuid(),
            TestContext.Current.CancellationToken);
        _fx.Db.ChangeTracker.Clear();

        // The lapse sweep decided from the deadline it read, which the Extend has since moved.
        stale!.Status = AssemblyVoteStatus.Closed;
        stale.ClosedAt = closesAt;
        stale.ClosedByUserId = null;

        var written = await _fx.Repository.UpdateAsync(
            stale, AssemblyVoteStatus.Open, ct: TestContext.Current.CancellationToken);

        written.Should().BeFalse();
        var stored = await _fx.Db.AssemblyVotes.AsNoTracking()
            .SingleAsync(v => v.Id == vote.Id, TestContext.Current.CancellationToken);
        stored.Status.Should().Be(AssemblyVoteStatus.Open,
            "the extension is the newer fact, and the electorate was told the vote is still open");
    }

    [HumansFact]
    public async Task ReplaceOptionsAsync_WithADraftEditReadBeforeTheVoteOpened_WritesNothing()
    {
        var vote = await _fx.AddVoteAsync(
            status: AssemblyVoteStatus.Draft,
            kind: AssemblyVoteKind.RankedChoice,
            options: [("a", 0), ("b", 1)]);

        var asociado = Guid.NewGuid();
        _fx.StubActiveUsers(asociado);
        _fx.Applications.GetActiveApprovedTierUserIdsAsync(
                MembershipTier.Asociado, Arg.Any<LocalDate>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Guid>>([asociado]));

        var stale = await _fx.Repository.GetByIdAsync(
            vote.Id, TestContext.Current.CancellationToken);
        _fx.Db.ChangeTracker.Clear();

        var (opened, _) = await _fx.Service.OpenAsync(
            vote.Id, Guid.NewGuid(), TestContext.Current.CancellationToken);
        opened.Should().Be(AssemblyVoteActionResult.Ok);
        _fx.Db.ChangeTracker.Clear();

        var written = await _fx.Repository.ReplaceOptionsAsync(
            stale!,
            [new AssemblyVoteOption
            {
                Id = Guid.NewGuid(),
                VoteId = vote.Id,
                Key = "c",
                Order = 0,
                Label = new GovernanceLocalizedText(
                    new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["en"] = "C" })
            }],
            TestContext.Current.CancellationToken);

        written.Should().BeFalse();
        var stored = await _fx.Db.AssemblyVotes.AsNoTracking()
            .SingleAsync(v => v.Id == vote.Id, TestContext.Current.CancellationToken);
        stored.Status.Should().Be(AssemblyVoteStatus.Open, "an edit never un-opens a vote");
        var keys = await _fx.Db.AssemblyVoteOptions.AsNoTracking()
            .Where(o => o.VoteId == vote.Id)
            .Select(o => o.Key)
            .ToListAsync(TestContext.Current.CancellationToken);
        keys.Should().BeEquivalentTo(["a", "b"],
            "the electorate is already reading these options");
    }

    [HumansFact]
    public async Task DeleteAsync_OnAVoteThatOpenedSinceItWasRead_DeletesNothing()
    {
        var vote = await _fx.AddVoteAsync(status: AssemblyVoteStatus.Draft);
        var asociado = Guid.NewGuid();
        _fx.StubActiveUsers(asociado);
        _fx.Applications.GetActiveApprovedTierUserIdsAsync(
                MembershipTier.Asociado, Arg.Any<LocalDate>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Guid>>([asociado]));

        var (opened, _) = await _fx.Service.OpenAsync(
            vote.Id, Guid.NewGuid(), TestContext.Current.CancellationToken);
        opened.Should().Be(AssemblyVoteActionResult.Ok);
        _fx.Db.ChangeTracker.Clear();

        var deleted = await _fx.Repository.DeleteAsync(
            vote.Id, TestContext.Current.CancellationToken);

        deleted.Should().BeFalse();
        (await _fx.Db.AssemblyVotes.AsNoTracking()
            .AnyAsync(v => v.Id == vote.Id, TestContext.Current.CancellationToken))
            .Should().BeTrue("the roster is frozen and the electorate has been told to vote");
    }

    [HumansFact]
    public async Task OpenWithRosterAsync_OnAVoteSomebodyElseOpenedFirst_WritesNoSecondRoster()
    {
        var vote = await _fx.AddVoteAsync(status: AssemblyVoteStatus.Draft);
        var asociado = Guid.NewGuid();
        _fx.StubActiveUsers(asociado);
        _fx.Applications.GetActiveApprovedTierUserIdsAsync(
                MembershipTier.Asociado, Arg.Any<LocalDate>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Guid>>([asociado]));

        var (opened, _) = await _fx.Service.OpenAsync(
            vote.Id, Guid.NewGuid(), TestContext.Current.CancellationToken);
        opened.Should().Be(AssemblyVoteActionResult.Ok);
        _fx.Db.ChangeTracker.Clear();

        // A second Open that was building its roster while the first one committed.
        var stored = await _fx.Repository.GetByIdAsync(
            vote.Id, TestContext.Current.CancellationToken);
        _fx.Db.ChangeTracker.Clear();

        var written = await _fx.Repository.OpenWithRosterAsync(
            stored!,
            [new AssemblyVoteRoster
            {
                Id = Guid.NewGuid(),
                VoteId = vote.Id,
                UserId = Guid.NewGuid(),
                IsOfficial = true
            }],
            TestContext.Current.CancellationToken);

        written.Should().BeFalse();
        var roster = await _fx.Db.AssemblyVoteRosterEntries.AsNoTracking()
            .Where(r => r.VoteId == vote.Id)
            .ToListAsync(TestContext.Current.CancellationToken);
        roster.Should().ContainSingle("the roster is written exactly once, at the open that won")
            .Which.UserId.Should().Be(asociado);
    }

    [HumansTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Assembly_delivery_shutdown_finishes_the_accepted_email_and_audits_the_partial_batch(bool opening)
    {
        using var shutdown = new CancellationTokenSource();
        var vote = await _fx.AddVoteAsync(closesAt: _fx.Clock.GetCurrentInstant() + (opening ? Duration.FromDays(5) : Duration.FromHours(12)));
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        _fx.StubActiveUsers(first, second);
        await _fx.AddRosterRowAsync(vote.Id, first, isOfficial: true, notified: !opening);
        await _fx.AddRosterRowAsync(vote.Id, second, isOfficial: true, notified: !opening);
        _fx.Email.SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>()).Returns(async call =>
        {
            await shutdown.CancelAsync();
            call.Arg<CancellationToken>().ThrowIfCancellationRequested();
        });

        var action = () => _fx.Service.RunSweepAsync(shutdown.Token);
        await action.Should().ThrowAsync<OperationCanceledException>();
        var queued = _fx.Email.ReceivedCalls().Should().ContainSingle().Subject.GetArguments()[0].Should().BeOfType<EmailMessage>().Subject;
        var rows = await _fx.Db.AssemblyVoteRosterEntries.AsNoTracking().Where(r => r.VoteId == vote.Id).ToListAsync(TestContext.Current.CancellationToken);
        rows.Count(r => opening ? r.NotifiedAt is not null : r.ReminderSentAt is not null).Should().Be(1);
        await _fx.Audit.Received(1).LogAsync(opening ? GovernanceAuditActions.AssemblyVoteOpened : GovernanceAuditActions.AssemblyVoteRemindersSent,
            GovernanceAuditSubjectTypes.AssemblyVote, vote.Id, Arg.Is<string>(d => d.Contains("to 1 roster member", StringComparison.Ordinal)), AssemblyVoteService.LapseJobName);

        _fx.Email.ClearReceivedCalls();
        _fx.Email.SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        await _fx.Service.RunSweepAsync(TestContext.Current.CancellationToken);
        var retry = _fx.Email.ReceivedCalls().Should().ContainSingle().Subject.GetArguments()[0].Should().BeOfType<EmailMessage>().Subject;
        retry.UserId.Should().NotBe(queued.UserId!.Value);
    }

    public enum AssemblyShutdownBoundary { Enqueue, Stamp, AfterEligibility }

    [HumansTheory]
    [InlineData(true, AssemblyShutdownBoundary.Enqueue)]
    [InlineData(false, AssemblyShutdownBoundary.Enqueue)]
    [InlineData(true, AssemblyShutdownBoundary.Stamp)]
    [InlineData(false, AssemblyShutdownBoundary.Stamp)]
    [InlineData(true, AssemblyShutdownBoundary.AfterEligibility)]
    [InlineData(false, AssemblyShutdownBoundary.AfterEligibility)]
    public async Task Assembly_delivery_distinguishes_preparation_from_detached_failures(bool opening, AssemblyShutdownBoundary boundary)
    {
        using var shutdown = new CancellationTokenSource();
        var now = _fx.Clock.GetCurrentInstant();
        var vote = await _fx.AddVoteAsync(closesAt: now + Duration.FromHours(12));
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        _fx.StubActiveUsers(first, second);
        IReadOnlyList<AssemblyVoteRoster> roster =
        [await _fx.AddRosterRowAsync(vote.Id, first, isOfficial: true, notified: !opening),
         await _fx.AddRosterRowAsync(vote.Id, second, isOfficial: true, notified: !opening)];
        var repo = Substitute.For<IAssemblyVoteRepository>();
        repo.GetRosterAsync(vote.Id, shutdown.Token).Returns(roster);
        repo.GetRosterNeedingReminderAsync(vote.Id, shutdown.Token).Returns(roster);
        repo.GetOpenVotesClosingBetweenAsync(now, now + Duration.FromHours(24), shutdown.Token).Returns([vote]);
        repo.GetByIdAsync(vote.Id, shutdown.Token).Returns(async Task<AssemblyVote?> (_) =>
        {
            if (boundary == AssemblyShutdownBoundary.AfterEligibility) await shutdown.CancelAsync();
            return vote;
        });
        var canceled = new OperationCanceledException("Detached delivery failed");
        async Task FailAsync() { await shutdown.CancelAsync(); throw canceled; }
        if (boundary == AssemblyShutdownBoundary.Enqueue)
            _fx.Email.SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>()).Returns(_ => FailAsync());
        if (boundary == AssemblyShutdownBoundary.Stamp)
        {
            repo.StampNotifiedAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<Instant>(), vote.ClosesAt, Arg.Any<CancellationToken>()).Returns(_ => FailAsync());
            repo.StampReminderSentAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<Instant>(), vote.ClosesAt, Arg.Any<CancellationToken>()).Returns(_ => FailAsync());
        }
        var effects = new AssemblyVoteService(repo, _fx.Applications, _fx.SystemRoles, _fx.Teams, _fx.Users,
            _fx.Email, _fx.Messages, _fx.Notifications, _fx.NotificationResolve, _fx.Audit, _fx.Translation, _fx.Clock, FixedOrgTimeZone.Madrid,
            NullLogger<AssemblyVoteService>.Instance);
        var failures = new List<Exception>();
        Func<Task> action = opening ? () => effects.RetryOpenedEmailsAsync(vote, failures, shutdown.Token)
            : () => effects.SendRemindersAsync(now, failures, shutdown.Token);

        await action.Should().ThrowAsync<OperationCanceledException>();
        if (boundary == AssemblyShutdownBoundary.AfterEligibility)
        {
            failures.Should().BeEmpty();
            await _fx.Email.DidNotReceiveWithAnyArgs().SendAsync(default!);
        }
        else
            failures.Should().ContainSingle().Which.Should().BeOfType<InvalidOperationException>().Which.InnerException.Should().BeSameAs(canceled);
    }

    [HumansTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Assembly_sweep_preserves_earlier_delivery_failure_when_a_later_phase_fails(bool shutdownRequested)
    {
        using var shutdown = new CancellationTokenSource();
        var repo = Substitute.For<IAssemblyVoteRepository>();
        var now = _fx.Clock.GetCurrentInstant();
        var earlier = new IOException("Reminder discovery failed");
        Exception later = shutdownRequested ? new OperationCanceledException(shutdown.Token) : new IOException("Lapse discovery failed");
        repo.GetOpenVotesClosingBetweenAsync(now, now + Duration.FromHours(24), shutdown.Token)
            .Returns(Task.FromException<IReadOnlyList<AssemblyVote>>(earlier));
        repo.GetLapsedOpenVotesAsync(now, shutdown.Token).Returns(async Task<IReadOnlyList<AssemblyVote>> (_) =>
        { if (shutdownRequested) await shutdown.CancelAsync(); throw later; });
        var service = new AssemblyVoteService(repo, _fx.Applications, _fx.SystemRoles, _fx.Teams, _fx.Users,
            _fx.Email, _fx.Messages, _fx.Notifications, _fx.NotificationResolve, _fx.Audit, _fx.Translation, _fx.Clock, FixedOrgTimeZone.Madrid,
            NullLogger<AssemblyVoteService>.Instance);

        var action = () => service.RunSweepAsync(shutdown.Token);
        (await action.Should().ThrowAsync<AggregateException>()).Which.InnerExceptions.Should().Equal(earlier, later);
    }

    [HumansFact]
    public async Task RunLapseAndReminderSweepAsync_AuditsTheRemindersItSent()
    {
        var vote = await _fx.AddVoteAsync(
            closesAt: _fx.Clock.GetCurrentInstant() + Duration.FromHours(12));
        var member = Guid.NewGuid();
        _fx.StubActiveUsers(member);
        await _fx.AddRosterRowAsync(vote.Id, member, isOfficial: true);

        await _fx.Service.RunSweepAsync(TestContext.Current.CancellationToken);

        await _fx.Audit.Received(1).LogAsync(
            GovernanceAuditActions.AssemblyVoteRemindersSent,
            GovernanceAuditSubjectTypes.AssemblyVote,
            vote.Id,
            Arg.Any<string>(),
            AssemblyVoteService.LapseJobName);
    }

    [HumansFact]
    public async Task RunLapseAndReminderSweepAsync_MergedRosterRows_AuditsOneMemberNotTwoRows()
    {
        // A merge chain leaves the survivor holding two roster rows. Both are stamped so
        // neither is re-sent, but one email went out, so the audit line the Board reads has to
        // count humans — counting rows overstates who was reminded.
        var vote = await _fx.AddVoteAsync(
            closesAt: _fx.Clock.GetCurrentInstant() + Duration.FromHours(12));
        var source = Guid.NewGuid();
        var survivor = Guid.NewGuid();
        _fx.StubMergedInto(source, survivor);
        await _fx.AddRosterRowAsync(vote.Id, survivor, isOfficial: true);
        await _fx.AddRosterRowAsync(vote.Id, source, isOfficial: false);

        await _fx.Service.RunSweepAsync(TestContext.Current.CancellationToken);

        await _fx.Audit.Received(1).LogAsync(
            GovernanceAuditActions.AssemblyVoteRemindersSent,
            GovernanceAuditSubjectTypes.AssemblyVote,
            vote.Id,
            Arg.Is<string>(m => m.Contains("1 roster member(s)")),
            AssemblyVoteService.LapseJobName);
    }

    [HumansFact]
    public async Task OpenAsync_WhenTheDeadlinePassesWhileTheRosterIsBuilt_IsRejected()
    {
        var vote = await _fx.AddVoteAsync(
            status: AssemblyVoteStatus.Draft,
            closesAt: _fx.Clock.GetCurrentInstant() + Duration.FromMinutes(2));
        var asociado = Guid.NewGuid();
        _fx.StubActiveUsers(asociado);

        // Building the roster reads three other sections; here that takes long enough for the
        // announced deadline to pass.
        _fx.Applications.GetActiveApprovedTierUserIdsAsync(
                MembershipTier.Asociado, Arg.Any<LocalDate>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                _fx.Clock.AdvanceMinutes(5);
                return Task.FromResult<IReadOnlyList<Guid>>([asociado]);
            });

        var (result, _) = await _fx.Service.OpenAsync(
            vote.Id, Guid.NewGuid(), TestContext.Current.CancellationToken);

        result.Should().Be(AssemblyVoteActionResult.Invalid,
            "a vote that opens already lapsed gives its electorate no chance to vote");

        var stored = await _fx.Db.AssemblyVotes.AsNoTracking()
            .SingleAsync(v => v.Id == vote.Id, TestContext.Current.CancellationToken);
        stored.Status.Should().Be(AssemblyVoteStatus.Draft);
        await _fx.Email.DidNotReceive()
            .SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData("")]
    [InlineData(" ")]
    public async Task OpeningEmail_UnreachableRecipientStaysUnstampedUntilAddressIsAvailable(string address)
    {
        var vote = await _fx.AddVoteAsync(closesAt: _fx.Clock.GetCurrentInstant() + Duration.FromDays(3));
        var userId = Guid.NewGuid();
        var row = await _fx.AddRosterRowAsync(vote.Id, userId, isOfficial: true, notified: false);
        var member = UserInfoFixtures.FromUser(new User { Id = userId, BurnerName = "Member", Email = address });
        _fx.Users.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, UserInfo> { [userId] = member });

        await _fx.Service.RunSweepAsync(TestContext.Current.CancellationToken);

        await _fx.Email.DidNotReceive().SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>());
        (await _fx.Db.AssemblyVoteRosterEntries.AsNoTracking()
            .SingleAsync(entry => entry.Id == row.Id, TestContext.Current.CancellationToken))
            .NotifiedAt.Should().BeNull();

        _fx.Users.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, UserInfo> { [userId] = member with { IdentityEmailColumn = "member@example.org" } });
        await _fx.Service.RunSweepAsync(TestContext.Current.CancellationToken);

        await _fx.Email.Received(1).SendAsync(
            Arg.Is<EmailMessage>(message => message.RecipientEmail == "member@example.org"), Arg.Any<CancellationToken>());
        (await _fx.Db.AssemblyVoteRosterEntries.AsNoTracking()
            .SingleAsync(entry => entry.Id == row.Id, TestContext.Current.CancellationToken))
            .NotifiedAt.Should().NotBeNull();
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OpeningAlert_RoutesMergedRosterRowsToOneLiveRecipient(bool lookupFails)
    {
        var ct = TestContext.Current.CancellationToken;
        var vote = await _fx.AddVoteAsync();
        var source = Guid.NewGuid();
        var survivor = Guid.NewGuid();
        var sourceRow = await _fx.AddRosterRowAsync(vote.Id, source, isOfficial: true, notified: false);
        var survivorRow = await _fx.AddRosterRowAsync(vote.Id, survivor, isOfficial: false, notified: false);
        _fx.StubMergedInto(source, survivor);
        if (lookupFails)
            _fx.Users.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
                .Returns(ValueTask.FromException<IReadOnlyDictionary<Guid, UserInfo>>(new IOException("Identity lookup unavailable")));
        var effects = new AssemblyVoteService(_fx.Repository, _fx.Applications, _fx.SystemRoles, _fx.Teams, _fx.Users,
            _fx.Email, _fx.Messages, _fx.Notifications, _fx.NotificationResolve, _fx.Audit, _fx.Translation, _fx.Clock, FixedOrgTimeZone.Madrid,
            NullLogger<AssemblyVoteService>.Instance);

        await effects.AfterTransitionAsync("opening notices", vote.Id,
            token => effects.NotifyRosterOpenedAsync(vote, [sourceRow, survivorRow], token));

        var notice = _fx.Notifications.ReceivedCalls().Should().ContainSingle().Subject.GetArguments();
        notice[0].Should().Be(GovernanceNotificationSources.AssemblyVoteOpened);
        var recipients = (IReadOnlyList<Guid>)notice[4]!;
        if (lookupFails) recipients.Should().BeEquivalentTo(new[] { source, survivor });
        else recipients.Should().ContainSingle().Which.Should().Be(survivor);
        var roster = await _fx.Repository.GetRosterAsync(vote.Id, ct);
        roster.Select(row => row.UserId).Should().BeEquivalentTo(new Guid?[] { source, survivor });
        if (lookupFails)
        {
            roster.Should().OnlyContain(row => row.NotifiedAt == null);
            await _fx.Email.DidNotReceive().SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>());
        }
        else
        {
            roster.Should().OnlyContain(row => row.NotifiedAt != null);
            await _fx.Email.Received(1).SendAsync(
                Arg.Is<EmailMessage>(message => message.UserId == survivor), Arg.Any<CancellationToken>());
        }
    }

    [HumansFact]
    public async Task OpenAsync_RaisesTheInAppNotificationBeforeTheRosterEmails()
    {
        var vote = await _fx.AddVoteAsync(status: AssemblyVoteStatus.Draft);
        var legacyTitle = new string('x', 300);
        var stored = await _fx.Db.AssemblyVotes.SingleAsync(v => v.Id == vote.Id, TestContext.Current.CancellationToken);
        stored.Title = new GovernanceLocalizedText(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["en"] = legacyTitle
        });
        await _fx.Db.SaveChangesAsync(TestContext.Current.CancellationToken);
        _fx.Db.ChangeTracker.Clear();
        var asociado = Guid.NewGuid();
        _fx.StubActiveUsers(asociado);
        _fx.Applications.GetActiveApprovedTierUserIdsAsync(
                MembershipTier.Asociado, Arg.Any<LocalDate>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Guid>>([asociado]));

        // A stop or cancel mid-send resolves this vote's notification by source key, and a
        // row that does not exist yet cannot be resolved — so the notification must not wait
        // behind a roster-long email loop.
        var order = new List<string>();
        string? noticeTitle = null;
        _fx.Notifications.When(n => n.SendAsync(
                Arg.Any<NotificationSourceDefinition>(), Arg.Any<NotificationClass>(),
                Arg.Any<NotificationPriority>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<Guid>>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(),
                Arg.Any<string?>(), Arg.Any<CancellationToken>()))
            .Do(call =>
            {
                order.Add("notification");
                noticeTitle = call.ArgAt<string>(3);
            });
        _fx.Email.When(e => e.SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>()))
            .Do(_ => order.Add("email"));

        (await _fx.Service.OpenAsync(
                vote.Id, Guid.NewGuid(), TestContext.Current.CancellationToken)).Result
            .Should().Be(AssemblyVoteActionResult.Ok);

        order.Should().StartWith(["notification"], "the notification is emitted first");
        order.Should().Contain("email");
        noticeTitle.Should().Be(legacyTitle, "Notifications owns storage previews and retains the full title in its body");
    }

    [HumansFact]
    public async Task OpenAsync_WhenTheVoteIsCancelledMidSend_StopsMailingTheRoster()
    {
        var vote = await _fx.AddVoteAsync(status: AssemblyVoteStatus.Draft);
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        _fx.StubActiveUsers(first, second);
        _fx.Applications.GetActiveApprovedTierUserIdsAsync(
                MembershipTier.Asociado, Arg.Any<LocalDate>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Guid>>([first, second]));

        // An Admin cancels while the opening batch is going out. Everybody left would
        // otherwise be told the vote is open — after the cancellation email, no less.
        var sent = 0;
        _fx.Email.When(e => e.SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>()))
            .Do(_ =>
            {
                if (++sent != 1) return;

                var open = _fx.Db.AssemblyVotes.Single(v => v.Id == vote.Id);
                open.Status = AssemblyVoteStatus.Cancelled;
                open.CancelReason = "called off";
                _fx.Db.SaveChanges();
                _fx.Db.ChangeTracker.Clear();
            });

        (await _fx.Service.OpenAsync(
                vote.Id, Guid.NewGuid(), TestContext.Current.CancellationToken)).Result
            .Should().Be(AssemblyVoteActionResult.Ok);

        sent.Should().Be(1, "the batch ends at the cancellation instead of mailing the rest");
    }

    [HumansFact]
    public async Task OpenAsync_WhenTheDeadlinePassesMidSend_StopsMailingTheRoster()
    {
        var vote = await _fx.AddVoteAsync(
            status: AssemblyVoteStatus.Draft,
            closesAt: _fx.Clock.GetCurrentInstant() + Duration.FromHours(2));
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        _fx.StubActiveUsers(first, second);
        _fx.Applications.GetActiveApprovedTierUserIdsAsync(
                MembershipTier.Asociado, Arg.Any<LocalDate>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Guid>>([first, second]));

        // The announced time passes during the batch. The row is still stored Open until
        // something settles it, so a status-only check would mail the rest of the roster a
        // closing time already gone.
        var sent = 0;
        _fx.Email.When(e => e.SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>()))
            .Do(_ =>
            {
                if (++sent == 1) _fx.Clock.AdvanceHours(3);
            });

        (await _fx.Service.OpenAsync(
                vote.Id, Guid.NewGuid(), TestContext.Current.CancellationToken)).Result
            .Should().Be(AssemblyVoteActionResult.Ok);

        sent.Should().Be(1, "a lapsed deadline ends the batch as surely as a cancellation");
    }

    [HumansFact]
    public async Task PeekAsync_AfterTheDeadlineHasPassed_RecordsNoPeek()
    {
        var vote = await _fx.AddVoteAsync(
            closesAt: _fx.Clock.GetCurrentInstant() + Duration.FromMinutes(30));
        var voter = Guid.NewGuid();
        _fx.StubActiveUsers(voter);
        var roster = await _fx.AddRosterRowAsync(vote.Id, voter, isOfficial: true);
        await _fx.AddBallotAsync(vote.Id, roster.Id, AssemblyBallotChoice.Yes);

        // Past the announced deadline the vote is closed for ballots and for the embargo, so
        // this is an ordinary results read. Recording it would accuse the Admin, on the
        // published peek list, of a look they did not take early.
        _fx.Clock.AdvanceHours(1);

        var (_, _, recorded) = await _fx.Service.PeekAsync(
            vote.Id, Guid.NewGuid(), TestContext.Current.CancellationToken);

        recorded.Should().BeFalse();
        var peeks = await _fx.Db.AssemblyVotePeeks.AsNoTracking()
            .Where(p => p.VoteId == vote.Id)
            .ToListAsync(TestContext.Current.CancellationToken);
        peeks.Should().BeEmpty();
    }

    [HumansFact]
    public async Task ExtendAsync_OnAVoteAlreadyRemindedOnce_ArmsTheReminderAgain()
    {
        var vote = await _fx.AddVoteAsync(
            closesAt: _fx.Clock.GetCurrentInstant() + Duration.FromHours(6));
        var roster = await _fx.AddRosterRowAsync(vote.Id, Guid.NewGuid(), isOfficial: true);
        await _fx.Repository.StampReminderSentAsync(
            [roster.Id], _fx.Clock.GetCurrentInstant(), vote.ClosesAt,
            TestContext.Current.CancellationToken);
        _fx.Db.ChangeTracker.Clear();

        (await _fx.Service.ExtendAsync(
                vote.Id, _fx.Clock.GetCurrentInstant() + Duration.FromDays(7), Guid.NewGuid(),
                TestContext.Current.CancellationToken))
            .Should().Be(AssemblyVoteActionResult.Ok);
        _fx.Db.ChangeTracker.Clear();

        var pending = await _fx.Repository.GetRosterNeedingReminderAsync(
            vote.Id, TestContext.Current.CancellationToken);

        pending.Select(r => r.Id).Should().Equal([roster.Id],
            "the stamp meant 'told about the old deadline', and the new one decides whether "
            + "their ballot counts");
    }

    [HumansFact]
    public async Task ClearReminderStampsAsync_LeavesAStampWrittenAfterTheExtension()
    {
        var vote = await _fx.AddVoteAsync(
            closesAt: _fx.Clock.GetCurrentInstant() + Duration.FromHours(6));
        var roster = await _fx.AddRosterRowAsync(vote.Id, Guid.NewGuid(), isOfficial: true);
        var extendedAt = _fx.Clock.GetCurrentInstant();

        // A sweep still running when the extension commits reads the new deadline per
        // recipient and announces that one. Re-arming its stamp would mail the same member
        // the same deadline twice.
        _fx.Clock.AdvanceMinutes(1);
        await _fx.Repository.StampReminderSentAsync(
            [roster.Id], _fx.Clock.GetCurrentInstant(), vote.ClosesAt,
            TestContext.Current.CancellationToken);
        _fx.Db.ChangeTracker.Clear();

        await _fx.Repository.ClearReminderStampsAsync(
            vote.Id, extendedAt, TestContext.Current.CancellationToken);
        _fx.Db.ChangeTracker.Clear();

        (await _fx.Repository.GetRosterNeedingReminderAsync(
                vote.Id, TestContext.Current.CancellationToken))
            .Should().BeEmpty();
    }

    [HumansFact]
    public async Task OpenAsync_WhenTheDeadlinePassesRightAfterTheAlert_ResolvesIt()
    {
        var vote = await _fx.AddVoteAsync(
            status: AssemblyVoteStatus.Draft,
            closesAt: _fx.Clock.GetCurrentInstant() + Duration.FromHours(2));
        var member = Guid.NewGuid();
        _fx.StubActiveUsers(member);
        _fx.Applications.GetActiveApprovedTierUserIdsAsync(
                MembershipTier.Asociado, Arg.Any<LocalDate>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Guid>>([member]));

        // Opening a vote that closes in two hours is allowed, and nothing settles a lapsed
        // vote until the hourly sweep runs — so the status alone still says Open.
        _fx.Notifications.When(n => n.SendAsync(
                Arg.Any<NotificationSourceDefinition>(), Arg.Any<NotificationClass>(),
                Arg.Any<NotificationPriority>(), Arg.Any<string>(),
                Arg.Any<IReadOnlyList<Guid>>(), Arg.Any<string?>(), Arg.Any<string?>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(),
                Arg.Any<CancellationToken>()))
            .Do(_ => _fx.Clock.AdvanceHours(3));

        (await _fx.Service.OpenAsync(
                vote.Id, Guid.NewGuid(), TestContext.Current.CancellationToken)).Result
            .Should().Be(AssemblyVoteActionResult.Ok);

        await _fx.NotificationResolve.Received().ResolveBySourceKeyAsync(
            GovernanceNotificationSources.AssemblyVoteOpened, vote.Id.ToString(), null,
            Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ExtendAsync_BuiltFromADeadlineSomebodyElseAlreadyExtended_IsRefused()
    {
        var vote = await _fx.AddVoteAsync(
            closesAt: _fx.Clock.GetCurrentInstant() + Duration.FromHours(6));
        var longer = _fx.Clock.GetCurrentInstant() + Duration.FromDays(7);
        var shorter = _fx.Clock.GetCurrentInstant() + Duration.FromDays(1);

        // Both admins read the vote at its original deadline; the longer extension commits.
        (await _fx.Service.ExtendAsync(
                vote.Id, longer, Guid.NewGuid(), TestContext.Current.CancellationToken))
            .Should().Be(AssemblyVoteActionResult.Ok);
        _fx.Db.ChangeTracker.Clear();

        var result = await _fx.Service.ExtendAsync(
            vote.Id, shorter, Guid.NewGuid(), TestContext.Current.CancellationToken);

        result.Should().Be(AssemblyVoteActionResult.Invalid,
            "the second admin's extension is shorter than the deadline now in force");

        var stored = await _fx.Db.AssemblyVotes.AsNoTracking()
            .SingleAsync(v => v.Id == vote.Id, TestContext.Current.CancellationToken);
        stored.ClosesAt.Should().Be(longer, "an extension never moves the deadline backwards");
    }

    [HumansFact]
    public async Task UpdateAsync_WithADeadlineEarlierThanThePersistedOne_WritesNothing()
    {
        var vote = await _fx.AddVoteAsync(
            closesAt: _fx.Clock.GetCurrentInstant() + Duration.FromHours(6));
        var stale = await _fx.Repository.GetByIdAsync(
            vote.Id, TestContext.Current.CancellationToken);
        _fx.Db.ChangeTracker.Clear();

        var longer = _fx.Clock.GetCurrentInstant() + Duration.FromDays(7);
        (await _fx.Service.ExtendAsync(
                vote.Id, longer, Guid.NewGuid(), TestContext.Current.CancellationToken))
            .Should().Be(AssemblyVoteActionResult.Ok);
        _fx.Db.ChangeTracker.Clear();

        // The second admin's write was built before that landed and is still longer than the
        // deadline it read, so the service validated it: only the persisted comparison under
        // the row lock stops it taking the deadline back.
        stale!.ClosesAt = _fx.Clock.GetCurrentInstant() + Duration.FromDays(3);
        var written = await _fx.Repository.UpdateAsync(
            stale,
            AssemblyVoteStatus.Open,
            ct: TestContext.Current.CancellationToken);

        written.Should().BeFalse();
        var stored = await _fx.Db.AssemblyVotes.AsNoTracking()
            .SingleAsync(v => v.Id == vote.Id, TestContext.Current.CancellationToken);
        stored.ClosesAt.Should().Be(longer);
    }



    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CastBallotAsync_WhenAMergedAwayRowAlreadyVoted_AmendsThatBallotRatherThanCastingASecond(bool oldCookie)
    {
        var vote = await _fx.AddVoteAsync();
        var mergedAway = Guid.NewGuid();
        var survivor = Guid.NewGuid();
        _fx.StubMergedInto(mergedAway, survivor);
        var votedRow = await _fx.AddRosterRowAsync(vote.Id, mergedAway, isOfficial: true);
        var blankRow = await _fx.AddRosterRowAsync(vote.Id, survivor, isOfficial: true);
        await _fx.AddBallotAsync(vote.Id, votedRow.Id, AssemblyBallotChoice.Yes);

        if (oldCookie)
        {
            var localizer = Substitute.For<IStringLocalizer<GovernanceResource>>().AddFormatting();
            localizer[Arg.Any<string>()].Returns(call => new LocalizedString(call.Arg<string>(), call.Arg<string>()));
            var http = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, mergedAway.ToString())], "test"))
            };
            var controller = new GovernanceVotesController(_fx.Users, _fx.Service, localizer,
                NullLogger<GovernanceVotesController>.Instance)
            {
                ControllerContext = new ControllerContext { HttpContext = http },
                TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>()),
                Url = Substitute.For<IUrlHelper>()
            };
            (await controller.Ballot(vote.Id, new AssemblyBallotFormViewModel
            { VoteId = vote.Id, Choice = AssemblyBallotChoice.No }, TestContext.Current.CancellationToken))
                .Should().BeOfType<RedirectToActionResult>();
        }
        else
        {
            (await _fx.Service.CastBallotAsync(vote.Id, survivor, AssemblyBallotChoice.No, null,
                TestContext.Current.CancellationToken)).Should().Be(BallotSubmissionOutcome.Recorded);
        }
        await _fx.Audit.Received(1).LogAsync(GovernanceAuditActions.AssemblyBallotChanged,
            Arg.Any<string>(), vote.Id, Arg.Any<string>(), survivor, Arg.Any<Guid?>(), Arg.Any<string?>());
        await _fx.NotificationResolve.Received(1).ResolveBySourceAsync(survivor,
            GovernanceNotificationSources.AssemblyVoteOpened, CancellationToken.None, vote.Id.ToString());

        // One human holding two rows on one vote is the merge's recorded defect. Resolving
        // them to the blank row would let this member cast a second ballot into a binding
        // tally; the row that already voted wins, so this is an amendment.
        var ballots = await _fx.Db.AssemblyBallots
            .Where(b => b.VoteId == vote.Id)
            .ToListAsync(TestContext.Current.CancellationToken);
        ballots.Should().HaveCount(1);
        ballots[0].RosterId.Should().Be(votedRow.Id);
        ballots[0].Choice.Should().Be(AssemblyBallotChoice.No);
        blankRow.Id.Should().NotBe(votedRow.Id);
    }

    [HumansFact]
    public async Task CastBallotAsync_OnTheMergedAwayAccountsRosterRow_IsAccepted()
    {
        var vote = await _fx.AddVoteAsync();
        var mergedAway = Guid.NewGuid();
        var survivor = Guid.NewGuid();
        _fx.StubMergedInto(mergedAway, survivor);
        var row = await _fx.AddRosterRowAsync(vote.Id, mergedAway, isOfficial: true);

        var outcome = await _fx.Service.CastBallotAsync(
            vote.Id, survivor, AssemblyBallotChoice.Yes, null,
            TestContext.Current.CancellationToken);

        // The merge leaves the roster row on the merged-away id, so the entitlement is only
        // reachable by walking the chain. Without that, the human who merged their accounts
        // is silently off the electorate of a vote they were enrolled in.
        outcome.Should().Be(BallotSubmissionOutcome.Recorded);
        var ballots = await _fx.Db.AssemblyBallots.AsNoTracking()
            .Where(b => b.VoteId == vote.Id)
            .ToListAsync(TestContext.Current.CancellationToken);
        ballots.Should().ContainSingle().Which.RosterId.Should().Be(row.Id);
    }

    [HumansFact]
    public async Task GetVoteForMemberAsync_ForTheSurvivorOfAMerge_ShowsThemOnTheRoster()
    {
        var vote = await _fx.AddVoteAsync();
        var mergedAway = Guid.NewGuid();
        var survivor = Guid.NewGuid();
        _fx.StubMergedInto(mergedAway, survivor);
        await _fx.AddRosterRowAsync(vote.Id, mergedAway, isOfficial: true);

        var detail = await _fx.Service.GetVoteForMemberAsync(
            vote.Id, survivor, TestContext.Current.CancellationToken);

        detail!.IsOnRoster.Should().BeTrue(
            "off-roster would hide the ballot form from a member the frozen roster entitled");
        detail.IsOfficial.Should().BeTrue();
    }

    [HumansFact]
    public async Task ContributeForUserAsync_IncludesTheMergedAwayAccountsBallot()
    {
        var vote = await _fx.AddVoteAsync();
        var mergedAway = Guid.NewGuid();
        var survivor = Guid.NewGuid();
        _fx.StubMergedInto(mergedAway, survivor);
        var row = await _fx.AddRosterRowAsync(vote.Id, mergedAway, isOfficial: true);
        await _fx.AddBallotAsync(vote.Id, row.Id, AssemblyBallotChoice.No);

        var slices = await _fx.Service.ContributeForUserAsync(
            survivor, TestContext.Current.CancellationToken);

        // Erasure already follows the merge chain, so an export that does not is the same
        // data reachable for deletion but invisible to the subject who asked for it.
        var json = System.Text.Json.JsonSerializer.Serialize(
            slices.Single(x => string.Equals(
                x.SectionName, AssemblyVoteService.AssemblyVotes, StringComparison.Ordinal)).Data);
        json.Should().Contain("\"Choice\":");
    }

    [HumansFact]
    public async Task ContributeForUserAsync_AskedWithAMergedAwayId_StillReturnsTheVotesTheyRan()
    {
        var mergedAway = Guid.NewGuid();
        var survivor = Guid.NewGuid();
        _fx.StubMergedInto(mergedAway, survivor);
        var vote = await _fx.AddVoteAsync(status: AssemblyVoteStatus.Closed);

        var tracked = await _fx.Db.AssemblyVotes.SingleAsync(
            v => v.Id == vote.Id, TestContext.Current.CancellationToken);
        tracked.OpenedByUserId = survivor;
        tracked.ClosedByUserId = survivor;
        await _fx.Db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var slices = await _fx.Service.ContributeForUserAsync(
            mergedAway, TestContext.Current.CancellationToken);

        // The mirror image of the ballot slice: ReassignAsync moves the actor columns onto the
        // survivor, so the archived id owns none and the raw id returns an empty slice. The
        // roster read walks the chain, this one resolves forward — asking with either id has
        // to reach the same officer's record.
        var json = System.Text.Json.JsonSerializer.Serialize(
            slices.Single(x => string.Equals(
                x.SectionName, AssemblyVoteService.AssemblyVoteActions, StringComparison.Ordinal)).Data);
        json.Should().Contain("Opened").And.Contain("Closed");
    }

    [HumansTheory]
    [InlineData("opened", "es", "es")]
    [InlineData("opened", "", "en")]
    [InlineData("opened", " ", "en")]
    [InlineData("opened", "not a culture!", "en")]
    [InlineData("opened", "fr-FR", "en")]
    [InlineData("reminder", "es", "es")]
    [InlineData("reminder", "fr-FR", "en")]
    [InlineData("cancelled", "es", "es")]
    [InlineData("cancelled", "fr-FR", "en")]
    public async Task AssemblyEmails_UseSupportedRecipientLanguage(
        string phase, string language, string expectedCulture)
    {
        using var actorCulture = new CultureScope("fr");
        var ct = TestContext.Current.CancellationToken;
        var member = Guid.NewGuid();
        _fx.StubActiveUsers(member);
        var info = (await _fx.Users.GetUserInfosAsync([member], ct))[member]
            with
        { PreferredLanguage = language };
        _fx.Users.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IReadOnlyDictionary<Guid, UserInfo>>(
                new Dictionary<Guid, UserInfo> { [member] = info }));
        var reminder = string.Equals(phase, "reminder", StringComparison.Ordinal);
        var cancelled = string.Equals(phase, "cancelled", StringComparison.Ordinal);
        var vote = await _fx.AddVoteAsync(
            closesAt: _fx.Clock.GetCurrentInstant() + Duration.FromHours(reminder ? 12 : 120));
        var row = await _fx.AddRosterRowAsync(vote.Id, member, isOfficial: true,
            notified: !string.Equals(phase, "opened", StringComparison.Ordinal));

        if (cancelled)
            (await _fx.Service.CancelAsync(vote.Id, "Cancelled by admin", Guid.NewGuid(), ct))
                .Should().Be(AssemblyVoteActionResult.Ok);
        else
            await _fx.Service.RunSweepAsync(ct);

        await _fx.Email.Received(1).SendAsync(
            Arg.Is<EmailMessage>(m => m.TemplateName == "assembly_vote_" + phase
                && m.RecipientEmail == member + "@example.org"
                && m.Subject.EndsWith($"#{expectedCulture}", StringComparison.Ordinal)),
            Arg.Any<CancellationToken>());
        var stored = await _fx.Db.AssemblyVoteRosterEntries.AsNoTracking()
            .SingleAsync(r => r.Id == row.Id, ct);
        if (reminder) stored.ReminderSentAt.Should().NotBeNull();
        else if (!cancelled) stored.NotifiedAt.Should().NotBeNull();
    }

    [HumansTheory]
    [InlineData(AssemblyEmailPhase.Opened)]
    [InlineData(AssemblyEmailPhase.Reminder)]
    [InlineData(AssemblyEmailPhase.Cancelled)]
    public async Task AssemblyEmails_TombstoneRecipient_SkipsDelivery(AssemblyEmailPhase phase)
    {
        var ct = TestContext.Current.CancellationToken;
        var member = Guid.NewGuid();
        _fx.StubActiveUsers(member);
        var info = (await _fx.Users.GetUserInfosAsync([member], ct))[member] with { State = UserState.Deleted };
        var vote = await _fx.AddVoteAsync(closesAt: _fx.Clock.GetCurrentInstant()
            + Duration.FromHours(phase == AssemblyEmailPhase.Reminder ? 12 : 120));
        var row = await _fx.AddRosterRowAsync(vote.Id, member, isOfficial: true,
            notified: phase != AssemblyEmailPhase.Opened);
        _fx.Users.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, UserInfo> { [member] = info });

        if (phase == AssemblyEmailPhase.Cancelled)
            (await _fx.Service.CancelAsync(vote.Id, "Cancelled by admin", Guid.NewGuid(), ct))
                .Should().Be(AssemblyVoteActionResult.Ok);
        else
            await _fx.Service.RunSweepAsync(ct);

        _fx.Email.ReceivedCalls().Should().BeEmpty();
        var stored = await _fx.Db.AssemblyVoteRosterEntries.AsNoTracking().SingleAsync(r => r.Id == row.Id, ct);
        stored.UserId.Should().Be(member);
        stored.NotifiedAt.Should().Be(row.NotifiedAt);
        stored.ReminderSentAt.Should().BeNull();
    }

    [HumansFact]
    public async Task RunLapseAndReminderSweepAsync_RemindsTheSurvivorOfARosterRowLeftOnATombstone()
    {
        var vote = await _fx.AddVoteAsync(
            closesAt: _fx.Clock.GetCurrentInstant() + Duration.FromHours(12));
        var mergedAway = Guid.NewGuid();
        var survivor = Guid.NewGuid();
        _fx.StubMergedInto(mergedAway, survivor);
        var row = await _fx.AddRosterRowAsync(vote.Id, mergedAway, isOfficial: true, notified: false);

        await _fx.Service.RunSweepAsync(
            TestContext.Current.CancellationToken);

        // The merge leaves the roster row on the archived id deliberately — it records who
        // was entitled when the vote opened. Users resolves that id forward, so the member is
        // reminded at the address they read, not at the `@merged.local` sentinel.
        await _fx.Email.Received(1).SendAsync(
            Arg.Is<EmailMessage>(m => m.TemplateName == "assembly_vote_reminder"
                && m.RecipientEmail == survivor + "@example.org"),
            Arg.Any<CancellationToken>());

        var stamped = await _fx.Db.AssemblyVoteRosterEntries.AsNoTracking()
            .SingleAsync(r => r.Id == row.Id, TestContext.Current.CancellationToken);
        stamped.ReminderSentAt.Should().NotBeNull();
    }

    [HumansFact]
    public async Task RunLapseAndReminderSweepAsync_WhenTheSurvivorVotedOnTheirOwnRow_DoesNotRemindThroughTheArchivedRow()
    {
        // The pending read returns only the blank archived row; deciding on it alone would tell
        // a member who has voted that they have not. Grouped over the whole roster, the human
        // holds a voted row, so no reminder goes out and the blank row stays unstamped.
        var vote = await _fx.AddVoteAsync(
            closesAt: _fx.Clock.GetCurrentInstant() + Duration.FromHours(12));
        var mergedAway = Guid.NewGuid();
        var survivor = Guid.NewGuid();
        _fx.StubMergedInto(mergedAway, survivor);
        var archivedRow = await _fx.AddRosterRowAsync(vote.Id, mergedAway, isOfficial: false);
        var survivorRow = await _fx.AddRosterRowAsync(vote.Id, survivor, isOfficial: true);
        await _fx.AddBallotAsync(vote.Id, survivorRow.Id, AssemblyBallotChoice.Yes);

        await _fx.Service.RunSweepAsync(TestContext.Current.CancellationToken);

        await _fx.Email.DidNotReceive().SendAsync(
            Arg.Is<EmailMessage>(m => m.TemplateName == "assembly_vote_reminder"),
            Arg.Any<CancellationToken>());
        var stored = await _fx.Db.AssemblyVoteRosterEntries.AsNoTracking()
            .SingleAsync(r => r.Id == archivedRow.Id, TestContext.Current.CancellationToken);
        stored.ReminderSentAt.Should().BeNull();
    }

    [HumansFact]
    public async Task SendOpenedEmails_MailsTheSurvivorOfARosterRowLeftOnATombstone()
    {
        var vote = await _fx.AddVoteAsync(
            closesAt: _fx.Clock.GetCurrentInstant() + Duration.FromDays(5));
        var mergedAway = Guid.NewGuid();
        var survivor = Guid.NewGuid();
        _fx.StubMergedInto(mergedAway, survivor);
        var row = await _fx.AddRosterRowAsync(vote.Id, mergedAway, isOfficial: true, notified: false);

        await _fx.Service.RunSweepAsync(
            TestContext.Current.CancellationToken);

        await _fx.Email.Received(1).SendAsync(
            Arg.Is<EmailMessage>(m => m.TemplateName == "assembly_vote_opened"
                && m.RecipientEmail == survivor + "@example.org"),
            Arg.Any<CancellationToken>());

        var stamped = await _fx.Db.AssemblyVoteRosterEntries.AsNoTracking()
            .SingleAsync(r => r.Id == row.Id, TestContext.Current.CancellationToken);
        stamped.NotifiedAt.Should().NotBeNull();
    }

    [HumansFact]
    public async Task SendOpenedEmails_TwoRosterRowsForOneHuman_MailOnceAndStampBoth()
    {
        // Enrolled twice, then merged: both rows resolve to the same person. Mailing per row
        // would send the same notice twice, and stamping only one would send it again on the
        // next sweep.
        var vote = await _fx.AddVoteAsync(
            closesAt: _fx.Clock.GetCurrentInstant() + Duration.FromDays(5));
        var mergedAway = Guid.NewGuid();
        var survivor = Guid.NewGuid();
        _fx.StubMergedInto(mergedAway, survivor);
        var archivedRow = await _fx.AddRosterRowAsync(vote.Id, mergedAway, isOfficial: true, notified: false);
        var survivorRow = await _fx.AddRosterRowAsync(vote.Id, survivor, isOfficial: true, notified: false);

        await _fx.Service.RunSweepAsync(
            TestContext.Current.CancellationToken);

        await _fx.Email.Received(1).SendAsync(
            Arg.Is<EmailMessage>(m => m.TemplateName == "assembly_vote_opened"
                && m.RecipientEmail == survivor + "@example.org"),
            Arg.Any<CancellationToken>());

        var rows = await _fx.Db.AssemblyVoteRosterEntries.AsNoTracking()
            .Where(r => r.VoteId == vote.Id)
            .ToListAsync(TestContext.Current.CancellationToken);
        rows.Should().HaveCount(2).And.OnlyContain(r => r.NotifiedAt != null);
        rows.Select(r => r.Id).Should().BeEquivalentTo([archivedRow.Id, survivorRow.Id]);
    }

    [HumansFact]
    public async Task ReassignAsync_WhenBothAccountsVoted_LeavesBothRowsAndBothBallotsAsCast()
    {
        var vote = await _fx.AddVoteAsync(status: AssemblyVoteStatus.Closed);
        var source = Guid.NewGuid();
        var target = Guid.NewGuid();
        _fx.StubActiveUsers(source, target);
        var sourceRow = await _fx.AddRosterRowAsync(vote.Id, source, isOfficial: true);
        var targetRow = await _fx.AddRosterRowAsync(vote.Id, target, isOfficial: true);
        await _fx.AddBallotAsync(vote.Id, sourceRow.Id, AssemblyBallotChoice.Yes);
        await _fx.AddBallotAsync(vote.Id, targetRow.Id, AssemblyBallotChoice.No);

        await _fx.Service.ReassignAsync(
            source, target, Guid.NewGuid(), _fx.Clock.GetCurrentInstant(),
            TestContext.Current.CancellationToken);

        // One human enrolled twice and voting twice is a defect in the vote itself. The
        // merge must not re-point or collapse either row: doing so destroys the only record
        // that the double vote happened. The merge chain resolves the survivor to the
        // merged-away id, so nothing becomes unreachable.
        var rows = await _fx.Db.AssemblyVoteRosterEntries.AsNoTracking()
            .Where(r => r.VoteId == vote.Id)
            .ToListAsync(TestContext.Current.CancellationToken);
        rows.Select(r => r.UserId).Should().BeEquivalentTo([source, target],
            "the roster records who was entitled when the vote opened, not who holds the "
            + "account today");

        var ballots = await _fx.Db.AssemblyBallots.AsNoTracking()
            .Where(b => b.VoteId == vote.Id)
            .ToListAsync(TestContext.Current.CancellationToken);
        ballots.Select(b => b.RosterId).Should().BeEquivalentTo([sourceRow.Id, targetRow.Id],
            "both ballots stay where they were cast");
    }

    [HumansFact]
    public async Task StampNotifiedAsync_ForADeadlineTheVoteNoLongerHas_WritesNothing()
    {
        var vote = await _fx.AddVoteAsync(
            status: AssemblyVoteStatus.Open,
            closesAt: _fx.Clock.GetCurrentInstant() + Duration.FromHours(30));
        var row = await _fx.AddRosterRowAsync(
            vote.Id, Guid.NewGuid(), isOfficial: true, notified: false);
        var announced = vote.ClosesAt;

        // The extension commits between the opening email going out and its stamp landing.
        (await _fx.Service.ExtendAsync(
                vote.Id, announced + Duration.FromDays(3), Guid.NewGuid(),
                TestContext.Current.CancellationToken))
            .Should().Be(AssemblyVoteActionResult.Ok);
        _fx.Db.ChangeTracker.Clear();

        await _fx.Repository.StampNotifiedAsync(
            [row.Id], _fx.Clock.GetCurrentInstant(), announced,
            TestContext.Current.CancellationToken);
        _fx.Db.ChangeTracker.Clear();

        var stored = await _fx.Db.AssemblyVoteRosterEntries.AsNoTracking()
            .FirstAsync(r => r.Id == row.Id, TestContext.Current.CancellationToken);
        stored.NotifiedAt.Should().BeNull(
            "the stamp excludes the row from the retry sweep, so it must never stand for a "
            + "deadline this member was not told");
    }

    [HumansFact]
    public async Task StampReminderSentAsync_ForADeadlineTheVoteNoLongerHas_WritesNothing()
    {
        var vote = await _fx.AddVoteAsync(
            closesAt: _fx.Clock.GetCurrentInstant() + Duration.FromHours(6));
        var roster = await _fx.AddRosterRowAsync(vote.Id, Guid.NewGuid(), isOfficial: true);
        var announced = vote.ClosesAt;

        (await _fx.Service.ExtendAsync(
                vote.Id, announced + Duration.FromDays(2), Guid.NewGuid(),
                TestContext.Current.CancellationToken))
            .Should().Be(AssemblyVoteActionResult.Ok);
        _fx.Db.ChangeTracker.Clear();

        // The send was already in flight and announced the deadline it read. Stamping it now
        // would leave the row standing for a deadline this member was never told, and the
        // extension's own stamp-clearing has already run.
        await _fx.Repository.StampReminderSentAsync(
            [roster.Id], _fx.Clock.GetCurrentInstant(), announced,
            TestContext.Current.CancellationToken);
        _fx.Db.ChangeTracker.Clear();

        (await _fx.Repository.GetRosterNeedingReminderAsync(
                vote.Id, TestContext.Current.CancellationToken))
            .Select(r => r.Id)
            .Should().Equal([roster.Id],
                "the next sweep tells them the deadline now in force");
    }


    [HumansFact]
    public async Task StopAsync_BuiltBeforeAnExtensionCommitted_KeepsTheExtendedDeadline()
    {
        var vote = await _fx.AddVoteAsync(
            status: AssemblyVoteStatus.Open,
            closesAt: _fx.Clock.GetCurrentInstant() + Duration.FromHours(2));
        var extended = _fx.Clock.GetCurrentInstant() + Duration.FromDays(7);

        // The Stop snapshot was read at the old deadline; the extension commits before the
        // write takes the row's lock. The announced deadline is part of the legal record, so
        // the newer fact wins and the terminal write still goes through.
        var stale = await _fx.Db.AssemblyVotes.AsNoTracking()
            .FirstAsync(v => v.Id == vote.Id, TestContext.Current.CancellationToken);
        var live = await _fx.Db.AssemblyVotes.FirstAsync(
            v => v.Id == vote.Id, TestContext.Current.CancellationToken);
        live.ClosesAt = extended;
        await _fx.Db.SaveChangesAsync(TestContext.Current.CancellationToken);
        _fx.Db.ChangeTracker.Clear();

        stale.Status = AssemblyVoteStatus.Closed;
        stale.ClosedAt = _fx.Clock.GetCurrentInstant();
        stale.ClosedByUserId = Guid.NewGuid();

        var written = await _fx.Repository.UpdateAsync(
            stale, AssemblyVoteStatus.Open, ct: TestContext.Current.CancellationToken);

        written.Should().BeTrue("a Stop is legitimate whatever the deadline did");
        var persisted = await _fx.Db.AssemblyVotes.AsNoTracking()
            .FirstAsync(v => v.Id == vote.Id, TestContext.Current.CancellationToken);
        persisted.Status.Should().Be(AssemblyVoteStatus.Closed);
        persisted.ClosesAt.Should().Be(extended, "the extension is the newer fact");
    }

    [HumansTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AssemblySweep_RecipientDiscoveryFailureStillClosesVotesAndDeliversOtherVotes(bool reminder)
    {
        var ct = TestContext.Current.CancellationToken;
        var now = _fx.Clock.GetCurrentInstant();
        var closesAt = now + (reminder ? Duration.FromHours(12) : Duration.FromDays(5));
        var failedVote = await _fx.AddVoteAsync(closesAt: closesAt);
        var reachedVote = await _fx.AddVoteAsync(closesAt: closesAt);
        var lapsed = await _fx.AddVoteAsync(closesAt: now - Duration.FromMinutes(1));
        var failed = Guid.NewGuid();
        var reached = Guid.NewGuid();
        _fx.StubActiveUsers(failed, reached);
        var people = await _fx.Users.GetUserInfosAsync(new[] { failed, reached }, ct);
        var failedRow = await _fx.AddRosterRowAsync(failedVote.Id, failed, isOfficial: true, notified: reminder);
        var reachedRow = await _fx.AddRosterRowAsync(reachedVote.Id, reached, isOfficial: true, notified: reminder);
        var failure = new IOException("Vote recipient discovery failed");
        var recovered = false;
        _fx.Users.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), ct)
            .Returns(call => !recovered && call.Arg<IEnumerable<Guid>>().Contains(failed)
                ? ValueTask.FromException<IReadOnlyDictionary<Guid, UserInfo>>(failure)
                : ValueTask.FromResult(people));
        var run = () => _fx.Service.RunSweepAsync(ct);

        var error = await run.Should().ThrowAsync<AggregateException>();

        error.Which.InnerExceptions.Should().ContainSingle().Which.Should().BeSameAs(failure);
        var closed = await _fx.Db.AssemblyVotes.AsNoTracking().SingleAsync(v => v.Id == lapsed.Id, ct);
        closed.Status.Should().Be(AssemblyVoteStatus.Closed);
        closed.ResultJson.Should().NotBeNull();
        var rows = await _fx.Db.AssemblyVoteRosterEntries.AsNoTracking().ToDictionaryAsync(r => r.Id, ct);
        (reminder ? rows[failedRow.Id].ReminderSentAt : rows[failedRow.Id].NotifiedAt).Should().BeNull();
        (reminder ? rows[reachedRow.Id].ReminderSentAt : rows[reachedRow.Id].NotifiedAt).Should().NotBeNull();
        var delivered = _fx.Email.ReceivedCalls().Should().ContainSingle().Subject
            .GetArguments()[0].Should().BeOfType<EmailMessage>().Subject;
        delivered.UserId.Should().Be(reached);

        recovered = true;
        _fx.Email.ClearReceivedCalls();
        (await run()).Should().Be(0);
        var retried = _fx.Email.ReceivedCalls().Should().ContainSingle().Subject
            .GetArguments()[0].Should().BeOfType<EmailMessage>().Subject;
        retried.UserId.Should().Be(failed);
    }

    public enum AssemblyDeliveryRead { OpeningEligibility, ReminderEligibility, ReminderBallot }

    [HumansTheory]
    [InlineData(AssemblyDeliveryRead.OpeningEligibility)]
    [InlineData(AssemblyDeliveryRead.ReminderEligibility)]
    [InlineData(AssemblyDeliveryRead.ReminderBallot)]
    public async Task AssemblyDelivery_ReadFailureLeavesRecipientDueAndContinues(AssemblyDeliveryRead read)
    {
        var ct = TestContext.Current.CancellationToken;
        var now = _fx.Clock.GetCurrentInstant();
        var vote = await _fx.AddVoteAsync(closesAt: now + Duration.FromHours(12));
        var failed = Guid.NewGuid();
        var reached = Guid.NewGuid();
        _fx.StubActiveUsers(failed, reached);
        var opening = read == AssemblyDeliveryRead.OpeningEligibility;
        var failedRow = await _fx.AddRosterRowAsync(vote.Id, failed, isOfficial: true, notified: !opening);
        var reachedRow = await _fx.AddRosterRowAsync(vote.Id, reached, isOfficial: true, notified: !opening);
        IReadOnlyList<AssemblyVoteRoster> roster = [failedRow, reachedRow];
        var repo = Substitute.For<IAssemblyVoteRepository>();
        repo.GetRosterAsync(vote.Id, ct).Returns(roster);
        repo.GetRosterNeedingReminderAsync(vote.Id, ct).Returns(roster);
        repo.GetOpenVotesClosingBetweenAsync(now, now + Duration.FromHours(24), ct)
            .Returns(new[] { vote });
        repo.GetByIdAsync(vote.Id, ct).Returns(vote);
        var failure = new IOException("Recipient eligibility read failed");
        if (read == AssemblyDeliveryRead.ReminderBallot)
            repo.GetBallotForRosterAsync(vote.Id, failedRow.Id, ct)
                .Returns(Task.FromException<AssemblyBallot?>(failure));
        else
            repo.GetByIdAsync(vote.Id, ct)
                .Returns(_ => Task.FromException<AssemblyVote?>(failure), _ => Task.FromResult<AssemblyVote?>(vote));
        var effects = new AssemblyVoteService(repo, _fx.Applications, _fx.SystemRoles, _fx.Teams, _fx.Users,
            _fx.Email, _fx.Messages, _fx.Notifications, _fx.NotificationResolve, _fx.Audit, _fx.Translation, _fx.Clock, FixedOrgTimeZone.Madrid,
            NullLogger<AssemblyVoteService>.Instance);
        var failures = new List<Exception>();

        if (opening) await effects.RetryOpenedEmailsAsync(vote, failures, ct);
        else await effects.SendRemindersAsync(now, failures, ct);

        failures.Should().ContainSingle().Which.Should().BeSameAs(failure);
        var delivered = _fx.Email.ReceivedCalls().Should().ContainSingle().Subject
            .GetArguments()[0].Should().BeOfType<EmailMessage>().Subject;
        delivered.UserId.Should().Be(reached);
        if (opening)
        {
            await repo.Received(1).StampNotifiedAsync(
                Arg.Is<IReadOnlyCollection<Guid>>(ids => ids.Count == 1 && ids.Contains(reachedRow.Id)), now, vote.ClosesAt, CancellationToken.None);
            await repo.DidNotReceive().StampNotifiedAsync(
                Arg.Is<IReadOnlyCollection<Guid>>(ids => ids.Contains(failedRow.Id)), Arg.Any<Instant>(), Arg.Any<Instant>(), CancellationToken.None);
        }
        else
        {
            await repo.Received(1).StampReminderSentAsync(
                Arg.Is<IReadOnlyCollection<Guid>>(ids => ids.Count == 1 && ids.Contains(reachedRow.Id)), now, vote.ClosesAt, CancellationToken.None);
            await repo.DidNotReceive().StampReminderSentAsync(
                Arg.Is<IReadOnlyCollection<Guid>>(ids => ids.Contains(failedRow.Id)), Arg.Any<Instant>(), Arg.Any<Instant>(), CancellationToken.None);
        }
    }

    [HumansTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RunLapseAndReminderSweepAsync_DeliveryFailureFinishesSweepThenFailsForRetry(bool reminder)
    {
        var ct = TestContext.Current.CancellationToken;
        var now = _fx.Clock.GetCurrentInstant();
        var vote = await _fx.AddVoteAsync(closesAt: now + (reminder ? Duration.FromHours(12) : Duration.FromDays(5)));
        var lapsed = await _fx.AddVoteAsync(closesAt: now - Duration.FromMinutes(1));
        var failed = Guid.NewGuid();
        var reached = Guid.NewGuid();
        _fx.StubActiveUsers(failed, reached);
        var failedRow = await _fx.AddRosterRowAsync(vote.Id, failed, isOfficial: true, notified: reminder);
        var reachedRow = await _fx.AddRosterRowAsync(vote.Id, reached, isOfficial: true, notified: reminder);
        var failure = new IOException("Recipient delivery failed");
        var recovered = false;
        _fx.Email.SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>())
            .Returns(call => !recovered && call.Arg<EmailMessage>().UserId == failed
                ? Task.FromException(failure) : Task.CompletedTask);

        var run = () => _fx.Service.RunSweepAsync(ct);
        var error = await run.Should().ThrowAsync<AggregateException>();

        error.Which.InnerExceptions.Should().ContainSingle().Which.Should().BeSameAs(failure);
        var rows = await _fx.Db.AssemblyVoteRosterEntries.AsNoTracking().Where(row => row.VoteId == vote.Id).ToListAsync(ct);
        var stamps = rows.ToDictionary(row => row.Id, row => reminder ? row.ReminderSentAt : row.NotifiedAt);
        stamps[failedRow.Id].Should().BeNull();
        stamps[reachedRow.Id].Should().NotBeNull();
        var closed = await _fx.Db.AssemblyVotes.AsNoTracking().SingleAsync(row => row.Id == lapsed.Id, ct);
        closed.Status.Should().Be(AssemblyVoteStatus.Closed);
        closed.ResultJson.Should().NotBeNull();
        var firstAttempts = _fx.Email.ReceivedCalls().Select(call => (EmailMessage)call.GetArguments()[0]!).ToList();
        firstAttempts.Select(message => message.UserId).Should().BeEquivalentTo(new Guid?[] { failed, reached });

        recovered = true;
        _fx.Email.ClearReceivedCalls();
        (await _fx.Service.RunSweepAsync(ct)).Should().Be(0);

        var retry = _fx.Email.ReceivedCalls().Should().ContainSingle().Subject.GetArguments()[0].Should().BeOfType<EmailMessage>().Subject;
        retry.UserId.Should().Be(failed);
        retry.DeliveryId.Should().Be(firstAttempts.Single(message => message.UserId == failed).DeliveryId);
    }

    [HumansFact]
    public async Task RunLapseAndReminderSweepAsync_StopsRemindingOnceTheDeadlineMoves()
    {
        var vote = await _fx.AddVoteAsync(
            closesAt: _fx.Clock.GetCurrentInstant() + Duration.FromHours(12));
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        _fx.StubActiveUsers(first, second);
        await _fx.AddRosterRowAsync(vote.Id, first, isOfficial: true);
        await _fx.AddRosterRowAsync(vote.Id, second, isOfficial: true);

        // An Admin extends the vote by a week while the first reminder is going out. Nobody
        // after that may be handed a deadline the vote no longer has.
        var sent = 0;
        _fx.Email.When(e => e.SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>()))
            .Do(_ =>
            {
                if (++sent != 1) return;

                var open = _fx.Db.AssemblyVotes.Single(v => v.Id == vote.Id);
                open.ClosesAt = _fx.Clock.GetCurrentInstant() + Duration.FromDays(7);
                _fx.Db.SaveChanges();
                _fx.Db.ChangeTracker.Clear();
            });

        await _fx.Service.RunSweepAsync(TestContext.Current.CancellationToken);

        sent.Should().Be(1,
            "the deadline is re-read per recipient — an extended vote is out of reminder range");
    }

    [HumansFact]
    public async Task RunLapseAndReminderSweepAsync_ResendsTheOpenedEmailToARowItNeverReached()
    {
        var vote = await _fx.AddVoteAsync(
            closesAt: _fx.Clock.GetCurrentInstant() + Duration.FromDays(5));
        var reached = Guid.NewGuid();
        var missed = Guid.NewGuid();
        _fx.StubActiveUsers(reached, missed);
        await _fx.AddRosterRowAsync(vote.Id, reached, isOfficial: true);
        var missedRow = await _fx.AddRosterRowAsync(
            vote.Id, missed, isOfficial: true, notified: false);

        await _fx.Service.RunSweepAsync(TestContext.Current.CancellationToken);

        // Closing is five days out, so no reminder is due: every send here is the retry.
        await _fx.Email.Received(1)
            .SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>());
        var stored = await _fx.Db.AssemblyVoteRosterEntries.AsNoTracking()
            .SingleAsync(r => r.Id == missedRow.Id, TestContext.Current.CancellationToken);
        stored.NotifiedAt.Should().NotBeNull(
            "the stamp is what stops the next sweep sending it again");

        // Automation that emails the electorate says so under the job actor: the Admin's own
        // open entry is about their transition and cannot show this.
        await _fx.Audit.Received(1).LogAsync(
            GovernanceAuditActions.AssemblyVoteOpened,
            GovernanceAuditSubjectTypes.AssemblyVote,
            vote.Id,
            Arg.Any<string>(),
            AssemblyVoteService.LapseJobName);
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AssemblyEmailRetries_ReuseDeliveryIdentity_AndExtensionRearmsReminders(bool reminder)
    {
        var ct = TestContext.Current.CancellationToken;
        var vote = await _fx.AddVoteAsync(
            closesAt: _fx.Clock.GetCurrentInstant() + Duration.FromHours(reminder ? 12 : 120));
        var member = Guid.NewGuid();
        _fx.StubActiveUsers(member);
        await _fx.AddRosterRowAsync(vote.Id, member, isOfficial: true, notified: reminder);
        var deliveries = new List<EmailMessage>();
        _fx.Email.SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                deliveries.Add(call.Arg<EmailMessage>());
                return deliveries.Count == 1
                    ? Task.FromException(new IOException("Enqueue acknowledgement lost"))
                    : Task.CompletedTask;
            });

        var failedSweep = () => _fx.Service.RunSweepAsync(ct);
        var error = await failedSweep.Should().ThrowAsync<AggregateException>();
        error.Which.InnerExceptions.Should().ContainSingle().Which.Should().BeOfType<IOException>();
        await _fx.Service.RunSweepAsync(ct);

        deliveries.Should().HaveCount(2);
        deliveries[0].TemplateName.Should().Be(reminder ? "assembly_vote_reminder" : "assembly_vote_opened");
        deliveries[0].DeliveryId.Should().NotBeNull();
        deliveries[1].DeliveryId.Should().Be(deliveries[0].DeliveryId);

        if (reminder)
        {
            _fx.Clock.Advance(Duration.FromMinutes(1));
            (await _fx.Service.ExtendAsync(vote.Id, vote.ClosesAt + Duration.FromHours(6), Guid.NewGuid(), ct))
                .Should().Be(AssemblyVoteActionResult.Ok);

            await _fx.Service.RunSweepAsync(ct);

            deliveries.Should().HaveCount(3);
            deliveries[2].DeliveryId.Should().NotBeNull().And.NotBe(deliveries[0].DeliveryId!.Value);
        }
    }

    [HumansFact]
    public async Task RunLapseAndReminderSweepAsync_StopsRemindingOnceTheVoteIsNoLongerOpen()
    {
        var vote = await _fx.AddVoteAsync(
            closesAt: _fx.Clock.GetCurrentInstant() + Duration.FromHours(12));
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        _fx.StubActiveUsers(first, second);
        await _fx.AddRosterRowAsync(vote.Id, first, isOfficial: true);
        await _fx.AddRosterRowAsync(vote.Id, second, isOfficial: true);

        // An Admin cancels the vote while the first reminder is going out. Nobody after that
        // may be told it closes soon.
        var sent = 0;
        _fx.Email.When(e => e.SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>()))
            .Do(_ =>
            {
                if (++sent != 1) return;

                var open = _fx.Db.AssemblyVotes.Single(v => v.Id == vote.Id);
                open.Status = AssemblyVoteStatus.Cancelled;
                _fx.Db.SaveChanges();
                _fx.Db.ChangeTracker.Clear();
            });

        await _fx.Service.RunSweepAsync(TestContext.Current.CancellationToken);

        sent.Should().Be(1, "eligibility is re-read per recipient, not trusted from the list");
    }

    [HumansFact]
    public async Task StopAsync_OnAVoteAnotherAdminAlreadyStopped_ChangesNothingAndAuditsOnce()
    {
        var vote = await _fx.AddVoteAsync(
            closesAt: _fx.Clock.GetCurrentInstant() + Duration.FromHours(6));
        var first = Guid.NewGuid();

        // Both admins read the vote as Open; the first one's stop commits.
        var second = await _fx.Repository.GetByIdAsync(
            vote.Id, TestContext.Current.CancellationToken);
        _fx.Db.ChangeTracker.Clear();

        (await _fx.Service.StopAsync(vote.Id, first, TestContext.Current.CancellationToken))
            .Should().Be(AssemblyVoteActionResult.Ok);
        _fx.Db.ChangeTracker.Clear();

        // The second request's write, built from that same Open read.
        second!.Status = AssemblyVoteStatus.Closed;
        second.ClosedAt = _fx.Clock.GetCurrentInstant() + Duration.FromMinutes(1);
        second.ClosedByUserId = Guid.NewGuid();

        var written = await _fx.Repository.UpdateAsync(
            second, AssemblyVoteStatus.Open, ct: TestContext.Current.CancellationToken);

        written.Should().BeFalse("the row is Closed, not the Open this write read");
        var stored = await _fx.Db.AssemblyVotes.AsNoTracking()
            .SingleAsync(v => v.Id == vote.Id, TestContext.Current.CancellationToken);
        stored.ClosedByUserId.Should().Be(first, "the acta names whoever's close actually landed");
        stored.ResultJson.Should().NotBeNull();
    }

    [HumansFact]
    public async Task OpenWithRosterAsync_WithARosterBuiltBeforeADraftEdit_WritesNothing()
    {
        var vote = await _fx.AddVoteAsync(
            status: AssemblyVoteStatus.Draft, kind: AssemblyVoteKind.YesNo);

        var stale = await _fx.Repository.GetByIdAsync(
            vote.Id, TestContext.Current.CancellationToken);
        _fx.Db.ChangeTracker.Clear();

        // A Board edit lands while the roster is being built from that read.
        _fx.Clock.AdvanceMinutes(1);
        (await _fx.Service.UpdateDraftAsync(
                vote.Id,
                _fx.DraftFor(vote, AssemblyVoteKind.YesNo, []),
                Guid.NewGuid(),
                TestContext.Current.CancellationToken))
            .Should().Be(AssemblyVoteActionResult.Ok);
        _fx.Db.ChangeTracker.Clear();

        stale!.Status = AssemblyVoteStatus.Open;
        stale.OpenedAt = _fx.Clock.GetCurrentInstant();
        stale.OpenedByUserId = Guid.NewGuid();

        var written = await _fx.Repository.OpenWithRosterAsync(
            stale,
            [new AssemblyVoteRoster
            {
                Id = Guid.NewGuid(),
                VoteId = vote.Id,
                UserId = Guid.NewGuid(),
                IsOfficial = true
            }],
            TestContext.Current.CancellationToken);

        written.Should().BeFalse();
        var stored = await _fx.Db.AssemblyVotes.AsNoTracking()
            .SingleAsync(v => v.Id == vote.Id, TestContext.Current.CancellationToken);
        stored.Status.Should().Be(AssemblyVoteStatus.Draft,
            "the electorate would have been computed from content the vote no longer has");
        (await _fx.Db.AssemblyVoteRosterEntries.AsNoTracking()
            .AnyAsync(r => r.VoteId == vote.Id, TestContext.Current.CancellationToken))
            .Should().BeFalse();
    }

    [HumansFact]
    public async Task GetVotesForMemberAsync_FinishesACloseThatNeverStoredItsResult()
    {
        var vote = await _fx.AddVoteAsync(
            closesAt: _fx.Clock.GetCurrentInstant() + Duration.FromHours(2));

        // A close that got its status down and then died: no result, no audit entry.
        var closing = await _fx.Db.AssemblyVotes
            .SingleAsync(v => v.Id == vote.Id, TestContext.Current.CancellationToken);
        closing.Status = AssemblyVoteStatus.Closed;
        closing.ClosedAt = closing.ClosesAt;
        await _fx.Db.SaveChangesAsync(TestContext.Current.CancellationToken);
        _fx.Db.ChangeTracker.Clear();
        _fx.Clock.AdvanceMinutes(10);

        // A list read, not a read of that vote's own page.
        await _fx.Service.GetVotesForMemberAsync(
            Guid.NewGuid(), TestContext.Current.CancellationToken);

        var stored = await _fx.Db.AssemblyVotes.AsNoTracking()
            .SingleAsync(v => v.Id == vote.Id, TestContext.Current.CancellationToken);
        stored.ResultJson.Should().NotBeNull(
            "an interrupted close must not wait for somebody to open that one vote");
        await _fx.Audit.Received(1).LogAsync(
            GovernanceAuditActions.AssemblyVoteClosed, GovernanceAuditSubjectTypes.AssemblyVote, vote.Id,
            Arg.Any<string>(), AssemblyVoteService.LapseJobName);
    }

    [HumansFact]
    public async Task RunLapseAndReminderSweepAsync_FinishesACloseThatNeverStoredItsResult()
    {
        var vote = await _fx.AddVoteAsync(
            closesAt: _fx.Clock.GetCurrentInstant() + Duration.FromHours(2));

        var closing = await _fx.Db.AssemblyVotes
            .SingleAsync(v => v.Id == vote.Id, TestContext.Current.CancellationToken);
        closing.Status = AssemblyVoteStatus.Closed;
        closing.ClosedAt = closing.ClosesAt;
        await _fx.Db.SaveChangesAsync(TestContext.Current.CancellationToken);
        _fx.Db.ChangeTracker.Clear();
        _fx.Clock.AdvanceMinutes(10);

        await _fx.Service.RunSweepAsync(TestContext.Current.CancellationToken);

        var stored = await _fx.Db.AssemblyVotes.AsNoTracking()
            .SingleAsync(v => v.Id == vote.Id, TestContext.Current.CancellationToken);
        stored.ResultJson.Should().NotBeNull(
            "the sweep queries Open votes, and this one is Closed with its tally still owed");
    }

    [HumansFact]
    public async Task Read_WhileACloseIsStillFinishing_DoesNotReplayIt()
    {
        var vote = await _fx.AddVoteAsync(
            closesAt: _fx.Clock.GetCurrentInstant() + Duration.FromHours(2));

        // A close whose status write has just committed: its own tail — the audit entry, the
        // notification, the tally — is running in another request right now.
        var closing = await _fx.Db.AssemblyVotes
            .SingleAsync(v => v.Id == vote.Id, TestContext.Current.CancellationToken);
        closing.Status = AssemblyVoteStatus.Closed;
        closing.ClosedAt = closing.ClosesAt;
        closing.UpdatedAt = _fx.Clock.GetCurrentInstant();
        await _fx.Db.SaveChangesAsync(TestContext.Current.CancellationToken);
        _fx.Db.ChangeTracker.Clear();

        await _fx.Service.GetVotesForMemberAsync(
            Guid.NewGuid(), TestContext.Current.CancellationToken);

        var stored = await _fx.Db.AssemblyVotes.AsNoTracking()
            .SingleAsync(v => v.Id == vote.Id, TestContext.Current.CancellationToken);
        stored.ResultJson.Should().BeNull(
            "the close is running, not interrupted; the request that owns it stores the tally");
        await _fx.Audit.DidNotReceive().LogAsync(
            GovernanceAuditActions.AssemblyVoteClosed, GovernanceAuditSubjectTypes.AssemblyVote, vote.Id,
            Arg.Any<string>(), Arg.Any<string>());
    }

    [HumansFact]
    public async Task PeekAsync_OnAVoteThatClosedWhileTheRequestWasRunning_RecordsNoPeek()
    {
        var vote = await _fx.AddVoteAsync(
            closesAt: _fx.Clock.GetCurrentInstant() + Duration.FromHours(6));

        // Straight at the repository: the service settles first, so the only way to reach the
        // peek write on a closed row is the race this guards.
        (await _fx.Service.StopAsync(
                vote.Id, Guid.NewGuid(), TestContext.Current.CancellationToken))
            .Should().Be(AssemblyVoteActionResult.Ok);
        _fx.Db.ChangeTracker.Clear();

        var recorded = await _fx.Repository.AddPeekAsync(
            new AssemblyVotePeek
            {
                Id = Guid.NewGuid(),
                VoteId = vote.Id,
                AdminUserId = Guid.NewGuid(),
                PeekedAt = _fx.Clock.GetCurrentInstant()
            },
            TestContext.Current.CancellationToken);

        recorded.Should().BeFalse();
        (await _fx.Db.AssemblyVotePeeks.AsNoTracking()
            .AnyAsync(p => p.VoteId == vote.Id, TestContext.Current.CancellationToken))
            .Should().BeFalse("the results page publishes peeks, and nobody looked early");
    }

    [HumansFact]
    public async Task Read_WhenTheLapseCloseLosesToAnExtend_ReturnsTheVoteAsStillOpen()
    {
        var closesAt = _fx.Clock.GetCurrentInstant() + Duration.FromHours(1);
        var vote = await _fx.AddVoteAsync(closesAt: closesAt);
        var member = Guid.NewGuid();
        await _fx.AddRosterRowAsync(vote.Id, member, isOfficial: true);

        // Past the deadline this read knows about, but an Extend has already moved it.
        _fx.Clock.AdvanceMinutes(90);
        var extended = _fx.Clock.GetCurrentInstant() + Duration.FromHours(5);
        var stored = await _fx.Db.AssemblyVotes
            .SingleAsync(v => v.Id == vote.Id, TestContext.Current.CancellationToken);
        stored.ClosesAt = extended;
        await _fx.Db.SaveChangesAsync(TestContext.Current.CancellationToken);
        _fx.Db.ChangeTracker.Clear();

        var outcome = await _fx.Service.CastBallotAsync(
            vote.Id, member, AssemblyBallotChoice.Yes, null,
            TestContext.Current.CancellationToken);

        outcome.Should().Be(BallotSubmissionOutcome.Recorded,
            "the vote is open until the extended deadline, whatever this request read first");
    }
}
