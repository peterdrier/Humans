using Humans.Audit.Contracts;
using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Base.Interfaces;
using Humans.Cron.Data;
using Humans.Cron.Domain;
using Humans.Cron.Models;
using Humans.Users.Contracts;
using NodaTime;

namespace Humans.Cron.Services;

internal sealed class CronService(
    ICronRepository repo, CronJobs jobs, CronRunner runner, IAuditLogService audit, IClock clock, IOrgTimeZone orgTimeZone,
    ICurrentUserContext caller, IUserService users, ISystemRoleService roles)
    : ICronService
{
    /// <summary>Peter, 2026-12-02: enough to see a pattern, short enough that the table stays small.</summary>
    internal static readonly Duration KeepRunsFor = Duration.FromDays(90);

    private const int RunsShown = 100;

    public Task StartRunAsync(Guid runId, string jobId, CronRunTrigger trigger, CancellationToken ct = default) =>
        repo.AddAsync(new CronRun
        {
            Id = runId,
            JobId = jobId,
            Trigger = trigger,
            StartedAt = clock.GetCurrentInstant(),
            Result = CronRunResult.Running,
        }, ct);

    public async Task<RunNowResult> RunNowAsync(string jobId, CancellationToken ct = default)
    {
        var actorUserId = await RequireAdminAsync(ct);
        if (jobs.FindRunnable(jobId) is not { IsRecurring: true } job)
            return RunNowResult.NotFound;
        if (runner.TryStart(job, CronRunTrigger.RunNow) is not { } runId)
            return RunNowResult.AlreadyRunning;

        await audit.LogAsync(CronAuditActions.CronJobRunByHand, "CronRun", runId, $"Ran {job.Id} by hand", actorUserId);
        return RunNowResult.Started;
    }

    /// <summary>The signed-in Admin, checked on the survivor of a merged-away cookie.</summary>
    private async Task<Guid> RequireAdminAsync(CancellationToken ct)
    {
        var userId = caller.RequireUserId();
        userId = (await users.GetUserInfoAsync(userId, ct))?.Id ?? userId;
        if (!await roles.IsUserAdminAsync(userId, ct))
            throw new AccessDeniedException("Only an Admin does this.");
        return userId;
    }

    public Task FinishRunAsync(Guid runId, CronRunResult result, string? errorType, CancellationToken ct = default) =>
        repo.FinishAsync(runId, result, errorType, clock.GetCurrentInstant(), ct);

    public Task RecordSkippedAsync(string jobId, CancellationToken ct = default)
    {
        var now = clock.GetCurrentInstant();
        return repo.AddAsync(new CronRun
        {
            Id = Guid.NewGuid(),
            JobId = jobId,
            Trigger = CronRunTrigger.Schedule,
            StartedAt = now,
            FinishedAt = now,
            Result = CronRunResult.Skipped,
        }, ct);
    }

    /// <summary>A job that has never run is not missed: its first run waits for its schedule.</summary>
    public async Task<IReadOnlyList<CronJob>> GetMissedAsync(Instant until, CancellationToken ct = default)
    {
        var lastStarted = (await repo.GetLatestPerJobAsync(ct)).ToDictionary(r => r.JobId, r => r.StartedAt, StringComparer.Ordinal);
        return [.. jobs.Scheduled.Where(j => lastStarted.TryGetValue(j.Id, out var last) && j.FellDueBetween(last, until))];
    }

    public Task CloseInterruptedRunsAsync(CancellationToken ct = default) =>
        repo.MarkRunningInterruptedAsync(clock.GetCurrentInstant(), ct);

    public Task<int> PruneAsync(CancellationToken ct = default) =>
        repo.DeleteStartedBeforeAsync(clock.GetCurrentInstant() - KeepRunsFor, ct);

    public async Task<CronOverview> GetOverviewAsync(CancellationToken ct = default)
    {
        var now = clock.GetCurrentInstant();
        var latest = (await repo.GetLatestPerJobAsync(ct)).ToDictionary(r => r.JobId, StringComparer.Ordinal);
        return new CronOverview(
            [.. jobs.All.Select(j => ToRow(j, latest.GetValueOrDefault(j.Id), now))],
            runner.SchedulerEnabled);
    }

    public async Task<CronJobRuns?> GetJobRunsAsync(string jobId, CancellationToken ct = default)
    {
        if (jobs.Find(jobId) is not { } job)
            return null;
        var runs = await repo.GetRunsAsync(jobId, RunsShown, ct);
        return new CronJobRuns(
            ToRow(job, runs.Count > 0 ? runs[0] : null, clock.GetCurrentInstant()),
            [.. runs.Select(ToRunRow)]);
    }

    public async Task<IReadOnlyDictionary<string, IReadOnlyList<CronRunRow>>> GetFailedRunsAsync(
        Duration within, CancellationToken ct = default)
    {
        var failed = await repo.GetFailedSinceAsync(clock.GetCurrentInstant() - within, ct);
        return failed.GroupBy(r => r.JobId, StringComparer.Ordinal).ToDictionary(
            g => g.Key,
            IReadOnlyList<CronRunRow> (g) => [.. g.OrderByDescending(r => r.StartedAt).Select(ToRunRow)],
            StringComparer.Ordinal);
    }

    private CronJobRow ToRow(CronJob job, CronRun? last, Instant now) => new(
        job.Id, job.Section, job.Cron, job.State, job.Problem,
        job.State == CronJobState.Scheduled && runner.SchedulerEnabled ? job.NextAfter(now) : null,
        runner.IsRunning(job.Id),
        job.IsRecurring,
        last is null ? null : ToRunRow(last),
        job.Description,
        job.Timing(now, orgTimeZone.Zone));

    private static CronRunRow ToRunRow(CronRun run) => new(
        run.StartedAt, run.FinishedAt is { } end ? end - run.StartedAt : null, run.Trigger, run.Result, run.ErrorType);
}
