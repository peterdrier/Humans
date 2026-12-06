using Humans.Base.Extensions;
using Humans.Governance.Contracts;
using Humans.Governance.Models;
using Humans.Governance.Services;
using Microsoft.AspNetCore.Mvc;

namespace Humans.Governance.ViewComponents;

/// <summary>
/// The home page copy of the Governance General Assembly cards, while an announced assembly is
/// upcoming or still has an item open: for Asociados and Colaboradores, and for anyone on an open
/// item's voter list (a Board role holder is on it whatever their tier).
/// </summary>
internal sealed class AssemblyVotesCardViewComponent(IAssemblyVoteService votes, IGovernanceService tiers) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync()
    {
        if (UserClaimsPrincipal.GetUserId() is not { } userId)
        {
            return Content(string.Empty);
        }

        var agendas = await votes.GetUpcomingAgendasAsync(viewerIsBoardOrAdmin: false);
        if (agendas.Count == 0)
        {
            return Content(string.Empty);
        }

        var myVotes = await votes.GetVotesForMemberAsync(userId);
        var cards = agendas.Select(a => new AssemblyVotingViewModel(a, AssemblyVoteSteps.For(a, myVotes))).ToList();
        var canVote = cards.Any(c => c.Steps.All.Count > 0);
        return canVote || await tiers.GetMembershipTierAsync(userId) != MembershipTier.Volunteer
            ? View(cards)
            : Content(string.Empty);
    }
}
