using Humans.LLMs.Domain;
using NodaTime;

namespace Humans.LLMs.Models;

/// <summary>The last 30 days of model calls, for <c>/LLMs</c>, and the default model with the models the key can call.</summary>
internal sealed record LLMsDashboard(
    bool KeyConfigured,
    string DefaultModel,
    IReadOnlyList<string> Models,
    bool OutOfCredit,
    LLMsCallRow? LatestCall,
    IReadOnlyList<LLMsCallerRow> Callers,
    IReadOnlyList<LLMsDayRow> Days,
    IReadOnlyList<LLMsCallRow> Problems);

/// <summary>One caller on one model over the dashboard window. Input is uncached input plus cache writes.</summary>
internal sealed record LLMsCallerRow(
    string Caller,
    string Model,
    int Calls,
    int CallsToday,
    long InputTokens,
    long CacheReadTokens,
    long OutputTokens,
    int Problems,
    Instant LastCallAt);

/// <summary>All calls on one day, in org time.</summary>
internal sealed record LLMsDayRow(LocalDate Date, int Calls, long InputTokens, long OutputTokens);

internal sealed record LLMsCallRow(
    Instant StartedAt, string Caller, string Model, LLMCallOutcome Outcome, string? Error, int DurationMs);
