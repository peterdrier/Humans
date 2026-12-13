using System.Globalization;
using Humans.Base.Authorization;
using Humans.Base.Extensions;
using Humans.Email.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewComponents;
using NodaTime;

namespace Humans.Email.ViewComponents;

internal sealed class CommunityEmailActivityViewComponent(
    IAuthorizationService authorization,
    IEmailOutboxManagement outbox,
    IClock clock,
    ILogger<CommunityEmailActivityViewComponent> logger) : ViewComponent
{
    private const int Days = 28;
    private const string Series = "Emails sent";

    public async Task<IViewComponentResult> InvokeAsync()
    {
        if (!(await authorization.AuthorizeAsync(UserClaimsPrincipal, PolicyNames.AdminOnly)).Succeeded)
            return Content(string.Empty);

        var element = new TagBuilder("span");
        element.Attributes["hidden"] = string.Empty;
        try
        {
            var today = clock.GetCurrentInstant().InUtc().Date;
            var firstDay = today.PlusDays(-Days);
            var activity = await outbox.GetDailySendCountsAsync();
            var sendsByDay = activity.ByDay.ToDictionary(row => row.Date, row => row.SentCount);
            var counts = Enumerable.Range(0, Days)
                .Select(day => sendsByDay.GetValueOrDefault(firstDay.PlusDays(day)).ToString(CultureInfo.InvariantCulture));
            var latest = activity.ByDay
                .Where(row => row.Date <= today && row.SentCount > 0)
                .Max(row => (LocalDate?)row.Date)
                .ToDate();

            element.Attributes["data-counts"] = string.Join(',', counts);
            element.Attributes["data-description"] = "Outbox emails accepted by the mail server.";
            if (latest is not null)
                element.Attributes["data-latest"] = latest;
            element.Attributes["data-community-series"] = Series;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Failed to load email send activity for the Community dashboard");
            element.Attributes["data-community-unavailable"] = Series;
        }

        return new HtmlContentViewComponentResult(element);
    }
}
