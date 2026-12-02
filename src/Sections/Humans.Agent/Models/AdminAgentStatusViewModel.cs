using Humans.Agent.Services;

namespace Humans.Agent.Models;

internal sealed record AdminAgentStatusViewModel(
    AgentAdminStatusReport Report,
    AgentSettingsDto Settings);
