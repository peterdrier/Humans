using Humans.Base.Authorization;
using Humans.Camps.Contracts;
using Humans.Debug.Services;
using Humans.Email.Contracts;
using Humans.Governance.Contracts;
using Humans.Settings.Contracts;
using Humans.Shifts.Contracts;
using Humans.Teams.Contracts;
using Humans.Tickets.Contracts;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NodaTime;

namespace Humans.Debug.ViewComponents;

internal sealed class UserSetMembershipCardViewComponent(
    IAuthorizationService authorization,
    IUserService users,
    ISettingsService settings,
    ITeamService teams,
    IGovernanceService governance,
    IShiftView shifts,
    ITicketService tickets,
    ICampService camps,
    ICommunicationPreferenceService preferences,
    IClock clock,
    ILogger<UserSetMembershipCardViewComponent> logger) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync()
    {
        if (!(await authorization.AuthorizeAsync(HttpContext.User, PolicyNames.BoardOrAdmin)).Succeeded)
            return Content(string.Empty);

        try
        {
            var now = clock.GetCurrentInstant();
            var snapshot = await users.GetAllUserInfosAsync();
            CommunityEvent? current = null;
            if (settings.GetActiveEventSettings() is { IsOffSeason: false } active)
            {
                current = new CommunityEvent(active, await tickets.GetAllParticipationsAsync(),
                    await tickets.GetTicketOrdersAsync(), await shifts.GetUsersAsync(snapshot.Select(u => u.Id)),
                    await camps.GetCampsForEventAsync(active.Id));
            }

            return View(UserSetMembershipCalculator.Build(snapshot, await teams.GetTeamsAsync(),
                await governance.GetMembershipTiersAsync(),
                await preferences.GetPreferencesForCategoryAsync(MessageCategory.Marketing), current, now));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A missing event source must never turn into an inflated outreach pool.
            logger.LogError(ex, "Community dashboard unavailable");
            return View();
        }
    }
}
