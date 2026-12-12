using System.Runtime.CompilerServices;
using Humans.Audit.Contracts;
using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Base.Interfaces;
using Humans.LLMs.Contracts;
using Humans.LLMs.Data;
using Humans.LLMs.Domain;
using Humans.LLMs.Models;
using Humans.LLMs.Services.Anthropic;
using Humans.Settings.Contracts;
using Humans.Users.Contracts;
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
    ICurrentUserContext caller,
    IUserService users,
    ISystemRoleService roles,
    ILogger<LLMsService> logger) : ILLMsService, ILLMsCallLogService
{
    private static readonly Duration Retention = Duration.FromDays(90);
    private static readonly Duration DashboardWindow = Duration.FromDays(30);

    /// <summary>Used until an admin picks a family on <c>/LLMs</c>, and when the saved one is not in the catalog.</summary>
    internal const string FallbackFamily = "sonnet";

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
            Families: LLMModelCatalog.CurrentModels.ToList(),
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
        var stored = await settings.GetValueAsync(SettingKeys.LLMsDefaultModel, ct);
        if (string.IsNullOrEmpty(stored))
            return FallbackDefault(null);

        var storedEffort = await settings.GetValueAsync(SettingKeys.LLMsDefaultEffort, ct);
        var current = LLMModelCatalog.FamilyOf(stored) is { } family ? LLMModelCatalog.FindCurrent(family) : null;
        if (current is null || (!string.IsNullOrEmpty(storedEffort) && !LLMModelCatalog.EffortLevels.Contains(storedEffort)))
            return FallbackDefault(string.IsNullOrEmpty(storedEffort) ? stored : $"{stored} at {storedEffort} effort");

        // A default saved before effort was stored has none: it takes the current model's own default.
        var picked = string.IsNullOrEmpty(storedEffort) ? current.DefaultEffort! : storedEffort;
        return new LLMsDefault(current.Family, picked, current.Id, LLMModelCatalog.NearestEffort(current, picked), null);
    }

    private static LLMsDefault FallbackDefault(string? unusable)
    {
        var current = LLMModelCatalog.FindCurrent(FallbackFamily)!;
        return new LLMsDefault(current.Family, current.DefaultEffort!, current.Id, current.DefaultEffort!, unusable);
    }

    public async Task<bool> SetDefaultAsync(string family, string effort, CancellationToken ct = default)
    {
        var actorUserId = await RequireAdminAsync(ct);
        if (LLMModelCatalog.FindCurrent(family)?.Efforts.Contains(effort, StringComparer.Ordinal) != true)
            return false;
        var previous = await GetDefaultAsync(ct);
        if (previous.Unusable is null
            && string.Equals(previous.Family, family, StringComparison.Ordinal)
            && string.Equals(previous.PickedEffort, effort, StringComparison.Ordinal))
            return true;
        await settings.SetValueAsync(SettingKeys.LLMsDefaultModel, family, ct);
        await settings.SetValueAsync(SettingKeys.LLMsDefaultEffort, effort, ct);
        await auditLog.LogAsync(LLMsAuditActions.LLMsDefaultModelChanged, AuditSubjectType, Guid.Empty,
            $"Default model changed from {previous.Family} at {previous.PickedEffort} effort to {family} at {effort} effort", actorUserId);
        return true;
    }

    private const string AuditSubjectType = "LLMsSettings";

    /// <summary>The signed-in Admin, checked on the survivor of a merged-away cookie.</summary>
    private async Task<Guid> RequireAdminAsync(CancellationToken ct)
    {
        var userId = caller.RequireUserId();
        userId = (await users.GetUserInfoAsync(userId, ct))?.Id ?? userId;
        if (!await roles.IsUserAdminAsync(userId, ct))
            throw new AccessDeniedException("Only an Admin does this.");
        return userId;
    }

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
