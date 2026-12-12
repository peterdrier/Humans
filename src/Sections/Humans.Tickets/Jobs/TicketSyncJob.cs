using Humans.Base.Interfaces;

namespace Humans.Tickets.Jobs;

// Keep old job entry points inert while callers move to the native checkout.
internal sealed class TicketSyncJob(ILogger<TicketSyncJob> logger) : IRecurringJob
{
    public Task ExecuteAsync(CancellationToken cancellationToken = default) => RunNowAsync(cancellationToken);

    public Task RunNowAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        logger.LogDebug("Ignored a retired Ticket Tailor sync request");
        return Task.CompletedTask;
    }
}
