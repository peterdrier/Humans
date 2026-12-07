using Humans.LLMs.Domain;
using Humans.LLMs.Services;
using NodaTime;

namespace Humans.LLMs.Models;

/// <summary>The last 30 days of model calls, for <c>/LLMs</c>, and the default model and effort with the catalog to pick from.</summary>
internal sealed record LLMsDashboard(
    bool KeyConfigured,
    LLMsDefault Default,
    IReadOnlyList<LLMModelRow> Choices,
    bool OutOfCredit,
    IReadOnlyList<LLMsCallerRow> Callers,
    IReadOnlyList<LLMsDayRow> Days,
    IReadOnlyList<LLMsCallRow> Problems);

/// <summary>
/// The model and effort calls use when they name none. <c>Unusable</c> is the saved choice that is no longer in the
/// catalog, when there is one: calls then use the fallback model.
/// </summary>
internal sealed record LLMsDefault(string Model, string Effort, string? Unusable);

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
    Instant StartedAt, string Caller, string Model, LLMCallOutcome Outcome, string? Error);
