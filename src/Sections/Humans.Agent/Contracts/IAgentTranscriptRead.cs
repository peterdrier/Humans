using Humans.Agent.Services;
using Humans.Base.Interfaces;
using NodaTime;

namespace Humans.Agent.Contracts;

public interface IAgentTranscriptRead : IApplicationService
{
    /// <summary>Messages eagerly loaded, so per-conversation aggregates need no N+1 round trips.</summary>
    Task<IReadOnlyList<AgentConversationTranscriptSnapshot>> ListConversationsWithMessagesAsync(
        bool unansweredOnly, bool handoffsOnly, Guid? userId, int take, int skip,
        CancellationToken cancellationToken = default);

    /// <summary>One conversation with messages eagerly loaded, or null.</summary>
    Task<AgentConversationTranscriptSnapshot?> GetConversationForAdminAsync(
        Guid id, CancellationToken cancellationToken = default);
}

public sealed record AgentConversationTranscriptSnapshot(
    Guid Id,
    Guid UserId,
    string Locale,
    Instant StartedAt,
    Instant LastMessageAt,
    int MessageCount,
    IReadOnlyList<AgentMessageSnapshot> Messages)
{
    /// <summary>Turns that recorded an unanswered outcome.</summary>
    public int UnansweredCount => Messages.Count(m => m.Outcome is not null);

    /// <summary>Messages with a legacy Feedback link or a successful handoff invocation.</summary>
    public int HandoffCount => Messages.Count(m => m.IsHandoff);
}

public sealed record AgentMessageSnapshot(
    Guid Id,
    AgentRole Role,
    string Content,
    Instant CreatedAt,
    int PromptTokens,
    int OutputTokens,
    int CachedTokens,
    string Model,
    int DurationMs,
    string[] FetchedDocs,
    string? Outcome,
    Guid? HandedOffToFeedbackId)
{
    /// <summary>
    /// A legacy FeedbackReport link, or a successful <c>handoff</c> recorded in <see cref="FetchedDocs"/>.
    /// Mirrors the <c>handoffsOnly</c> filter in <c>AgentRepository</c>.
    /// </summary>
    public bool IsHandoff =>
        HandedOffToFeedbackId is not null
        || FetchedDocs.Any(AgentToolNames.IsHandoffMarker);
}
