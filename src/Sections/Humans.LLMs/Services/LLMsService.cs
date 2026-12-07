using System.Runtime.CompilerServices;
using Humans.Audit.Contracts;
using Humans.Base.Interfaces;
using Humans.LLMs.Contracts;
using Humans.LLMs.Data;
using Humans.LLMs.Domain;
using Humans.LLMs.Models;
using Humans.LLMs.Services.Anthropic;
using Humans.Settings.Contracts;
using Microsoft.Extensions.Options;
using NodaTime;

namespace Humans.LLMs.Services;

internal sealed class LLMsService(
    IAnthropicClient client,
    ILLMsRepository repo,
    IOptions<AnthropicOptions> options,
    IClock clock,
    IOrgTimeZone orgTimeZone,
    ISettingsService settings,
    IAuditLogService auditLog,
    ILogger<LLMsService> logger) : ILLMsService, ILLMsCallLogService
{
    private static readonly Duration Retention = Duration.FromDays(90);
    private static readonly Duration DashboardWindow = Duration.FromDays(30);

    /// <summary>Used until an admin picks a model on <c>/LLMs</c>, and when the picked one leaves the catalog.</summary>
    internal const string FallbackModel = "claude-sonnet-5-5";

    public async IAsyncEnumerable<LLMStreamEvent> StreamAsync(
        LLMRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        request = await ResolveAsync(request, cancellationToken);
        var startedAt = clock.GetCurrentInstant();
        LLMUsage? latest = null;
        LLMStreamEvent? final = null;
        try
        {
            await foreach (var chunk in client.StreamAsync(request, cancellationToken))
            {
                var evt = chunk with
                {
                    Final = chunk.Final is { } completed ? completed with { Model = request.Model } : null,
                    Usage = chunk.Usage is { } usage ? usage with { Model = request.Model } : null
                };
                latest = evt.Final ?? evt.Usage ?? latest;
                if (evt.Final is not null)
                    final = evt;
                yield return evt;
            }
        }
        finally
        {
            // Also reached when the caller stops reading early, so an abandoned call is still counted.
            await LogAsync(request, startedAt, latest, final);
        }
    }

    public async Task<int> CountTokensAsync(string? model, string text, CancellationToken cancellationToken = default) =>
        await client.CountTokensAsync(model ?? (await GetDefaultAsync(cancellationToken)).Model, text, cancellationToken);

    public LLMModelPrice GetPrice(string model) => LLMModelCatalog.GetPrice(model);

    /// <summary>
    /// A null model takes the default model and effort. A named model takes the default effort only when it is the
    /// default model (the Agent pins the model it was given across a turn's calls). An effort the model does not
    /// accept is dropped rather than sent.
    /// </summary>
    private async Task<LLMRequest> ResolveAsync(LLMRequest request, CancellationToken ct)
    {
        if (request.Model is null || request.Effort is null)
        {
            var current = await GetDefaultAsync(ct);
            if (request.Model is null || string.Equals(request.Model, current.Model, StringComparison.Ordinal))
                request = request with { Model = current.Model, Effort = request.Effort ?? current.Effort };
        }

        return request.Effort is { } effort && !LLMModelCatalog.IsValidPair(request.Model, effort)
            ? request with { Effort = null }
            : request;
    }

    public async Task<LLMsDashboard> GetDashboardAsync(CancellationToken ct = default)
    {
        var now = clock.GetCurrentInstant();
        var calls = await repo.GetSinceAsync(now - DashboardWindow, ct);
        var current = await GetDefaultAsync(ct);
        var keyConfigured = !string.IsNullOrWhiteSpace(options.Value.ApiKey);

        var callers = calls
            .GroupBy(c => (c.Caller, c.Model))
            .Select(g => new LLMsCallerRow(
                g.Key.Caller,
                g.Key.Model,
                g.Count(),
                g.Count(c => c.StartedAt >= now - Duration.FromDays(1)),
                g.Sum(c => (long)c.InputTokens + c.CacheCreationTokens),
                g.Sum(c => (long)c.CacheReadTokens),
                g.Sum(c => (long)c.OutputTokens),
                g.Count(c => c.Outcome is not LLMCallOutcome.Succeeded),
                g.Max(c => c.StartedAt)))
            .ToList();

        var days = calls
            .GroupBy(c => c.StartedAt.InZone(orgTimeZone.Zone).Date)
            .Select(g => new LLMsDayRow(
                g.Key,
                g.Count(),
                g.Sum(c => (long)c.InputTokens + c.CacheCreationTokens + c.CacheReadTokens),
                g.Sum(c => (long)c.OutputTokens)))
            .ToList();

        var problems = calls
            .Where(c => c.Outcome is not LLMCallOutcome.Succeeded)
            .OrderByDescending(c => c.StartedAt)
            .Take(20)
            .Select(ToRow)
            .ToList();

        return new LLMsDashboard(
            KeyConfigured: keyConfigured,
            Default: current,
            Choices: LLMModelCatalog.Selectable.ToList(),
            OutOfCredit: await IsOutOfCreditAsync(ct),
            Callers: callers,
            Days: days,
            Problems: problems);
    }

    /// <summary>Only a call the model answered clears the flag: an interrupted or otherwise failed call says nothing about credit.</summary>
    public async Task<bool> IsOutOfCreditAsync(CancellationToken ct = default) =>
        (await repo.GetLatestAsync(CreditOutcomes, ct))?.Outcome == LLMCallOutcome.OutOfCredit;

    private static readonly LLMCallOutcome[] CreditOutcomes =
        [LLMCallOutcome.Succeeded, LLMCallOutcome.Refused, LLMCallOutcome.OutOfCredit];

    public async Task<LLMsDefault> GetDefaultAsync(CancellationToken ct = default)
    {
        var model = await settings.GetValueAsync(SettingKeys.LLMsDefaultModel, ct);
        if (string.IsNullOrEmpty(model))
            return FallbackDefault(null);

        // A model saved before effort was stored has none: it takes the model's own default.
        var effort = await settings.GetValueAsync(SettingKeys.LLMsDefaultEffort, ct);
        var row = LLMModelCatalog.FindSelectable(model);
        if (row is null || (!string.IsNullOrEmpty(effort) && !LLMModelCatalog.IsValidPair(model, effort)))
            return FallbackDefault(string.IsNullOrEmpty(effort) ? model : $"{model} at {effort} effort");
        return new LLMsDefault(model, string.IsNullOrEmpty(effort) ? row.DefaultEffort! : effort, null);
    }

    private static LLMsDefault FallbackDefault(string? unusable) =>
        new(FallbackModel, LLMModelCatalog.FindSelectable(FallbackModel)!.DefaultEffort!, unusable);

    public async Task<bool> SetDefaultAsync(string model, string effort, Guid actorUserId, CancellationToken ct = default)
    {
        if (!LLMModelCatalog.IsValidPair(model, effort))
            return false;
        var previous = await GetDefaultAsync(ct);
        if (previous.Unusable is null
            && string.Equals(previous.Model, model, StringComparison.Ordinal)
            && string.Equals(previous.Effort, effort, StringComparison.Ordinal))
            return true;
        await settings.SetValueAsync(SettingKeys.LLMsDefaultModel, model, ct);
        await settings.SetValueAsync(SettingKeys.LLMsDefaultEffort, effort, ct);
        await auditLog.LogAsync(LLMsAuditActions.LLMsDefaultModelChanged, AuditSubjectType, Guid.Empty,
            $"Default model changed from {previous.Model} at {previous.Effort} effort to {model} at {effort} effort", actorUserId);
        return true;
    }

    private const string AuditSubjectType = "LLMsSettings";

    public Task<int> PruneAsync(CancellationToken ct = default) =>
        repo.DeleteStartedBeforeAsync(clock.GetCurrentInstant() - Retention, ct);

    private async Task LogAsync(LLMRequest request, Instant startedAt, LLMUsage? usage, LLMStreamEvent? final)
    {
        var outcome = Outcome(final);
        var call = new LLMCall
        {
            Id = Guid.NewGuid(),
            Caller = request.Caller,
            Model = request.Model ?? "",
            StartedAt = startedAt,
            DurationMs = (int)Math.Min(int.MaxValue, (clock.GetCurrentInstant() - startedAt).TotalMilliseconds),
            InputTokens = usage?.InputTokens ?? 0,
            OutputTokens = usage?.OutputTokens ?? 0,
            CacheReadTokens = usage?.CacheReadTokens ?? 0,
            CacheCreationTokens = usage?.CacheCreationTokens ?? 0,
            Outcome = outcome,
            Error = final?.Failure?.Reason,
        };

        if (outcome == LLMCallOutcome.OutOfCredit)
            logger.LogError("Anthropic refused a {Caller} call for billing: the account is out of credit", request.Caller);

        try
        {
            // The caller may have cancelled; the call still happened and still counts.
            await repo.AddAsync(call, CancellationToken.None);
        }
        catch (Exception ex)
        {
            // A lost log row must not break the caller's response, which has already streamed.
            logger.LogError(ex, "Could not log a {Caller} model call", request.Caller);
        }
    }

    private static LLMCallOutcome Outcome(LLMStreamEvent? final) => final switch
    {
        null => LLMCallOutcome.Interrupted,
        { Failure.OutOfCredit: true } => LLMCallOutcome.OutOfCredit,
        { Failure: not null } => LLMCallOutcome.Failed,
        { Final.StopReason: "refusal" } => LLMCallOutcome.Refused,
        _ => LLMCallOutcome.Succeeded,
    };

    private static LLMsCallRow ToRow(LLMCall c) =>
        new(c.StartedAt, c.Caller, c.Model, c.Outcome, c.Error);
}
