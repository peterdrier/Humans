using Hangfire;
using NodaTime;
using Humans.Base.Interfaces;
using Humans.Consent.Services;

namespace Humans.Consent.Jobs;

[DisableConcurrentExecution(timeoutInSeconds: 300)]
internal sealed class SyncLegalDocumentsJob(
    ILegalDocumentSyncRunner runner,
    ILogger<SyncLegalDocumentsJob> logger,
    IClock clock) : IRecurringJob
{
    public async Task ExecuteAsync(CancellationToken cancellationToken = default)
    {
        logger.LogInformation("Starting legal document sync at {Time}", clock.GetCurrentInstant());

        try
        {
            await runner.SyncAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Legal document sync cancelled during shutdown");
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error syncing legal documents");
            throw;
        }
    }
}
