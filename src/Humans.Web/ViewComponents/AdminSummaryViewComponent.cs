using System.Globalization;
using Humans.Base.Interfaces;
using Humans.Base.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NodaTime;

namespace Humans.Web.ViewComponents;

/// <summary>
/// Sections supply their own rows and shortcuts. Only the queue counts come from the sidebar.
/// </summary>
public sealed class AdminSummaryViewComponent(
    IAuthorizationService authorization,
    IUserActivityTracker activityTracker,
    IServiceProvider serviceProvider,
    IEnumerable<ISectionAdminTiles> tileContributors,
    IEnumerable<ISectionAdminNav> navContributors,
    IWebHostEnvironment environment,
    ILogger<AdminSummaryViewComponent> logger) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync()
    {
        var groups = await AdminNavItems.ForRequestAsync(
            this, navContributors, authorization, environment, serviceProvider, logger);
        var tiles = tileContributors
            .SelectMany(c => c.Tiles())
            .OrderBy(t => t.Weight)
            .ThenBy(t => t.Key, StringComparer.Ordinal);

        var rows = new List<AdminSummaryTileViewModel>();
        var statistics = new List<StatTileViewModel>();
        var shortcuts = new List<AdminSidebarItemViewModel>();
        foreach (var tile in tiles)
        {
            if (tile.Policy is not null)
            {
                var auth = await authorization.AuthorizeAsync(HttpContext.User, null, tile.Policy);
                if (!auth.Succeeded) continue;
            }

            var tools = await AdminNavItems.VisibleAsync(tile.Tools, null, HttpContext.User,
                authorization, environment, serviceProvider, logger);
            if (tile.Value is null)
            {
                shortcuts.AddRange(tools);
                continue;
            }

            AdminTileValue? value;
            try
            {
                value = await tile.Value(serviceProvider, HttpContext.RequestAborted);
            }
            catch (Exception ex) when (!HttpContext.RequestAborted.IsCancellationRequested)
            {
                // One section's summary read must not take the whole dashboard down.
                logger.LogError(ex, "Failed to compute admin tile {Key}", tile.Key);
                value = new AdminTileValue("—", "unavailable", TileSeverity.Warning);
            }

            if (value is null) continue;
            if (tile.Tools.Count > 0)
                rows.Add(new AdminSummaryTileViewModel(tile.Label, value, tools));
            else
                statistics.Add(new StatTileViewModel(tile.Label, value.Display, value.Secondary, value.Detail, value.Severity));
        }

        return View(new AdminSummaryViewModel(rows, shortcuts, groups, statistics,
            Active(Duration.FromMinutes(5)), Active(Duration.FromHours(1)), Active(Duration.FromHours(24))));
    }

    private string Active(Duration window) =>
        activityTracker.CountActiveWithin(window).ToString("N0", CultureInfo.CurrentCulture);
}

public sealed record AdminSummaryViewModel(
    IReadOnlyList<AdminSummaryTileViewModel> Rows,
    IReadOnlyList<AdminSidebarItemViewModel> Shortcuts,
    IReadOnlyList<AdminSidebarGroupViewModel> Groups,
    IReadOnlyList<StatTileViewModel> Statistics,
    string ActiveFiveMinutes,
    string ActiveHour,
    string ActiveDay);

public sealed record AdminSummaryTileViewModel(
    string Label, AdminTileValue Value, IReadOnlyList<AdminSidebarItemViewModel> Tools);
