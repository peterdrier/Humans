using Humans.Users.Services;
using Hangfire;
using NodaTime;
using Humans.Base.Interfaces;

namespace Humans.Users.Jobs;

/// <summary>Suspends members who haven't re-consented to required documents after the grace period.</summary>
/// <remarks>
/// The schedule, metric and failure boundary; the sweep is <see cref="INonCompliantMemberSuspension"/>.
/// </remarks>
[DisableConcurrentExecution(timeoutInSeconds: 300)]
internal sealed class SuspendNonCompliantMembersJob(
    INonCompliantMemberSuspension suspension,
    ILogger<SuspendNonCompliantMembersJob> logger,
    IClock clock) : IRecurringJob
{
    public async Task ExecuteAsync(CancellationToken cancellationToken = default)
    {
        logger.LogInformation(
            "Starting non-compliant member suspension check at {Time}",
            clock.GetCurrentInstant());

        try
        {
            await suspension.SuspendNonCompliantAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Non-compliant member suspension check interrupted by shutdown");
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error checking non-compliant members");
            throw;
        }
    }
}
