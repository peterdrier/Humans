using Humans.Base.Data;
using Humans.Expenses.Contracts;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using Humans.Expenses.Domain;

namespace Humans.Expenses.Data;

internal sealed class ExpenseRepository(IDbContextFactory<ExpensesDbContext> factory)
    : SectionRepository<ExpensesDbContext>(factory), IExpenseRepository
{
    public async Task<ExpenseReportDto?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        var entity = await ctx.ExpenseReports.AsNoTracking()
            .Include(r => r.Lines).ThenInclude(l => l.Attachment)
            .FirstOrDefaultAsync(r => r.Id == id, ct);
        return entity is null ? null : ExpenseReportMapper.ToDto(entity);
    }

    public async Task<IReadOnlyList<ExpenseReportDto>> GetForSubmitterAsync(
        Guid submitterUserId, CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        var entities = await ctx.ExpenseReports.AsNoTracking()
            .Include(r => r.Lines).ThenInclude(l => l.Attachment)
            .Where(r => r.SubmitterUserId == submitterUserId)
            .ToListAsync(ct);
        return entities.Select(ExpenseReportMapper.ToDto).ToList();
    }

    public async Task<int> ReassignSubmitterAsync(
        Guid sourceUserId, Guid targetUserId, Instant updatedAt, CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        var reports = await ctx.ExpenseReports.Where(r => r.SubmitterUserId == sourceUserId).ToListAsync(ct);
        foreach (var report in reports)
        {
            report.SubmitterUserId = targetUserId;
            report.UpdatedAt = updatedAt;
        }
        await ctx.SaveChangesAsync(ct);
        return reports.Count;
    }

    public async Task<IReadOnlyDictionary<Guid, int>> CountBySubmitterAsync(
        IReadOnlyCollection<Guid> userIds, CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        var submitters = await ctx.ExpenseReports.AsNoTracking()
            .Where(r => userIds.Contains(r.SubmitterUserId))
            .Select(r => r.SubmitterUserId)
            .ToListAsync(ct);
        return submitters.GroupBy(id => id).ToDictionary(g => g.Key, g => g.Count());
    }

    public async Task<IReadOnlyList<ExpenseReportDto>> GetByCategoriesAsync(
        IReadOnlyCollection<Guid> categoryIds,
        ExpenseReportStatus status,
        CancellationToken ct = default)
    {
        if (categoryIds.Count == 0) return [];
        await using var ctx = await CreateDbContextAsync(ct);
        var entities = await ctx.ExpenseReports.AsNoTracking()
            .Include(r => r.Lines).ThenInclude(l => l.Attachment)
            .Where(r => r.Status == status && r.BudgetCategoryId != null && categoryIds.Contains(r.BudgetCategoryId.Value))
            .ToListAsync(ct);
        return entities.Select(ExpenseReportMapper.ToDto).ToList();
    }

    public async Task<IReadOnlyList<ExpenseReportDto>> GetForReviewQueueAsync(
        CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        var entities = await ctx.ExpenseReports.AsNoTracking()
            .Include(r => r.Lines).ThenInclude(l => l.Attachment)
            .Where(r => r.Status != ExpenseReportStatus.Draft
                     && r.Status != ExpenseReportStatus.Withdrawn)
            .ToListAsync(ct);
        return entities.Select(ExpenseReportMapper.ToDto).ToList();
    }

    public async Task<IReadOnlyList<ExpenseReportDto>> GetAllAsync(CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        var entities = await ctx.ExpenseReports.AsNoTracking()
            .Include(r => r.Lines).ThenInclude(l => l.Attachment)
            .ToListAsync(ct);
        return entities.Select(ExpenseReportMapper.ToDto).ToList();
    }

    public async Task<Guid?> GetReportIdByAttachmentIdAsync(
        Guid attachmentId, CancellationToken ct = default) =>
        await RunAsync(ctx => ctx.ExpenseLines.AsNoTracking()
            .Where(l => l.AttachmentId == attachmentId)
            .Select(l => (Guid?)l.ExpenseReportId)
            .FirstOrDefaultAsync(ct), ct);

    public async Task AddDraftAsync(ExpenseReport report, CancellationToken ct = default) =>
        await InsertAsync(report, ct);

    public async Task UpdateDraftAsync(ExpenseReport report, CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        var tracked = await ctx.ExpenseReports
            .FirstOrDefaultAsync(r => r.Id == report.Id, ct);
        // Which statuses may be edited is the service's call and differs by actor (a finance admin reaches past
        // Draft); re-deciding it here would silently no-op that.
        if (tracked is null) return;
        tracked.HoldedAccountNumber = report.HoldedAccountNumber;
        tracked.HoldedAccountId = report.HoldedAccountId;
        tracked.BudgetCategoryId = report.BudgetCategoryId;
        tracked.BudgetYearId = report.BudgetYearId;
        tracked.PreapprovalGrantId = report.PreapprovalGrantId;
        tracked.Note = report.Note;
        tracked.UpdatedAt = report.UpdatedAt;
        await ctx.SaveChangesAsync(ct);
    }

    public async Task<bool> AddLineAsync(
        Guid reportId, ExpenseLine line, CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        var report = await ctx.ExpenseReports
            .FirstOrDefaultAsync(r => r.Id == reportId, ct);
        if (report is null) return false;
        line.ExpenseReportId = reportId;
        var sortOrders = await ctx.ExpenseLines
            .Where(l => l.ExpenseReportId == reportId)
            .Select(l => l.SortOrder)
            .ToListAsync(ct);
        line.SortOrder = sortOrders.DefaultIfEmpty(-1).Max() + 1;
        // Proof rows back an invoice line for review only — they never count toward the total.
        if (line.ParentLineId is null) report.Total += line.Amount;
        ctx.ExpenseLines.Add(line);
        await ctx.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> UpdateLineAsync(
        Guid reportId, ExpenseLine line, CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        var report = await ctx.ExpenseReports
            .FirstOrDefaultAsync(r => r.Id == reportId, ct);
        var tracked = await ctx.ExpenseLines
            .FirstOrDefaultAsync(l => l.Id == line.Id && l.ExpenseReportId == reportId, ct);
        if (report is null || tracked is null) return false;
        // A declined line is already out of the total; its new amount counts only once it is accepted.
        if (tracked.ParentLineId is null && !tracked.Declined)
            report.Total = report.Total - tracked.Amount + line.Amount;
        tracked.Description = line.Description;
        tracked.Amount = line.Amount;
        await ctx.SaveChangesAsync(ct);
        return true;
    }

    public async Task<IReadOnlyList<ExpenseAttachment>?> RemoveLineAsync(
        Guid reportId, Guid lineId, CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        var report = await ctx.ExpenseReports
            .FirstOrDefaultAsync(r => r.Id == reportId, ct);
        var tracked = await ctx.ExpenseLines
            .FirstOrDefaultAsync(l => l.Id == lineId && l.ExpenseReportId == reportId, ct);
        if (report is null || tracked is null) return null;

        // An invoice line takes its proof rows with it, all in one SaveChanges (EF deletes dependents first).
        var proofs = await ctx.ExpenseLines
            .Where(l => l.ParentLineId == lineId)
            .ToListAsync(ct);
        var attachmentIds = proofs.Append(tracked)
            .Where(l => l.AttachmentId is not null)
            .Select(l => l.AttachmentId!.Value)
            .ToList();
        var attachments = await ctx.ExpenseAttachments
            .Where(a => attachmentIds.Contains(a.Id))
            .ToListAsync(ct);

        ctx.ExpenseLines.RemoveRange(proofs);
        ctx.ExpenseLines.Remove(tracked);
        ctx.ExpenseAttachments.RemoveRange(attachments);
        // Proof rows never counted toward the total, and a declined line is already out of it.
        if (tracked.ParentLineId is null && !tracked.Declined)
            report.Total = report.Total - tracked.Amount;
        await ctx.SaveChangesAsync(ct);
        return attachments;
    }

    public async Task<(bool Found, ExpenseAttachment? Replaced)> ReplaceLineAttachmentAsync(
        Guid reportId, Guid lineId, ExpenseAttachment? attachment, CancellationToken ct = default,
        (Instant UpdatedAt, string? Reason, Guid? ByUserId, Instant? At)? declineState = null)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        var line = await ctx.ExpenseLines.Include(l => l.Attachment)
            .SingleOrDefaultAsync(l => l.Id == lineId && l.ExpenseReportId == reportId, ct);
        if (line is null) return (false, null);
        var attachmentChanged = line.AttachmentId != attachment?.Id;
        if (!attachmentChanged && declineState is null) return (true, null);

        var replaced = attachmentChanged ? line.Attachment : null;
        if (attachmentChanged)
        {
            ExpenseAttachment? replacement = null;
            if (attachment is not null)
            {
                replacement = await ctx.ExpenseAttachments.FindAsync([attachment.Id], ct);
                if (replacement is null)
                {
                    replacement = attachment;
                    ctx.ExpenseAttachments.Add(replacement);
                }
            }
            line.Attachment = replacement;
            line.AttachmentId = replacement?.Id;
            if (replaced is not null)
                ctx.ExpenseAttachments.Remove(replaced);
        }
        if (declineState is { } state)
        {
            var report = await ctx.ExpenseReports.SingleAsync(r => r.Id == reportId, ct);
            ApplyDecline(report, line, state.Reason, state.ByUserId, state.At, state.UpdatedAt);
        }
        await ctx.SaveChangesAsync(ct);
        return (true, replaced);
    }

    public async Task<bool> SetLineDeclinedAsync(
        Guid reportId, Guid lineId, bool declined, string? reason, Guid? byUserId,
        Instant now, CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        var report = await ctx.ExpenseReports
            .FirstOrDefaultAsync(r => r.Id == reportId, ct);
        var line = await ctx.ExpenseLines
            .FirstOrDefaultAsync(l => l.Id == lineId && l.ExpenseReportId == reportId, ct);
        if (report is null || line is null) return false;
        if (line.Declined == declined) return true;

        ApplyDecline(report, line, declined ? reason : null, declined ? byUserId : null,
            declined ? now : null, now);
        await ctx.SaveChangesAsync(ct);
        return true;
    }

    private static void ApplyDecline(
        ExpenseReport report, ExpenseLine line, string? reason, Guid? byUserId, Instant? at, Instant updatedAt)
    {
        // Proof rows never count toward the total, so only a top-level line moves it.
        if (line.ParentLineId is null && line.Declined != (at is not null))
            report.Total += at is not null ? -line.Amount : line.Amount;
        line.DeclinedReason = reason;
        line.DeclinedByUserId = byUserId;
        line.DeclinedAt = at;
        report.UpdatedAt = updatedAt;
    }

    public async Task<ExpenseAttachment?> RemoveLineAttachmentAsync(Guid reportId, Guid lineId, CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        var line = await ctx.ExpenseLines.Include(l => l.Attachment)
            .SingleOrDefaultAsync(l => l.Id == lineId && l.ExpenseReportId == reportId, ct);
        if (line?.Attachment is not { } attachment) return null;

        line.AttachmentId = null;
        line.Attachment = null;
        ctx.ExpenseAttachments.Remove(attachment);
        await ctx.SaveChangesAsync(ct);
        return attachment;
    }

    public async Task<bool> UpdatePayeeIbanAsync(
        Guid reportId, string payeeIban, Instant updatedAt, CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        var r = await ctx.ExpenseReports
            .FirstOrDefaultAsync(x => x.Id == reportId, ct);
        if (r is null) return false;
        r.PayeeIban = payeeIban;
        r.UpdatedAt = updatedAt;
        await ctx.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> SubmitAsync(
        Guid reportId, string payeeName, string payeeIban,
        Instant submittedAt, ExpenseBooking? grantStamp = null, decimal? grantMaxAmount = null,
        CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        var r = await ctx.ExpenseReports
            .FirstOrDefaultAsync(x => x.Id == reportId, ct);
        if (r is null || r.Status != ExpenseReportStatus.Draft) return false;
        if (grantStamp is { } stamp)
        {
            // What the grant says now is what the report carries from here.
            r.HoldedAccountNumber = stamp.HoldedAccountNumber;
            r.HoldedAccountId = stamp.HoldedAccountId;
            r.BudgetCategoryId = stamp.BudgetCategoryId;
            r.BudgetYearId = stamp.BudgetYearId;
            r.MaxAmount = grantMaxAmount;
        }
        r.Status = ExpenseReportStatus.Submitted;
        r.PayeeName = payeeName;
        r.PayeeIban = payeeIban;
        r.SubmittedAt = submittedAt;
        r.UpdatedAt = submittedAt;
        r.LastRejectionReason = null;
        r.LastRejectedByUserId = null;
        r.LastRejectedAt = null;
        await ctx.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> WithdrawAsync(
        Guid reportId, Instant updatedAt, CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        var r = await ctx.ExpenseReports
            .FirstOrDefaultAsync(x => x.Id == reportId, ct);
        if (r is null) return false;
        // Withdraw is valid only from Submitted or CoordinatorEndorsed: Approved has already queued its Holded push.
        if (r.Status is not (ExpenseReportStatus.Submitted
                             or ExpenseReportStatus.CoordinatorEndorsed)) return false;
        r.Status = ExpenseReportStatus.Withdrawn;
        r.UpdatedAt = updatedAt;
        await ctx.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> CoordinatorEndorseAsync(
        Guid reportId, Guid actorUserId, decimal? maxAmount,
        Instant endorsedAt, CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        var r = await ctx.ExpenseReports
            .FirstOrDefaultAsync(x => x.Id == reportId, ct);
        if (r is null || r.Status != ExpenseReportStatus.Submitted) return false;
        // Blank field = null = no cap; the input is prefilled with the current cap.
        r.MaxAmount = maxAmount;
        r.Status = ExpenseReportStatus.CoordinatorEndorsed;
        r.CoordinatorEndorsedByUserId = actorUserId;
        r.CoordinatorEndorsedAt = endorsedAt;
        r.UpdatedAt = endorsedAt;
        await ctx.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> CoordinatorRejectAsync(
        Guid reportId, Guid actorUserId, string reason,
        Instant rejectedAt, CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        var r = await ctx.ExpenseReports
            .FirstOrDefaultAsync(x => x.Id == reportId, ct);
        if (r is null || r.Status != ExpenseReportStatus.Submitted) return false;
        r.Status = ExpenseReportStatus.Draft;
        r.LastRejectionReason = reason;
        r.LastRejectedByUserId = actorUserId;
        r.LastRejectedAt = rejectedAt;
        r.UpdatedAt = rejectedAt;
        await ctx.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> ApproveAsync(
        Guid reportId, Guid actorUserId, ExpenseBooking? overrideBooking, decimal? maxAmount,
        Instant approvedAt, Guid outboxEventId, CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        var r = await ctx.ExpenseReports
            .FirstOrDefaultAsync(x => x.Id == reportId, ct);
        if (r is null) return false;
        if (r.Status is not (ExpenseReportStatus.Submitted
                             or ExpenseReportStatus.CoordinatorEndorsed)) return false;

        r.Status = ExpenseReportStatus.Approved;
        r.ApprovedByUserId = actorUserId;
        r.ApprovedAt = approvedAt;
        r.UpdatedAt = approvedAt;
        if (overrideBooking is { } booking)
        {
            r.HoldedAccountNumber = booking.HoldedAccountNumber;
            r.HoldedAccountId = booking.HoldedAccountId;
            r.BudgetCategoryId = booking.BudgetCategoryId;
            r.BudgetYearId = booking.BudgetYearId;
        }
        // Blank field = null = no cap. The input is prefilled, so blanking must clear a coordinator's cap.
        r.MaxAmount = maxAmount;

        ctx.HoldedExpenseOutboxEvents.Add(new HoldedExpenseOutboxEvent
        {
            Id = outboxEventId,
            ExpenseReportId = r.Id,
            EventType = HoldedExpenseOutboxEventType.CreateIncomingDoc,
            OccurredAt = approvedAt
        });

        await ctx.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> FinanceRejectAsync(
        Guid reportId, Guid actorUserId, string reason,
        Instant rejectedAt, CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        var r = await ctx.ExpenseReports
            .FirstOrDefaultAsync(x => x.Id == reportId, ct);
        if (r is null) return false;
        if (r.Status is not (ExpenseReportStatus.Submitted
                             or ExpenseReportStatus.CoordinatorEndorsed)) return false;
        r.Status = ExpenseReportStatus.Draft;
        r.LastRejectionReason = reason;
        r.LastRejectedByUserId = actorUserId;
        r.LastRejectedAt = rejectedAt;
        r.CoordinatorEndorsedAt = null;
        r.CoordinatorEndorsedByUserId = null;
        r.UpdatedAt = rejectedAt;
        await ctx.SaveChangesAsync(ct);
        return true;
    }

    public async Task<IReadOnlyList<HoldedExpenseOutboxEvent>> GetUnprocessedOutboxAsync(
        Instant now, int limit, CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        return await ctx.HoldedExpenseOutboxEvents.AsNoTracking()
            .Where(e => e.ProcessedAt == null
                && !e.FailedPermanently
                && (e.NextRetryAt == null || e.NextRetryAt <= now))
            // arch:db-sort-ok identity-ordered outbox drain — FIFO is the protocol requirement
            .OrderBy(e => e.OccurredAt)
            .Take(limit)
            .ToListAsync(ct);
    }

    public async Task<HoldedExpenseOutboxEvent?> GetLatestOutboxForReportAsync(
        Guid reportId, CancellationToken ct = default) =>
        await RunAsync(ctx => ctx.HoldedExpenseOutboxEvents.AsNoTracking()
            // Create events only: UpdateIncomingDocTag events are legacy no-ops that mark themselves processed and
            // would mask a failed create.
            .Where(e => e.ExpenseReportId == reportId
                && e.EventType == HoldedExpenseOutboxEventType.CreateIncomingDoc)
            // arch:db-sort-ok latest-per-report selector (Take)
            .OrderByDescending(e => e.OccurredAt)
            .FirstOrDefaultAsync(ct), ct);

    public async Task<IReadOnlyDictionary<Guid, HoldedExpenseOutboxEvent>> GetLatestOutboxByReportAsync(
        CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        // Create events only, as in GetLatestOutboxForReportAsync. Latest-per-report is picked in memory.
        var events = await ctx.HoldedExpenseOutboxEvents.AsNoTracking()
            .Where(e => e.EventType == HoldedExpenseOutboxEventType.CreateIncomingDoc)
            .ToListAsync(ct);
        return events
            .GroupBy(e => e.ExpenseReportId)
            .ToDictionary(g => g.Key, g => g.MaxBy(e => e.OccurredAt)!);
    }

    public async Task<IReadOnlyList<Guid>> GetFailedOutboxReportIdsAsync(CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        // Only what a finance admin can act on. Reports withdrawn after approval (before that was refused) still carry
        // a queued event, but RequeueHoldedPush refuses them, so counting them leaves an unclearable banner. Create
        // events only, as in GetLatestOutboxForReportAsync.
        var actionable = ctx.ExpenseReports.AsNoTracking()
            .Where(r => r.Status == ExpenseReportStatus.Approved)
            .Select(r => r.Id);
        return await ctx.HoldedExpenseOutboxEvents.AsNoTracking()
            .Where(e => e.FailedPermanently
                && e.EventType == HoldedExpenseOutboxEventType.CreateIncomingDoc
                && actionable.Contains(e.ExpenseReportId))
            .Select(e => e.ExpenseReportId)
            .Distinct()
            .ToListAsync(ct);
    }

    public async Task<bool> RequeueOutboxForReportAsync(
        Guid reportId, CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        // Written off, or unprocessed with an error (waiting out a backoff).
        var stuck = await ctx.HoldedExpenseOutboxEvents
            .Where(e => e.ExpenseReportId == reportId
                && (e.FailedPermanently || (e.ProcessedAt == null && e.LastError != null)))
            .ToListAsync(ct);
        if (stuck.Count == 0) return false;

        foreach (var e in stuck)
        {
            e.FailedPermanently = false;
            e.ProcessedAt = null;
            e.RetryCount = 0;
            e.LastError = null;
            e.NextRetryAt = null;
        }

        await ctx.SaveChangesAsync(ct);
        return true;
    }

    public async Task MarkAttachmentPushedAsync(
        Guid attachmentId, Instant pushedAt, CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        var a = await ctx.ExpenseAttachments.FirstOrDefaultAsync(x => x.Id == attachmentId, ct);
        if (a is null) return;
        a.HoldedUploadedAt = pushedAt;
        await ctx.SaveChangesAsync(ct);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Relational: one <c>UPDATE ... WHERE HoldedDocId IS NULL</c>, so of two racing writers only
    /// one lands. The non-relational fallback (EF InMemory, tests) is load-check-save and not atomic.
    /// </remarks>
    public async Task<bool> SetLineHoldedDocIdAsync(
        Guid lineId, string holdedDocId, Instant updatedAt,
        CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        if (ctx.Database.IsRelational())
        {
            var rows = await ctx.ExpenseLines
                .Where(x => x.Id == lineId && x.HoldedDocId == null)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.HoldedDocId, holdedDocId), ct);
            if (rows != 1) return false;
            var reportId = await ctx.ExpenseLines
                .Where(x => x.Id == lineId).Select(x => x.ExpenseReportId).FirstAsync(ct);
            await ctx.ExpenseReports.Where(x => x.Id == reportId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.UpdatedAt, updatedAt), ct);
            return true;
        }

        var line = await ctx.ExpenseLines.FirstOrDefaultAsync(x => x.Id == lineId, ct);
        if (line is null || line.HoldedDocId is not null) return false;
        line.HoldedDocId = holdedDocId;
        var r = await ctx.ExpenseReports.FirstOrDefaultAsync(x => x.Id == line.ExpenseReportId, ct);
        if (r is not null) r.UpdatedAt = updatedAt;
        await ctx.SaveChangesAsync(ct);
        return true;
    }

    public async Task SetHoldedContactLinkAsync(
        Guid reportId, string holdedContactId, int? supplierAccountNum,
        Instant updatedAt, CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        var r = await ctx.ExpenseReports.FirstOrDefaultAsync(x => x.Id == reportId, ct);
        if (r is null) return;
        r.HoldedContactId = holdedContactId;
        if (supplierAccountNum is not null) r.HoldedSupplierAccountNum = supplierAccountNum;
        r.UpdatedAt = updatedAt;
        await ctx.SaveChangesAsync(ct);
    }

    public async Task IncrementOutboxRetryAsync(
        Guid outboxEventId, string error, Instant nextRetryAt, CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        var ev = await ctx.HoldedExpenseOutboxEvents
            .FirstOrDefaultAsync(e => e.Id == outboxEventId, ct);
        if (ev is null || ev.ProcessedAt is not null) return;
        ev.RetryCount += 1;
        ev.LastError = error;
        ev.NextRetryAt = nextRetryAt;
        await ctx.SaveChangesAsync(ct);
    }

    public async Task MarkOutboxFailedPermanentlyAsync(
        Guid outboxEventId, string error, Instant processedAt,
        CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        var ev = await ctx.HoldedExpenseOutboxEvents
            .FirstOrDefaultAsync(e => e.Id == outboxEventId, ct);
        if (ev is null || ev.ProcessedAt is not null) return;
        ev.FailedPermanently = true;
        // The attempt that just failed was never counted (IncrementOutboxRetryAsync is the other branch); without this
        // the timeline says 9 attempts while the error says 10.
        ev.RetryCount += 1;
        ev.LastError = error;
        ev.ProcessedAt = processedAt;
        await ctx.SaveChangesAsync(ct);
    }

    public async Task MarkOutboxProcessedAsync(
        Guid outboxEventId, Instant processedAt, CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        var ev = await ctx.HoldedExpenseOutboxEvents
            .FirstOrDefaultAsync(e => e.Id == outboxEventId, ct);
        if (ev is null) return;
        ev.ProcessedAt = processedAt;
        await ctx.SaveChangesAsync(ct);
    }
}
