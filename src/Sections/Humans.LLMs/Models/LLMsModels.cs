using Humans.LLMs.Domain;
using Humans.LLMs.Services;
using NodaTime;

namespace Humans.LLMs.Models;

/// <summary>The last 30 days of model calls, for <c>/LLMs</c>, and the default model and effort with the families to pick from.</summary>
internal sealed record LLMsDashboard(
    bool KeyConfigured,
    LLMsDefault Default,
    IReadOnlyList<LLMModelRow> Families,
    bool OutOfCredit,
    IReadOnlyList<LLMsCallerRow> Callers,
    IReadOnlyList<LLMsDayRow> Days,
    IReadOnlyList<LLMsCallRow> Problems);

/// <summary>
/// What calls that name no model use: the saved <c>Family</c> and <c>PickedEffort</c>, resolved to the family's current
/// <c>Model</c> and the <c>Effort</c> that model accepts nearest the pick. <c>Unusable</c> is the saved choice that
/// names no family or effort in the catalog, when there is one: calls then use the fallback family.
/// </summary>
internal sealed record LLMsDefault(string Family, string PickedEffort, string Model, string Effort, string? Unusable)
{
    public bool Clamped => !string.Equals(PickedEffort, Effort, StringComparison.Ordinal);
}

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
