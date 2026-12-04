using Humans.LLMs.Contracts;

namespace Humans.LLMs.Services.Anthropic;

/// <summary>The raw provider client. Sections call <see cref="ILLMsService"/>, which logs every call.</summary>
internal interface IAnthropicClient
{
    IAsyncEnumerable<LLMStreamEvent> StreamAsync(LLMRequest request, CancellationToken cancellationToken = default);

    Task<int> CountTokensAsync(string model, string text, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<LLMModelInfo>> ListModelsAsync(CancellationToken cancellationToken = default);
}
