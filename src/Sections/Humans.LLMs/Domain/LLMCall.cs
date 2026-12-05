using NodaTime;

namespace Humans.LLMs.Domain;

/// <summary>One model call: who made it, on which model, what it cost in tokens and how it ended. Never the prompt.</summary>
internal sealed class LLMCall
{
    public Guid Id { get; init; }

    public string Caller { get; init; } = "";

    public string Model { get; init; } = "";

    public Instant StartedAt { get; init; }

    public int DurationMs { get; init; }

    public int InputTokens { get; init; }

    public int OutputTokens { get; init; }

    public int CacheReadTokens { get; init; }

    public int CacheCreationTokens { get; init; }

    public LLMCallOutcome Outcome { get; init; }

    /// <summary>The provider's error type or the exception's type name: never a message, which can quote the prompt.</summary>
    public string? Error { get; init; }
}

internal enum LLMCallOutcome
{
    Succeeded,

    /// <summary>The model declined to answer (stop reason <c>refusal</c>).</summary>
    Refused,

    /// <summary>The provider refused the call for billing: no credit left.</summary>
    OutOfCredit,

    Failed,

    /// <summary>The caller stopped reading before the response ended, e.g. a closed browser.</summary>
    Interrupted,
}
