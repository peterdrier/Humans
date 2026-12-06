using Humans.LLMs.Contracts;

namespace Humans.Agent.Models;

/// <summary>
/// Regenerated on demand, never stored: it shows the current corpus, prompt and user snapshot, not what any past turn
/// sent.
/// </summary>
internal sealed record AgentPromptPreview(
    string Model,
    string SystemPrompt,
    string UserContextTail,
    IReadOnlyList<LLMToolDefinition> Tools,
    IReadOnlyList<AgentPromptHistoryTurn> ReplayedHistory,
    int? SystemPromptTokens);

internal sealed record AgentPromptHistoryTurn(string Role, string Text);
