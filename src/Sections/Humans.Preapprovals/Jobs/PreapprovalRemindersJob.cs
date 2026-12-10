using Humans.Base.Interfaces;
using Humans.Preapprovals.Services;

namespace Humans.Preapprovals.Jobs;

/// <summary>Thin trigger: <see cref="PreapprovalDeadlineReminders"/> owns selection and delivery.</summary>
internal sealed class PreapprovalRemindersJob(PreapprovalDeadlineReminders reminders) : IRecurringJob
{
    /// <summary>Cron's job id: renaming it orphans the run history.</summary>
    public const string JobId = "preapprovals-reminders";

    public Task ExecuteAsync(CancellationToken ct = default) => reminders.SendDeadlineRemindersAsync(ct);
}
