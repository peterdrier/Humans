using Humans.Base.Interfaces;
using Humans.Budget.Contracts;
using Humans.Budget.Services;

namespace Humans.Budget.Jobs;

internal sealed class TicketingBudgetSyncJob(
    ITicketingBudgetService ticketingBudgetService,
    IBudgetService budgetService,
    ILogger<TicketingBudgetSyncJob> logger) : IRecurringJob
{
    private readonly ITicketingBudgetService _ticketingBudgetService = ticketingBudgetService;
    private readonly IBudgetService _budgetService = budgetService;
    private readonly ILogger<TicketingBudgetSyncJob> _logger = logger;

    public async Task ExecuteAsync(CancellationToken cancellationToken = default)
    {
        var activeYear = await _budgetService.GetActiveYearAsync(cancellationToken);
        if (activeYear is null)
        {
            _logger.LogDebug("No active budget year, skipping ticketing budget sync");
            return;
        }

        _logger.LogInformation("Starting ticketing budget sync for year {YearName}", activeYear.Name);

        var count = await _ticketingBudgetService.SyncActualsAsync(activeYear.Id, cancellationToken);
        _logger.LogInformation("Ticketing budget sync completed: {Count} line items synced", count);
    }
}
