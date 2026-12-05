namespace Humans.Agent.Models;

/// <summary>One chunk of a streamed agent turn: a text delta, a handoff, or the finalizer. These are mutually
/// exclusive.</summary>
internal sealed record AgentTurnToken(
    string? TextDelta,
    AgentTurnFinalizer? Finalizer,
    AgentHandoff? Handoff = null);
