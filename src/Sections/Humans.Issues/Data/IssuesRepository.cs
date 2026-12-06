using Humans.Base.Data;
using Humans.Issues.Services;
using Humans.Issues.Domain;
using Humans.Issues.Contracts;
using Microsoft.EntityFrameworkCore;
using NodaTime;

namespace Humans.Issues.Data;

internal sealed class IssuesRepository(IDbContextFactory<IssuesDbContext> factory) : SectionRepository<IssuesDbContext>(factory), IIssuesRepository
{
    public async Task AddIssueAsync(Issue issue, CancellationToken ct = default) =>
        await InsertAsync(issue, ct);

    public async Task<Issue?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        await RunAsync(db => db.Issues
            .AsNoTracking()
            .Include(i => i.Comments)
            .FirstOrDefaultAsync(i => i.Id == id, ct), ct);

    public async Task<IReadOnlyList<Issue>> GetListAsync(
        IssueListFilter f,
        IReadOnlySet<string>? sectionFilter,
        IReadOnlyCollection<Guid>? reporterFallback,
        IReadOnlyCollection<Guid>? reporterFilter,
        IReadOnlyCollection<Guid>? assigneeFilter,
        CancellationToken ct = default)
    {
        await using var db = await CreateDbContextAsync(ct);
        IQueryable<Issue> q = db.Issues.AsNoTracking().Include(i => i.Comments);

        if (f.Statuses is { Length: > 0 }) q = q.Where(i => f.Statuses.Contains(i.Status));
        if (f.Categories is { Length: > 0 }) q = q.Where(i => f.Categories.Contains(i.Category));
        if (f.Sections is { Length: > 0 }) q = q.Where(i => f.Sections.Contains(i.Section));
        if (reporterFilter is not null) q = q.Where(i => reporterFilter.Contains(i.ReporterUserId));
        if (assigneeFilter is not null) q = q.Where(i => i.AssigneeUserId.HasValue && assigneeFilter.Contains(i.AssigneeUserId.Value));
        if (!string.IsNullOrWhiteSpace(f.SearchText))
        {
            // ILike, not Contains: Contains is case-sensitive on Postgres. Escape first so % and _ match literally.
            var term = "%" + EscapeLikePattern(f.SearchText) + "%";
            q = q.Where(i => EF.Functions.ILike(i.Title, term, "\\")
                          || EF.Functions.ILike(i.Description, term, "\\"));
        }

        if (sectionFilter is not null)
        {
            var sectionList = sectionFilter.ToList();
            var fallback = reporterFallback ?? [];
            q = q.Where(i =>
                (i.Section != null && sectionList.Contains(i.Section)) ||
                fallback.Contains(i.ReporterUserId));
        }

        return await q
            .OrderByDescending(i => i.UpdatedAt) // arch:db-sort-ok top-N selector
            .Take(f.Limit)
            .ToListAsync(ct);
    }

    private static string EscapeLikePattern(string value)
        => value
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);

    public async Task SaveTrackedIssueAsync(Issue issue, CancellationToken ct = default)
    {
        await using var db = await CreateDbContextAsync(ct);
        db.Attach(issue);
        db.Entry(issue).State = EntityState.Modified;
        await db.SaveChangesAsync(ct);
    }

    public async Task AddCommentAsync(IssueComment comment, Issue issue, CancellationToken ct = default)
    {
        await using var db = await CreateDbContextAsync(ct);
        // The comment insert and the caller's issue mutation must commit in one SaveChanges.
        db.Attach(issue);
        db.Entry(issue).State = EntityState.Modified;
        db.IssueComments.Add(comment);
        await db.SaveChangesAsync(ct);
    }

    public async Task<int> CountActionableAsync(
        IReadOnlySet<string>? sectionFilter,
        IReadOnlyCollection<Guid>? viewerFallback,
        CancellationToken ct = default)
    {
        await using var db = await CreateDbContextAsync(ct);
        IQueryable<Issue> q = db.Issues.AsNoTracking()
            .Where(i => i.Status == IssueStatus.Open || i.Status == IssueStatus.Triage);

        if (sectionFilter is not null)
        {
            var sectionList = sectionFilter.ToList();
            var fallback = viewerFallback ?? [];
            q = q.Where(i =>
                (i.Section != null && sectionList.Contains(i.Section)) ||
                fallback.Contains(i.ReporterUserId));
        }

        return await q.CountAsync(ct);
    }

    public async Task<IReadOnlyList<DistinctReporterRow>> GetReporterCountsAsync(CancellationToken ct = default)
    {
        await using var db = await CreateDbContextAsync(ct);
        var rows = await db.Issues.AsNoTracking()
            .GroupBy(i => i.ReporterUserId)
            .Select(g => new { UserId = g.Key, Count = g.Count() })
            .ToListAsync(ct);

        // DisplayName left blank — the service stitches it.
        return rows.Select(r => new DistinctReporterRow(r.UserId, string.Empty, r.Count)).ToList();
    }

    public async Task<IReadOnlyList<Issue>> GetForUserExportAsync(Guid userId, CancellationToken ct = default) =>
        await RunAsync(db => db.Issues
            .AsNoTracking()
            .Include(i => i.Comments)
            .Where(i => i.ReporterUserId == userId || i.Comments.Any(c => c.SenderUserId == userId))
            .ToListAsync(ct), ct);

    public async Task<int> ReassignToUserAsync(Guid sourceUserId, Guid targetUserId, CancellationToken ct = default)
    {
        await using var db = await CreateDbContextAsync(ct);

        foreach (var issue in await db.Issues
                     .Where(i => i.ReporterUserId == sourceUserId || i.AssigneeUserId == sourceUserId)
                     .ToListAsync(ct))
        {
            if (issue.ReporterUserId == sourceUserId)
                db.Entry(issue).Property(nameof(Issue.ReporterUserId)).CurrentValue = targetUserId;
            if (issue.AssigneeUserId == sourceUserId) issue.AssigneeUserId = targetUserId;
        }

        foreach (var comment in await db.IssueComments.Where(c => c.SenderUserId == sourceUserId).ToListAsync(ct))
            db.Entry(comment).Property(nameof(IssueComment.SenderUserId)).CurrentValue = targetUserId;

        return await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyDictionary<Guid, int>> CountRowsForUsersAsync(
        IReadOnlyCollection<Guid> userIds, CancellationToken ct = default)
    {
        await using var db = await CreateDbContextAsync(ct);
        var issueIds = await db.Issues.AsNoTracking()
            .Where(i => userIds.Contains(i.ReporterUserId)
                        || (i.AssigneeUserId != null && userIds.Contains(i.AssigneeUserId.Value)))
            .Select(i => new { i.ReporterUserId, i.AssigneeUserId })
            .ToListAsync(ct);
        var senderIds = await db.IssueComments.AsNoTracking()
            .Where(c => c.SenderUserId != null && userIds.Contains(c.SenderUserId.Value))
            .Select(c => c.SenderUserId!.Value)
            .ToListAsync(ct);
        return issueIds
            .SelectMany(i => new[] { i.ReporterUserId, i.AssigneeUserId ?? Guid.Empty })
            .Concat(senderIds)
            .Where(userIds.Contains)
            .GroupBy(id => id)
            .ToDictionary(g => g.Key, g => g.Count());
    }

    public async Task EraseForUserAsync(Guid userId, CancellationToken ct = default)
    {
        await using var db = await CreateDbContextAsync(ct);

        // Own issues go entirely — comments cascade off the issue FK.
        var ownIssues = await db.Issues
            .Where(i => i.ReporterUserId == userId)
            .ToListAsync(ct);
        db.Issues.RemoveRange(ownIssues);

        var ownIssueIds = ownIssues.Select(i => i.Id).ToHashSet();

        // Comments on other people's issues are that issue's content — detach the author.
        var comments = await db.IssueComments
            .Where(c => c.SenderUserId == userId)
            .ToListAsync(ct);
        foreach (var comment in comments.Where(c => !ownIssueIds.Contains(c.IssueId)))
        {
            db.Entry(comment).Property(nameof(IssueComment.SenderUserId)).CurrentValue = null;
        }

        var triaged = await db.Issues
            .Where(i => i.AssigneeUserId == userId || i.ResolvedByUserId == userId)
            .ToListAsync(ct);
        foreach (var issue in triaged.Where(i => !ownIssueIds.Contains(i.Id)))
        {
            if (issue.AssigneeUserId == userId) issue.AssigneeUserId = null;
            if (issue.ResolvedByUserId == userId) issue.ResolvedByUserId = null;
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<Issue>> GetExpiredTerminalAsync(
        Instant cutoff, CancellationToken ct = default) =>
        await RunAsync(db => db.Issues
            .AsNoTracking()
            .Where(i => i.ResolvedAt != null && i.ResolvedAt <= cutoff)
            .ToListAsync(ct), ct);

    public async Task<int> DeleteByIdsAsync(
        IReadOnlyCollection<Guid> ids, CancellationToken ct = default)
    {
        if (ids.Count == 0) return 0;

        // Load-then-RemoveRange rather than ExecuteDeleteAsync, which the EF InMemory test provider does not support.
        await using var db = await CreateDbContextAsync(ct);
        var toDelete = await db.Issues
            .Where(i => ids.Contains(i.Id))
            .ToListAsync(ct);

        if (toDelete.Count == 0) return 0;

        db.Issues.RemoveRange(toDelete);
        await db.SaveChangesAsync(ct);
        return toDelete.Count;
    }
}
