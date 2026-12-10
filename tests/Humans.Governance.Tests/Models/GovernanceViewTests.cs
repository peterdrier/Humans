using System.Globalization;
using System.Resources;
using System.Text.Encodings.Web;
using AwesomeAssertions;
using Humans.Base;
using Humans.Base.Extensions;
using Humans.Base.ViewComponents;
using Humans.Governance.Models;
using Humans.Governance.Domain;
using Humans.Governance.Data;
using Humans.Governance.Services;
using Humans.Governance.Services.Dtos;
using Humans.Governance.Contracts;
using Humans.Governance.ViewComponents;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Razor;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using NSubstitute;

namespace Humans.Governance.Tests.Models;

public sealed class GovernanceViewTests
{
    [HumansTheory]
    [Xunit.InlineData(true, true)]
    [Xunit.InlineData(true, false)]
    [Xunit.InlineData(false, true)]
    [Xunit.InlineData(false, false)]
    public async Task TermStatus_KeepsExpiryWarningButOnlyOffersRenewalWithoutAPendingApplication(bool expired, bool pending)
    {
        using var culture = new CultureScope("en");
        var model = new MemberTermStatusViewModel(MembershipTier.Colaborador,
            new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), !expired, expired, pending);
        var html = await RenderAsync("/Views/Shared/Components/MemberTermStatus/Default.cshtml", model, Substitute.For<IUserService>());
        var message = new ResourceManager(typeof(SharedResource))
            .GetString("Dashboard_TierApplicationPending", CultureInfo.CurrentUICulture)!;

        html.Should().Contain("fa-clock");
        if (pending)
            html.Should().NotContain("<a ").And.Contain(HtmlEncoder.Default.Encode(message));
        else
            html.Should().Contain("<a ").And.NotContain(HtmlEncoder.Default.Encode(message));
    }

    [HumansFact]
    public async Task DisclosedBallots_RenderCanonicalIdentity_AndKeepErasedVotersUnlinked()
    {
        using var culture = new CultureScope("en");
        var known = Guid.NewGuid();
        var missing = Guid.NewGuid();
        var users = Substitute.For<IUserService>();
        users.GetUserInfoAsync(known, Arg.Any<CancellationToken>()).Returns(
            UserInfo.Create(new User { Id = known, BurnerName = "Current <b>&" }, [], [], null));
        var at = Instant.FromUtc(2026, 1, 1, 12, 0);
        AssemblyBallotDisclosureRow[] ballots =
        [
            new(missing, "B stale", false, AssemblyBallotChoice.No, null, 2),
            new(null, "Erased identity", false, AssemblyBallotChoice.Abstain, null, 3),
            new(known, "A stale", true, AssemblyBallotChoice.Yes, null, 1),
        ];
        var vote = new AssemblyVoteDetail(Guid.NewGuid(), "Motion", "Official text", "es", false, null,
            AssemblyVoteKind.YesNo, RequiredMajority.Simple, AssemblyVoteStatus.Closed, at, at, null,
            true, true, false, [], null, new AssemblyVoteParticipation(1, 2, 1, 2, 0, 0, null));
        var result = new AssemblyVoteResult(
            new AssemblyVoteAudienceResult(1, 1, new YesNoTally(1, 0, 0), null, null, AssemblyVoteVerdict.Passed, []),
            null, AssemblyVoteMethod.YesNo, at);
        var results = new AssemblyVoteResultsView(vote, result, [], ballots, "Recorded acta");
        var admin = new AssemblyVoteBallotsViewModel { VoteId = vote.Id, Ballots = ballots };
        var unknown = new ResourceManager(typeof(SharedResource)).GetString("Common_Unknown", CultureInfo.CurrentUICulture)!;
        foreach (var (page, model) in new (string, object)[] { ("Results", results), ("Admin/Ballots", admin) })
        {
            var html = await RenderAsync($"/Views/Governance/Votes/{page}.cshtml", model, users);
            var encoded = HtmlEncoder.Default.Encode("Current <b>&");
            html.Should().Contain(encoded).And.Contain(HtmlEncoder.Default.Encode(unknown));
            html.Should().NotContain("Current <b>&").And.NotContain("A stale").And.NotContain("B stale").And.NotContain("Erased identity");
            html.Should().MatchRegex(@"<td[^>]*>\s*—\s*</td>");
            html.IndexOf(encoded, StringComparison.Ordinal).Should().BeLessThan(html.IndexOf(HtmlEncoder.Default.Encode(unknown), StringComparison.Ordinal));
        }
        await users.DidNotReceive().GetUserInfoAsync(Guid.Empty, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task Results_LevelElection_ShowsTiedSeatNotCastingVote()
    {
        using var culture = new CultureScope("en");
        string[] keys = ["ana", "ben"];
        AssemblyVoteCounting.CountableBallot[] ballots =
        [
            new(AssemblyBallotChoice.Ranked, ["ana", "ben"]), new(AssemblyBallotChoice.Ranked, ["ben", "ana"]),
            new(AssemblyBallotChoice.Abstain, null)
        ];
        var audience = new AssemblyVoteAudienceResult(3, 3, null, null, null, AssemblyVoteVerdict.Tie, [],
            AssemblyVoteCounting.CountPairs(ballots, keys), 1, AssemblyVoteCounting.CountSupport(ballots, keys));
        var election = AssemblyVoteCounting.ElectInChain([], new AssemblyVoteCounting.ChainItem(new ChainTitle("Secretary", "Secretary"), audience, keys, 1));
        var results = RankedResults(new AssemblyVoteResult(audience, null, AssemblyVoteMethod.RankedPairs, Instant.FromUtc(2026, 1, 1, 12, 0)),
            new AssemblyElections(election, null));

        var html = await RenderAsync("/Views/Governance/Votes/Results.cshtml", results, Substitute.For<IUserService>());

        html.Should().Contain(Text("Governance_Votes_HowCountedHeading"))
            .And.Contain(Encode(Text("Governance_Votes_PairLevel", "Ana", "Ben", 1, 1)))
            .And.Contain(Encode(Text("Governance_Votes_BallotTotals", 3, 1)))
            .And.Contain(Encode(Text("Governance_Votes_SupportMajority", "Ana", 2, 0)))
            .And.Contain(Encode(Text("Governance_Votes_SeatsTied", 1, "Ana, Ben")))
            .And.Contain(Encode(Text("Governance_Votes_TieBreakEveryOrder", 2)))
            .And.NotContain(Encode(Text("Governance_Votes_TieNotice")));
    }

    [HumansFact]
    public async Task Results_ElectionPassed_HeadsTextAsVotedOn()
    {
        using var culture = new CultureScope("en");
        string[] keys = ["ana", "ben"];
        AssemblyVoteCounting.CountableBallot[] ballots = [new(AssemblyBallotChoice.Ranked, ["ana", "ben"])];
        var audience = new AssemblyVoteAudienceResult(1, 1, null, null, null, AssemblyVoteVerdict.Passed, [],
            AssemblyVoteCounting.CountPairs(ballots, keys), 0, AssemblyVoteCounting.CountSupport(ballots, keys));
        var election = AssemblyVoteCounting.ElectInChain([], new AssemblyVoteCounting.ChainItem(new ChainTitle("Secretary", "Secretary"), audience, keys, 1));
        var results = RankedResults(new AssemblyVoteResult(audience, null, AssemblyVoteMethod.RankedPairs, Instant.FromUtc(2026, 1, 1, 12, 0)),
            new AssemblyElections(election, null));

        var html = await RenderAsync("/Views/Governance/Votes/Results.cshtml", results, Substitute.For<IUserService>());

        html.Should().Contain(Text("Governance_Votes_OfficialTextVotedHeading"))
            .And.NotContain(Text("Governance_Votes_OfficialTextAdoptedHeading"));
    }

    [HumansFact]
    public async Task Results_LinkedCandidate_ShowsMemberBesideLabel()
    {
        using var culture = new CultureScope("en");
        var member = Guid.NewGuid();
        var users = Substitute.For<IUserService>();
        users.GetUserInfoAsync(member, Arg.Any<CancellationToken>()).Returns(
            UserInfo.Create(new User { Id = member, BurnerName = "Sparkle Fox" }, [], [], null));
        string[] keys = ["ana", "ben"];
        AssemblyVoteCounting.CountableBallot[] ballots = [new(AssemblyBallotChoice.Ranked, ["ana", "ben"])];
        var audience = new AssemblyVoteAudienceResult(1, 1, null, null, null, AssemblyVoteVerdict.Passed, [],
            AssemblyVoteCounting.CountPairs(ballots, keys), 0, AssemblyVoteCounting.CountSupport(ballots, keys));
        var election = AssemblyVoteCounting.ElectInChain([], new AssemblyVoteCounting.ChainItem(new ChainTitle("Secretary", "Secretary"), audience, keys, 1));
        var results = RankedResults(new AssemblyVoteResult(audience, null, AssemblyVoteMethod.RankedPairs, Instant.FromUtc(2026, 1, 1, 12, 0)),
            new AssemblyElections(election, null));
        results = results with
        {
            Vote = results.Vote with { Options = [new("ana", "Ana", 0, member), new("ben", "Ben", 1)] }
        };

        var html = await RenderAsync("/Views/Governance/Votes/Results.cshtml", results, users);

        html.Should().Contain(Text("Governance_Votes_CandidatesHeading"))
            .And.MatchRegex(@"badge bg-success"">Ana</span>\s*<span>Sparkle Fox</span>");
    }

    [HumansFact]
    public async Task Results_StoredInstantRunoff_StillRenders()
    {
        using var culture = new CultureScope("en");
        var round = new InstantRunoffRound(1, new Dictionary<string, int>(StringComparer.Ordinal) { ["ana"] = 2, ["ben"] = 1 }, 0, null, "ana");
        var audience = new AssemblyVoteAudienceResult(3, 3, null, [round], "ana", AssemblyVoteVerdict.Passed, []);
        var results = RankedResults(new AssemblyVoteResult(audience, null, AssemblyVoteMethod.InstantRunoff, Instant.FromUtc(2026, 1, 1, 12, 0)), null);

        var html = await RenderAsync("/Views/Governance/Votes/Results.cshtml", results, Substitute.For<IUserService>());

        html.Should().Contain(Text("Governance_Votes_RoundsHeading"))
            .And.Contain(Encode(Text("Governance_Votes_WinnerLabel", "Ana")))
            .And.NotContain(Text("Governance_Votes_HowCountedHeading"));
    }

    private static AssemblyVoteResultsView RankedResults(AssemblyVoteResult result, AssemblyElections? elections)
    {
        var at = result.ComputedAt;
        var vote = new AssemblyVoteDetail(Guid.NewGuid(), "Secretary", "Official text", "en", false, null,
            AssemblyVoteKind.RankedChoice, RequiredMajority.Simple, AssemblyVoteStatus.Closed, at, at, null,
            false, false, false, [new("ana", "Ana", 0), new("ben", "Ben", 1)], null,
            new AssemblyVoteParticipation(3, 3, 0, 0, 0, 0, null));
        return new AssemblyVoteResultsView(vote, result, [], null, "Recorded acta", elections);
    }

    private static string Text(string key, params object[] args) =>
        string.Format(CultureInfo.CurrentCulture,
            new ResourceManager(typeof(GovernanceResource)).GetString(key, CultureInfo.CurrentUICulture)!, args);

    private static string Encode(string text) => HtmlEncoder.Default.Encode(text);

    private static async Task<string> RenderAsync(string viewPath, object model, IUserService users)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(GovernanceViewTests).Assembly.GetName().Name,
            EnvironmentName = "Testing",
        });
        builder.Services.AddLocalization();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddControllersWithViews()
            .AddApplicationPart(typeof(GovernanceResource).Assembly)
            .AddApplicationPart(typeof(HumanViewComponent).Assembly)
            .AddViewLocalization();
        builder.Services.AddSingleton(users);
        var url = Substitute.For<IUrlHelper>();
        url.Action(Arg.Any<UrlActionContext>()).Returns("/");
        var urls = Substitute.For<IUrlHelperFactory>();
        urls.GetUrlHelper(Arg.Any<ActionContext>()).Returns(url);
        builder.Services.AddSingleton(urls);
        builder.Services.AddSingleton<Base.Interfaces.IOrgTimeZone>(FixedOrgTimeZone.Madrid);
        await using var app = builder.Build();
        using var scope = app.Services.CreateScope();
        var services = scope.ServiceProvider;
        var result = services.GetRequiredService<IRazorViewEngine>()
            .GetView(null, viewPath, isMainPage: false);
        result.Success.Should().BeTrue();
        var http = new DefaultHttpContext { RequestServices = services };
        var route = new RouteData();
        route.Values["controller"] = "AssemblyVotes";
        route.Values["action"] = Path.GetFileNameWithoutExtension(viewPath);
        var action = new ActionContext(http, route, new Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor());
        var data = new ViewDataDictionary(services.GetRequiredService<IModelMetadataProvider>(), new ModelStateDictionary()) { Model = model };
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        var context = new ViewContext(action, result.View!, data,
            new TempDataDictionary(http, Substitute.For<ITempDataProvider>()), writer, new HtmlHelperOptions());
        await result.View!.RenderAsync(context);
        return writer.ToString();
    }
}
