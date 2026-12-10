using System.ComponentModel;
using Humans.Base.Authorization;
using Humans.Base.Extensions;
using Humans.Base.Interfaces;
using Humans.Cron.Domain;
using Humans.Cron.Models;
using Humans.Cron.Services;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Server;
using NodaTime;

namespace Humans.Cron.Mcp;

/// <summary>
/// What <c>/Cron</c> shows, compact: who may read the page may call these. Read only; Run now stays on the page.
/// Times in <c>when</c> are org time; timestamps are UTC.
/// </summary>
[McpServerToolType]
[Authorize(Policy = PolicyNames.BoardOrAdmin)]
internal sealed class CronTool(ICronService cron, IOrgTimeZone orgTimeZone)
{
    private static readonly Duration FailedWindow = Duration.FromDays(7);

    [McpServerTool(Name = "cron", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Every recurring job: state, when it runs (org time, see zone), last run (UTC), failures in the last 7 days.")]
    public async Task<CronList> ListAsync(CancellationToken ct = default)
    {
        var overview = await cron.GetOverviewAsync(ct);
        var failed = await cron.GetFailedRunsAsync(FailedWindow, ct);
        return new CronList(
            orgTimeZone.Zone.Id,
            overview.SchedulerEnabled,
            [.. overview.Jobs.Select(j => new CronRow(
                j.Id, j.State, j.Cron, When(j.Timing), LastRun(j), j.LastRun?.Result,
                Seconds(j.LastRun?.Took), failed.GetValueOrDefault(j.Id)?.Count ?? 0, j.IsRunning ? true : null,
                j.Problem))]);
    }

    [McpServerTool(Name = "cron_job", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("One job: description, next run (UTC) and its runs, newest first. A failed run names only the error type: its message is in logs (search the job id) until the next restart.")]
    public async Task<CronJobView?> GetAsync(
        [Description("The job id.")] string id,
        [Description("Only failed runs, from the last 90 days.")] bool failedOnly = false,
        [Description("Runs to return, 1 to 100. Default 20.")] int limit = 20,
        CancellationToken ct = default)
    {
        if (await cron.GetJobRunsAsync(id, ct) is not { } found)
            return null;
        var runs = failedOnly
            ? (await cron.GetFailedRunsAsync(CronService.KeepRunsFor, ct)).GetValueOrDefault(id) ?? []
            : found.Runs;
        var job = found.Job;
        return new CronJobView(
            job.Id, job.Section, job.State, job.Problem, job.Cron, When(job.Timing), job.NextRunAt.ToIso8601(),
            job.IsRunning ? true : null, job.Description,
            [.. runs.Take(Math.Clamp(limit, 1, 100)).Select(r => new CronRunEntry(
                r.StartedAt.ToIso8601(), Seconds(r.Took), r.Trigger, r.Result, r.ErrorType))]);
    }

    /// <summary>When Cron has not run it yet, as the page says; Hangfire jobs have no runs here, their state says so.</summary>
    private static string? LastRun(CronJobRow job) =>
        job.LastRun?.StartedAt.ToIso8601() ?? (job.State == CronJobState.Hangfire ? null : "not yet");

    /// <summary>"daily 04:15", "Mon,Thu 06:15", "every 10 minutes", or null when it runs less than weekly.</summary>
    internal static string? When(CronTiming timing) => timing.Cadence switch
    {
        CronCadence.Often => timing.Every?.ToLowerInvariant(),
        CronCadence.Daily => $"daily {timing.Times[0].ToTime()}",
        CronCadence.Weekly => string.Join(' ', timing.Times
            .GroupBy(t => t.ToTime(), StringComparer.Ordinal)
            .Select(g => $"{string.Join(',', g.OrderBy(t => t.DayOfWeek).Select(t => t.DayOfWeek.ToString()[..3]))} {g.Key}")),
        _ => null,
    };

    private static int? Seconds(Duration? took) => took is { } d ? (int)Math.Round(d.TotalSeconds) : null;
}

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal sealed record CronList(string Zone, bool SchedulerOn, IReadOnlyList<CronRow> Jobs);

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal sealed record CronRow(
    string Id, CronJobState State, string Cron, string? When, string? Last, CronRunResult? Result, int? TookSec,
    int Failed7d, bool? Running, string? Problem);

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal sealed record CronJobView(
    string Id, string Section, CronJobState State, string? Problem, string Cron, string? When, string? Next,
    bool? Running, string Description, IReadOnlyList<CronRunEntry> Runs);

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal sealed record CronRunEntry(string At, int? TookSec, CronRunTrigger Trigger, CronRunResult Result, string? Error);
