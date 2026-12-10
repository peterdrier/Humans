using System.ComponentModel;
using System.Security.Claims;
using Humans.Base.Extensions;
using Humans.Users.Contracts;
using Humans.Issues.Contracts;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using NodaTime.Text;

namespace Humans.Issues.Mcp;

/// <summary>
/// Issues as the caller's own Issues pages show them. Reach is the service's: it refuses anything outside the
/// caller's queue and their own reports, so these tools hold no check of their own. Burner names only, no emails.
/// </summary>
[McpServerToolType]
[Authorize]
internal sealed class IssuesTool(IIssueTriage issues, IUserService users)
{
    private const int MaxItems = 200;

    [McpServerTool(Name = "issues", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Issues you may see: your own reports, plus your queue if you handle issues. Unfinished only unless a status or includeClosed is given; most recently updated first.")]
    public async Task<IReadOnlyList<IssueRow>> ListAsync(
        RequestContext<CallToolRequestParams> context,
        [Description("Only this status.")] IssueStatus? status = null,
        [Description("Also Resolved, WontFix and Duplicate.")] bool includeClosed = false,
        [Description("Only this area.")] string? section = null,
        [Description("Words in the title or description.")] string? search = null,
        [Description("Rows to return, 1 to 200. Default 20.")] int limit = 20,
        CancellationToken ct = default)
    {
        var filter = new IssueListFilter(
            Statuses: status is { } s ? [s] : includeClosed ? null : [.. Enum.GetValues<IssueStatus>().Where(x => !x.IsTerminal())],
            Sections: section is null ? null : [section],
            SearchText: string.IsNullOrWhiteSpace(search) ? null : search,
            Limit: Math.Clamp(limit, 1, MaxItems));

        var rows = await issues.GetIssueListAsync(filter, Viewer(context), ct);
        return [.. rows.Select(r => new IssueRow(
            r.Id, r.Status, r.Category, r.Section, r.Title, r.ReporterDisplayName, r.AssigneeDisplayName,
            r.CreatedAt.ToIso8601(), r.UpdatedAt.ToIso8601(), r.CommentCount, r.GitHubIssueNumber))];
    }

    [McpServerTool(Name = "issue", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("One issue with its conversation and history. Missing if it is not yours to see.")]
    public async Task<IssueView?> GetAsync(
        RequestContext<CallToolRequestParams> context,
        [Description("The issue id.")] Guid id,
        CancellationToken ct = default)
    {
        var viewer = Viewer(context);
        var issue = await issues.GetIssueByIdAsync(id, viewer, ct);
        if (issue is null) return null;

        var thread = await issues.GetThreadAsync(id, viewer, ct);
        var names = await users.GetUserInfosAsync(
            issue.AssigneeUserId is { } a ? [issue.ReporterUserId, a] : [issue.ReporterUserId], ct);

        return new IssueView(
            issue.Id, issue.Status, issue.Category, issue.Section, issue.Title, issue.Description, issue.PageUrl,
            names.GetValueOrDefault(issue.ReporterUserId)?.BurnerName,
            issue.AssigneeUserId is { } assignee ? names.GetValueOrDefault(assignee)?.BurnerName : null,
            issue.DueDate is { } due ? LocalDatePattern.Iso.Format(due) : null, issue.GitHubIssueNumber,
            issue.CreatedAt.ToIso8601(),
            [.. thread.Select(e => e switch
            {
                IssueCommentEvent c => new ThreadEntry(c.At.ToIso8601(), c.ActorDisplayName, c.ActorIsReporter, c.Content),
                IssueAuditEvent h => new ThreadEntry(h.At.ToIso8601(), h.ActorDisplayName, false, h.Description),
                _ => throw new InvalidOperationException($"Unknown issue thread event {e.GetType().Name}."),
            })]);
    }

    private static IssueViewer Viewer(RequestContext<CallToolRequestParams> context)
    {
        var user = context.User ?? throw new InvalidOperationException("The MCP endpoint let an anonymous call through.");
        var userId = user.GetUserId() ?? throw new InvalidOperationException("The MCP caller has no user id.");
        return new IssueViewer(userId, [.. user.FindAll(ClaimTypes.Role).Select(c => c.Value)]);
    }
}

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal sealed record IssueRow(
    Guid Id, IssueStatus Status, IssueCategory Category, string? Section, string Title, string? Reporter,
    string? Assignee, string Created, string Updated, int Comments, int? GitHub);

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal sealed record IssueView(
    Guid Id, IssueStatus Status, IssueCategory Category, string? Section, string Title, string Description,
    string? Page, string? Reporter, string? Assignee, string? Due, int? GitHub, string Created,
    IReadOnlyList<ThreadEntry> Thread);

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal sealed record ThreadEntry(string At, string? Who, bool FromReporter, string Text);
