using Humans.Base.Interfaces;

namespace Humans.Shifts.Services;

/// <summary>Runs <see cref="ShiftSignupService.SendWeeklyDigestAsync"/> for Cron.</summary>
internal sealed class ShiftWeeklyDigestJob(ShiftSignupService signups) : IRecurringJob
{
    public Task ExecuteAsync(CancellationToken cancellationToken = default) =>
        signups.SendWeeklyDigestAsync(cancellationToken);
}
