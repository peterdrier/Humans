using Humans.Base.Interfaces;
using Humans.Settings.Contracts;
using Microsoft.AspNetCore.Mvc;

namespace Humans.Settings.ViewComponents;

/// <summary>No admin check here: the tab is contributed under <c>PolicyNames.AdminOnly</c>, so non-admins never get it.</summary>
internal sealed class RetentionSettingsTabViewComponent(
    ISettingsService settingsService,
    IEnumerable<IRetentionPeriodContributor> contributors) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync()
    {
        return View(new RetentionSettingsTabViewModel(await settingsService.GetRetentionDaysAsync(),
            contributors.Select(c => c.Label).Order(StringComparer.Ordinal).ToList()));
    }
}

internal sealed record RetentionSettingsTabViewModel(int Days, IReadOnlyList<string> AppliesTo);
