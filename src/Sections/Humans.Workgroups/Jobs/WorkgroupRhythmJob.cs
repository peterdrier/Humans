using Humans.Base.Interfaces;
using Humans.Workgroups.Services;

namespace Humans.Workgroups.Jobs;

internal sealed class WorkgroupRhythmJob(IWorkgroupService workgroups) : IRecurringJob
{
    /// <summary>Cron's job id: renaming it orphans the run history.</summary>
    public const string JobId = "workgroups-rhythm";

    public Task ExecuteAsync(CancellationToken ct = default) => workgroups.RunDailyRhythmAsync(ct);
}
