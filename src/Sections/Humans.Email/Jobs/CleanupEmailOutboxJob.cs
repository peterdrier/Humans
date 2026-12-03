using Humans.Base.Interfaces;
using Humans.Email.Services;

namespace Humans.Email.Jobs;

internal sealed class CleanupEmailOutboxJob(
    IEmailOutboxManagement outbox,
    ILogger<CleanupEmailOutboxJob> logger) : IRecurringJob
{
    public async Task ExecuteAsync(CancellationToken cancellationToken = default)
    {
        var deletedCount = await outbox.PurgeExpiredAsync(cancellationToken);

        logger.LogInformation("CleanupEmailOutboxJob deleted {Count} sent messages", deletedCount);
    }
}
