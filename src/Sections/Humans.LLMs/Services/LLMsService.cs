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

    /// <summary>Used until an admin picks a model on <c>/LLMs</c>.</summary>
    internal const string FallbackModel = "claude-sonnet-5-5";

    public async IAsyncEnumerable<LLMStreamEvent> StreamAsync(
        LLMRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (request.Model is null)
            request = request with { Model = await GetDefaultModelAsync(cancellationToken) };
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
        await client.CountTokensAsync(model ?? await GetDefaultModelAsync(cancellationToken), text, cancellationToken);

    public Task<IReadOnlyList<LLMModelInfo>> ListModelsAsync(CancellationToken cancellationToken = default) =>
        client.ListModelsAsync(cancellationToken);

    public async Task<LLMsDashboard> GetDashboardAsync(CancellationToken ct = default)
    {
        var now = clock.GetCurrentInstant();
        var calls = await repo.GetSinceAsync(now - DashboardWindow, ct);
        var latest = await repo.GetLatestAsync(ct: ct);
        var defaultModel = await GetDefaultModelAsync(ct);
        var keyConfigured = !string.IsNullOrWhiteSpace(options.Value.ApiKey);
        var models = keyConfigured ? await ListModelIdsAsync(ct) : [];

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
            DefaultModel: defaultModel,
            Models: models,
            OutOfCredit: await IsOutOfCreditAsync(ct),
            LatestCall: latest is null ? null : ToRow(latest),
            Callers: callers,
            Days: days,
            Problems: problems);
    }

    /// <summary>Only a call the model answered clears the flag: an interrupted or otherwise failed call says nothing about credit.</summary>
    public async Task<bool> IsOutOfCreditAsync(CancellationToken ct = default) =>
        (await repo.GetLatestAsync(CreditOutcomes, ct))?.Outcome == LLMCallOutcome.OutOfCredit;

    private static readonly LLMCallOutcome[] CreditOutcomes =
        [LLMCallOutcome.Succeeded, LLMCallOutcome.Refused, LLMCallOutcome.OutOfCredit];

    public async Task<string> GetDefaultModelAsync(CancellationToken ct = default) =>
        await settings.GetValueAsync(SettingKeys.LLMsDefaultModel, ct) is { Length: > 0 } model ? model : FallbackModel;

    public async Task SetDefaultModelAsync(string model, Guid actorUserId, CancellationToken ct = default)
    {
        var previous = await GetDefaultModelAsync(ct);
        var trimmed = model.Trim();
        if (trimmed.Length == 0 || string.Equals(trimmed, previous, StringComparison.Ordinal))
            return;
        await settings.SetValueAsync(SettingKeys.LLMsDefaultModel, trimmed, ct);
        await auditLog.LogAsync(LLMsAuditActions.LLMsDefaultModelChanged, AuditSubjectType, Guid.Empty,
            $"Default model changed from {previous} to {trimmed}", actorUserId);
    }

    private async Task<IReadOnlyList<string>> ListModelIdsAsync(CancellationToken ct)
    {
        try
        {
            return (await client.ListModelsAsync(ct)).Select(m => m.Id).ToList();
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // The picker falls back to typing a model id; the page itself must still render.
            logger.LogWarning(ex, "Could not list Anthropic models for /LLMs");
            return [];
        }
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
        new(c.StartedAt, c.Caller, c.Model, c.Outcome, c.Error, c.DurationMs);
}
