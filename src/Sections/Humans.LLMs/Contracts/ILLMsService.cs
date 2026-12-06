using Humans.Base.Interfaces;

namespace Humans.LLMs.Contracts;

/// <summary>
/// The one way a section calls a language model. Every streamed call is logged by caller, model, tokens and outcome
/// (never the prompt), so <c>/LLMs</c> shows who uses the model and when credit runs out.
/// </summary>
public interface ILLMsService : IApplicationService
{
    /// <summary>
    /// Never throws for a provider failure: the stream ends with a <see cref="LLMStreamEvent.Final"/> whose stop
    /// reason is <c>error</c> and a <see cref="LLMStreamEvent.Failure"/> saying why.
    /// </summary>
    IAsyncEnumerable<LLMStreamEvent> StreamAsync(LLMRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Counted as the cached <c>system</c> block, with a few tokens of request framing (≈, not exact). Counts are
    /// model-specific: pass the model the text will be sent to, or null for the default.
    /// </summary>
    Task<int> CountTokensAsync(string? model, string text, CancellationToken cancellationToken = default);

    /// <summary>The models the API key can call, newest first, as the provider reports them.</summary>
    Task<IReadOnlyList<LLMModelInfo>> ListModelsAsync(CancellationToken cancellationToken = default);
}

public sealed record LLMModelInfo(string Id, string DisplayName);
