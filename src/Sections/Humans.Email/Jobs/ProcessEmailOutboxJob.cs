using Humans.Base.Interfaces;
using Humans.Email.Services;

namespace Humans.Email.Jobs;

internal sealed class ProcessEmailOutboxJob(IEmailOutboxProcessor outbox) : IRecurringJob
{
    public Task ExecuteAsync(CancellationToken cancellationToken = default)
        => outbox.ProcessQueuedAsync(cancellationToken);
}
