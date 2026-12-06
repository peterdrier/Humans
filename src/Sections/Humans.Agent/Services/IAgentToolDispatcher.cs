using Humans.LLMs.Contracts;

namespace Humans.Agent.Services;

internal interface IAgentToolDispatcher
{
    Task<LLMToolResult> DispatchAsync(
        LLMToolCall call,
        Guid userId,
        CancellationToken cancellationToken);
}
