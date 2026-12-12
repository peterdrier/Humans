using System.ComponentModel;
using Humans.Agent.Contracts;
using Humans.Base.Authorization;
using Humans.Base.Extensions;
using Humans.Users.Contracts;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Server;

namespace Humans.Agent.Mcp;

/// <summary>
/// What <c>/Agent/Admin</c> lets Board and Admin read: every member's conversations with the help assistant. Read
/// only. Burner names only, no user ids or emails.
/// </summary>
[McpServerToolType]
[Authorize(Policy = PolicyNames.BoardOrAdmin)]
internal sealed class AgentConversationsTool(IAgentTranscriptRead agent, IUserService users)
{
    private const int MaxItems = 200;
    private const int PreviewLength = 200;

    [McpServerTool(Name = "agent_conversations", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Members' conversations with the help assistant, latest first, each with the start of its last question.")]
    public async Task<IReadOnlyList<AgentConversationRow>> ListAsync(
        [Description("Rows to return, 1 to 200. Default 50.")] int limit = 50,
        [Description("Rows to pass over, for the next page.")] int skip = 0,
        CancellationToken ct = default)
    {
        var rows = await agent.ListConversationsWithMessagesAsync(
            unansweredOnly: false, handoffsOnly: false, userId: null, Math.Clamp(limit, 1, MaxItems), Math.Max(skip, 0), ct);
        var names = await users.GetUserInfosAsync(rows.Select(r => r.UserId).Distinct(), ct);

        return [.. rows.Select(r => new AgentConversationRow(
            r.Id, names.GetValueOrDefault(r.UserId)?.BurnerName, r.Locale, r.StartedAt.ToIso8601(),
            r.LastMessageAt.ToIso8601(), r.MessageCount, r.HandoffCount,
            r.Messages.Where(m => m.Role == AgentRole.User && m.Content.Length > 0).MaxBy(m => m.CreatedAt)
                ?.Content.Truncate(PreviewLength)))];
    }

    [McpServerTool(Name = "agent_conversation", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("One conversation with the help assistant: every message in order, with the documents each reply fetched.")]
    public async Task<AgentConversationView?> GetAsync(
        [Description("The conversation id.")] Guid id,
        CancellationToken ct = default)
    {
        if (await agent.GetConversationForAdminAsync(id, ct) is not { } found)
            return null;
        var names = await users.GetUserInfosAsync([found.UserId], ct);

        return new AgentConversationView(
            found.Id, names.GetValueOrDefault(found.UserId)?.BurnerName, found.Locale, found.StartedAt.ToIso8601(),
            [.. found.Messages.OrderBy(m => m.CreatedAt).Select(m => new AgentConversationMessage(
                m.CreatedAt.ToIso8601(), m.Role.ToString(), m.Content, m.Outcome, m.FetchedDocs))]);
    }
}

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal sealed record AgentConversationRow(
    Guid Id, string? Who, string Locale, string Started, string Last, int Messages, int Handoffs, string? Question);

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal sealed record AgentConversationView(
    Guid Id, string? Who, string Locale, string Started, IReadOnlyList<AgentConversationMessage> Messages);

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal sealed record AgentConversationMessage(string At, string Role, string Text, string? Outcome, string[] Docs);
