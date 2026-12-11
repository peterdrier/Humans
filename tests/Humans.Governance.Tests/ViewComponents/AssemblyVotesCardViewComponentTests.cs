using Humans.Base.Authorization;
using System.Security.Claims;
using AwesomeAssertions;
using Humans.Base;
using Humans.Base.Interfaces;
using Humans.Governance.Contracts;
using Humans.Governance.Data;
using Humans.Governance.Domain;
using Humans.Governance.Models;
using Humans.Governance.Services;
using Humans.Governance.Services.Dtos;
using Humans.Governance.ViewComponents;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewComponents;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NodaTime;
using NSubstitute;
using Xunit;

namespace Humans.Governance.Tests.ViewComponents;

/// <summary>The home page's assembly cards, and the Things to do rows they replace.</summary>
public sealed class AssemblyVotesCardViewComponentTests
{
    private readonly Guid _userId = Guid.NewGuid();
    private readonly IAssemblyVoteService _votes = Substitute.For<IAssemblyVoteService>();
    private readonly IGovernanceService _tiers = Substitute.For<IGovernanceService>();

    private static readonly GeneralAssemblyAgenda Agenda = new(
        Guid.NewGuid(), Instant.FromUtc(2026, 12, 16, 18, 0), "Online", null, "", Instant.FromUtc(2026, 12, 1, 0, 0), [], null);

    private IReadOnlyList<PastAssembly> _past = [];

    private ClaimsPrincipal User => new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, _userId.ToString())], "test"));

    private async Task<IViewComponentResult> InvokeAsync(MembershipTier tier, params GeneralAssemblyAgenda[] agendas)
    {
        _tiers.GetMembershipTierAsync(_userId, Arg.Any<CancellationToken>()).Returns(tier);
        _votes.GetUpcomingAgendasAsync(false, Arg.Any<CancellationToken>()).Returns(agendas);
        _votes.GetPastAssembliesAsync(false, Arg.Any<CancellationToken>()).Returns(_past);
        var component = new AssemblyVotesCardViewComponent(_votes, _tiers)
        {
            ViewComponentContext = new ViewComponentContext
            {
                ViewContext = new ViewContext { HttpContext = new DefaultHttpContext { User = User } }
            }
        };
        return await component.InvokeAsync();
    }

    [HumansFact]
    public async Task InvokeAsync_Volunteer_RendersNothing()
    {
        var result = await InvokeAsync(MembershipTier.Volunteer, Agenda);

        result.Should().BeOfType<ContentViewComponentResult>();
    }

    [HumansFact]
    public async Task InvokeAsync_VolunteerOnVoterList_RendersCards()
    {
        var item = new GeneralAssemblyAgendaItem(Guid.NewGuid(), 1, "Secretary", "", "en", false,
            AssemblyVoteKind.RankedChoice, default, null, AssemblyVoteStatus.Open, []);
        _votes.GetVotesForMemberAsync(_userId, Arg.Any<CancellationToken>()).Returns(
            [ListItem(item.VoteId) with { GeneralAssemblyId = Agenda.Id }]);

        var result = await InvokeAsync(MembershipTier.Volunteer, Agenda with { Items = [item] });

        result.Should().BeOfType<ViewViewComponentResult>();
    }

    [HumansFact]
    public async Task InvokeAsync_NoUpcomingAssembly_RendersNothing()
    {
        var result = await InvokeAsync(MembershipTier.Asociado);

        result.Should().BeOfType<ContentViewComponentResult>();
    }

    [HumansTheory]
    [InlineData(MembershipTier.Asociado)]
    [InlineData(MembershipTier.Colaborador)]
    public async Task InvokeAsync_TierMemberWithAssembly_RendersCards(MembershipTier tier)
    {
        var result = await InvokeAsync(tier, Agenda);

        var model = result.Should().BeOfType<ViewViewComponentResult>().Subject.ViewData!.Model;
        model.Should().BeOfType<AssemblyCardsViewModel>()
            .Which.Upcoming.Should().ContainSingle(c => c.Agenda.Id == Agenda.Id);
    }

    [HumansFact]
    public async Task InvokeAsync_VolunteerVotedInClosedAssembly_RendersResults()
    {
        var item = new GeneralAssemblyAgendaItem(Guid.NewGuid(), 1, "Budget", "", "en", false,
            AssemblyVoteKind.YesNo, default, null, AssemblyVoteStatus.Closed, []);
        var closed = Agenda with { Items = [item] };
        _past = [new PastAssembly(closed.Id, closed.StartsAt, closed.StartsAt, ResultsAreNew: true)];
        _votes.GetAssemblyResultsAsync(closed.Id, false, Arg.Any<CancellationToken>())
            .Returns(new AssemblyResults(closed, new Dictionary<Guid, AssemblyVoteResultsView>()));
        _votes.GetVotesForMemberAsync(_userId, Arg.Any<CancellationToken>()).Returns(
            [ListItem(item.VoteId) with { Status = AssemblyVoteStatus.Closed, GeneralAssemblyId = closed.Id }]);

        var result = await InvokeAsync(MembershipTier.Volunteer);

        var model = result.Should().BeOfType<ViewViewComponentResult>().Subject.ViewData!.Model;
        model.Should().BeOfType<AssemblyCardsViewModel>()
            .Which.Recent.Should().ContainSingle(r => r.WasOnRoster);
    }

    [HumansFact]
    public async Task ThingsToDo_AssemblyItem_HasNoRow()
    {
        var standalone = ListItem(Guid.NewGuid());
        _votes.GetVotesForMemberAsync(_userId, Arg.Any<CancellationToken>()).Returns(
        [
            standalone,
            standalone with { Id = Guid.NewGuid(), Title = "Agenda item", GeneralAssemblyId = Agenda.Id }
        ]);
        using var services = new ServiceCollection()
            .AddSingleton(_votes)
            .AddSingleton(Localizer())
            .AddSingleton<ICurrentUserContext>(new FakeCurrentUserContext().AsUser(_userId))
            .BuildServiceProvider();

        var entries = await ((ISectionThingsToDo)new Section()).EntriesAsync(services);

        entries.Should().ContainSingle().Which.Key.Should().Be($"assembly-vote-{standalone.Id}");
    }

    private static AssemblyVoteListItem ListItem(Guid voteId) => new(voteId, "Standalone", AssemblyVoteStatus.Open,
        AssemblyVoteKind.YesNo, Instant.FromUtc(2026, 12, 20, 0, 0), null, true, false,
        new AssemblyVoteParticipation(10, 0, 0, 0, 0, 0, null));

    private static IStringLocalizer<SharedResource> Localizer()
    {
        var localizer = Substitute.For<IStringLocalizer<SharedResource>>();
        localizer[Arg.Any<string>()].Returns(c => new LocalizedString(c.Arg<string>(), c.Arg<string>()));
        localizer[Arg.Any<string>(), Arg.Any<object[]>()].Returns(c => new LocalizedString(c.Arg<string>(), c.Arg<string>()));
        return localizer;
    }
}
