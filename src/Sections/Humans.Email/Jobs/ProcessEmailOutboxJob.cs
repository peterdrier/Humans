using Hangfire;
using Humans.Base.Interfaces;
using Humans.Email.Services;

namespace Humans.Email.Jobs;

[DisableConcurrentExecution(timeoutInSeconds: 300)]
internal sealed class ProcessEmailOutboxJob(IEmailOutboxProcessor outbox) : IRecurringJob
{
    public Task ExecuteAsync(CancellationToken cancellationToken = default)
        => outbox.ProcessQueuedAsync(cancellationToken);
}
