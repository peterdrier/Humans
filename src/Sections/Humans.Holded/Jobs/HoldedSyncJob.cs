using Humans.Base.Interfaces;
using Humans.Holded.Services;

namespace Humans.Holded.Jobs;

internal sealed class HoldedSyncJob(IHoldedNightlySync sync) : IRecurringJob
{
    public Task ExecuteAsync(CancellationToken cancellationToken = default) =>
        sync.RunAsync(cancellationToken);
}
