using Humans.Agent.Models;
using Humans.LLMs.Contracts;

namespace Humans.Agent.Services;

internal interface IAgentPromptAssembler
{
    string BuildSystemPrompt(string preloadCorpus);
    string BuildUserContextTail(AgentUserContext snapshot);
    IReadOnlyList<LLMToolDefinition> BuildToolDefinitions();
}
