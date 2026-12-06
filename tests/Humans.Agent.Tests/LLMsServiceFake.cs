using System.Runtime.CompilerServices;
using System.Text.Json;
using Humans.LLMs.Contracts;

namespace Humans.Agent.Tests;

internal sealed class LLMsServiceFake : ILLMsService
{
    private readonly Queue<IReadOnlyList<LLMStreamEvent>> _scripted = new();

    public string DefaultModel { get; set; } = "claude-sonnet-4-6";

    public LLMRequest? LastRequest { get; private set; }

    /// <summary>Value returned by <see cref="CountTokensAsync"/>; set <see cref="CountTokensFailure"/> to simulate a failure.</summary>
    public int CountTokensResult { get; set; } = 1234;
    public Exception? CountTokensFailure { get; set; }

    public void EnqueueTurn(params LLMStreamEvent[] tokens) => _scripted.Enqueue(tokens);

    public Task<int> CountTokensAsync(string? model, string text, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return CountTokensFailure is { } failure
            ? throw failure
            : Task.FromResult(CountTokensResult);
    }

    public Task<IReadOnlyList<LLMModelInfo>> ListModelsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<LLMModelInfo>>([]);

    public async IAsyncEnumerable<LLMStreamEvent> StreamAsync(
        LLMRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        LastRequest = request;
        RejectUnmappableToolCalls(request);
        if (_scripted.Count == 0)
            throw new InvalidOperationException("LLMsServiceFake has no scripted turn left.");
        foreach (var token in _scripted.Dequeue())
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return token with
            {
                Final = token.Final is { } final ? final with { Model = request.Model ?? DefaultModel } : null,
                Usage = token.Usage is { } usage ? usage with { Model = request.Model ?? DefaultModel } : null
            };
            await Task.Yield();
        }
    }

    /// <summary>
    /// Mirrors the one way the real client can reject a request the fake would
    /// otherwise wave through: the LLMs section's Anthropic client deserializes every
    /// replayed <c>tool_use</c> block's arguments into
    /// <c>Dictionary&lt;string, JsonElement&gt;</c>, so a malformed or non-object
    /// payload throws while the request is being built.
    /// </summary>
    /// <remarks>
    /// Without this, a test can replay a truncated tool call (as a max_tokens cutoff
    /// produces) and pass green while the same path
    /// would throw in production. Keep the fake's contract as strict as the client's.
    /// </remarks>
    private static void RejectUnmappableToolCalls(LLMRequest request)
    {
        var replayed = request.Messages.SelectMany(m => m.AssistantContent is { } content
            ? content.OfType<LLMToolUseBlock>().Select(b => b.Call)
            : m.ToolCalls ?? []);
        foreach (var call in replayed)
        {
            var input = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(call.JsonArguments);
            if (input is null)
                throw new JsonException(
                    $"Tool call '{call.Name}' has null arguments; the real client cannot map it.");
        }
    }
}
