using System.Globalization;
using Humans.Base.Authorization;
using Humans.Settings.Contracts;
using Humans.Shifts.Data;
using Humans.Shifts.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewComponents;
using NodaTime;

namespace Humans.Shifts.ViewComponents;

internal sealed class CommunityShiftActivityViewComponent(
    IAuthorizationService authorization,
    ISettingsService settings,
    IShiftRotaRows rotaRows,
    IClock clock,
    ILogger<CommunityShiftActivityViewComponent> logger) : ViewComponent
{
    private const int Days = 28;
    private const string Series = "Shift signups";

    public async Task<IViewComponentResult> InvokeAsync()
    {
        if (!(await authorization.AuthorizeAsync(UserClaimsPrincipal, PolicyNames.BoardOrAdmin)).Succeeded)
            return Content(string.Empty);

        var element = new TagBuilder("span");
        element.Attributes["hidden"] = string.Empty;
        try
        {
            var today = clock.GetCurrentInstant().InUtc().Date;
            var firstDay = today.PlusDays(-Days);
            if (settings.GetActiveEventSettings() is not { IsOffSeason: false } active)
                return Content(string.Empty);

            var shifts = await rotaRows.GetEventShiftsAsync(new ShiftEventQuery(active.Id));
            var signupsByDay = shifts.SelectMany(shift => shift.Signups)
                .Select(signup => signup.CreatedAt.InUtc().Date)
                .Where(date => date >= firstDay && date < today)
                .ToLookup(date => date);
            var counts = Enumerable.Range(0, Days)
                .Select(day => signupsByDay[firstDay.PlusDays(day)].Count().ToString(CultureInfo.InvariantCulture));

            element.Attributes["data-counts"] = string.Join(',', counts);
            element.Attributes["data-description"] = "Signup records created for the active event, across all statuses.";
            element.Attributes["data-community-series"] = Series;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Failed to load shift signup activity for the Community dashboard");
            element.Attributes["data-community-unavailable"] = Series;
        }

        return new HtmlContentViewComponentResult(element);
    }
}
