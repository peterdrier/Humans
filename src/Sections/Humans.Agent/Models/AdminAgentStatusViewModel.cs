using Humans.Agent.Services;

namespace Humans.Agent.Models;

/// <summary>Whether the assistant is switched on.</summary>
internal enum AgentSwitch { Enabled, Disabled }

/// <summary>Whether the settings store has loaded.</summary>
internal enum AgentStoreWarmth { Warm, Cold }

internal sealed record AdminAgentStatusViewModel(
    AgentAdminStatusReport Report,
    AgentSettingsDto Settings);
