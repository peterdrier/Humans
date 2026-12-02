using Humans.Base.Interfaces;
using Humans.Base.Models;
using Microsoft.AspNetCore.Mvc;

namespace Humans.Base.ViewComponents;

/// <summary>
/// Renders the merged things-to-do list for the signed-in member. Every entry comes from a
/// section contribution, so Shell holds no per-section state — only the ordering, the URL
/// resolution and the hide-when-empty rule.
/// </summary>
public class ThingsToDoViewComponent(
    IEnumerable<ISectionThingsToDo> contributors,
    IServiceProvider services,
    ILogger<ThingsToDoViewComponent> logger) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync()
    {
        var entries = new List<ThingsToDoEntry>();

        foreach (var contributor in contributors)
        {
            try
            {
                var contributed = await contributor.EntriesAsync(services, UserClaimsPrincipal, HttpContext.RequestAborted);
                entries.AddRange(contributed.ToList());
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !HttpContext.RequestAborted.IsCancellationRequested)
            {
                logger.LogError(ex, "Failed to load ThingsToDo entries from {Contributor}", contributor.GetType().Name);
            }
        }

        var model = new ThingsToDoViewModel
        {
            Items = [.. entries
                .OrderBy(e => e.Weight)
                .ThenBy(e => e.Key, StringComparer.Ordinal)
                .Select(ToItem)],
        };

        if (model.Items.Count == 0)
        {
            return Content(string.Empty);
        }

        return View(model);
    }

    private TodoItem ToItem(ThingsToDoEntry entry) => new()
    {
        Title = entry.Text,
        Description = entry.Description ?? string.Empty,
        ActionUrl = ResolveUrl(entry),
        ActionText = entry.ActionText,
        IconClass = entry.IconCssClass,
        PercentComplete = entry.PercentComplete,
    };

    private string? ResolveUrl(ThingsToDoEntry entry) =>
        entry.RawHref ?? (entry.Action is null ? null : Url.Action(entry.Action, entry.Controller));
}
