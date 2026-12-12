using Humans.Tickets.Services;
using Microsoft.AspNetCore.Mvc;

namespace Humans.Tickets.ViewComponents;

/// <summary><see cref="Section"/> gates the tab on TicketsPolicies.Manage, so every viewer who reaches it may edit.</summary>
internal sealed class TicketsSettingsTabViewComponent(ITicketManagement tickets) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync() =>
        View(new TicketsSettingsTabModel(
            await tickets.GetPostEventHoldDaysAsync()));
}

internal sealed record TicketsSettingsTabModel(int PostEventHoldDays);
