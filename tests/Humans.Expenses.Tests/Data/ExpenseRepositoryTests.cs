using AwesomeAssertions;
using Humans.Expenses.Contracts;
using Humans.Expenses.Domain;
using Humans.Expenses.Data;
using Microsoft.EntityFrameworkCore;
using NodaTime;

namespace Humans.Expenses.Tests.Data;

public class ExpenseRepositoryTests
{
    private readonly IDbContextFactory<ExpensesDbContext> _factory;
    private readonly IExpenseRepository _sut;

    public ExpenseRepositoryTests()
    {
        var options = TestDbOptions.InMemory<ExpensesDbContext>();
        _factory = new TestDbContextFactory<ExpensesDbContext>(options);
        _sut = new ExpenseRepository(_factory);
    }

    [HumansFact]
    public async Task GetByIdAsync_ReturnsRecord_WhenExists()
    {
        var id = Guid.NewGuid();
        await SeedAsync(new ExpenseReport
        {
            Id = id,
            SubmitterUserId = Guid.NewGuid(),
            BudgetCategoryId = Guid.NewGuid(),
            BudgetYearId = Guid.NewGuid(),
            Status = ExpenseReportStatus.Draft,
            CreatedAt = Instant.FromUtc(2026, 5, 1, 0, 0),
            UpdatedAt = Instant.FromUtc(2026, 5, 1, 0, 0),
        });

        var got = await _sut.GetByIdAsync(id);
        got.Should().NotBeNull();
        got.Id.Should().Be(id);
    }

    [HumansFact]
    public async Task GetForSubmitterAsync_ScopesByUser()
    {
        var meId = Guid.NewGuid();
        var otherId = Guid.NewGuid();
        await SeedAsync(MakeReport(submitter: meId), MakeReport(submitter: otherId));

        var mine = await _sut.GetForSubmitterAsync(meId);
        mine.Should().HaveCount(1);
        mine[0].SubmitterUserId.Should().Be(meId);
    }

    [HumansFact]
    public async Task AddDraftAsync_PersistsReport()
    {
        var report = MakeReport();
        await _sut.AddDraftAsync(report);

        var loaded = await _sut.GetByIdAsync(report.Id);
        loaded.Should().NotBeNull();
        loaded.Status.Should().Be(ExpenseReportStatus.Draft);
    }

    [HumansFact]
    public async Task AddLineAsync_Line_AppendedTotalUpdated()
    {
        var report = MakeReport();
        await _sut.AddDraftAsync(report);

        var ok = await _sut.AddLineAsync(report.Id,
            new ExpenseLine { Id = Guid.NewGuid(), Description = "x", Amount = 12.50m });
        ok.Should().BeTrue();

        var loaded = await _sut.GetByIdAsync(report.Id);
        loaded!.Lines.Should().HaveCount(1);
        loaded.Total.Should().Be(12.50m);
    }

    [HumansFact]
    public async Task AddLineAsync_AfterRemovingMiddleLine_AppendsAfterSurvivors()
    {
        var report = MakeReport();
        await _sut.AddDraftAsync(report);
        var firstId = Guid.NewGuid();
        var middleId = Guid.NewGuid();
        var lastId = Guid.NewGuid();
        await _sut.AddLineAsync(report.Id,
            new ExpenseLine { Id = firstId, Description = "first", Amount = 10m });
        await _sut.AddLineAsync(report.Id,
            new ExpenseLine { Id = middleId, Description = "middle", Amount = 20m });
        await _sut.AddLineAsync(report.Id,
            new ExpenseLine { Id = lastId, Description = "last", Amount = 30m });
        await _sut.RemoveLineAsync(report.Id, middleId);

        var appendedId = Guid.NewGuid();
        await _sut.AddLineAsync(report.Id,
            new ExpenseLine { Id = appendedId, Description = "appended", Amount = 40m });

        var loaded = await _sut.GetByIdAsync(report.Id);
        loaded!.Lines.Single(l => l.Id == firstId).SortOrder.Should().Be(0);
        loaded.Lines.Single(l => l.Id == lastId).SortOrder.Should().Be(2);
        loaded.Lines.Single(l => l.Id == appendedId).SortOrder.Should().Be(3);
        loaded.Total.Should().Be(80m);
    }

    [HumansFact]
    public async Task RemoveLineAsync_Line_RemovedTotalRecomputed()
    {
        var report = MakeReport();
        await _sut.AddDraftAsync(report);
        var lineId = Guid.NewGuid();
        await _sut.AddLineAsync(report.Id,
            new ExpenseLine { Id = lineId, Description = "a", Amount = 10m });
        await _sut.AddLineAsync(report.Id,
            new ExpenseLine { Id = Guid.NewGuid(), Description = "b", Amount = 20m });

        var removed = await _sut.RemoveLineAsync(report.Id, lineId);
        removed.Should().NotBeNull();

        var loaded = await _sut.GetByIdAsync(report.Id);
        loaded!.Lines.Should().HaveCount(1);
        loaded.Total.Should().Be(20m);
    }

    [HumansFact]
    public async Task AddLineAsync_ProofRow_DoesNotChangeTotal()
    {
        var report = MakeReport();
        await _sut.AddDraftAsync(report);
        var invoiceId = Guid.NewGuid();
        await _sut.AddLineAsync(report.Id,
            new ExpenseLine { Id = invoiceId, Description = "invoice", Amount = 1000m, LineType = ExpenseLineType.Invoice });

        await _sut.AddLineAsync(report.Id,
            new ExpenseLine { Id = Guid.NewGuid(), Description = "proof", Amount = 400m, ParentLineId = invoiceId });

        var loaded = await _sut.GetByIdAsync(report.Id);
        loaded!.Total.Should().Be(1000m);
        loaded.Lines.Should().HaveCount(2);
    }

    [HumansFact]
    public async Task UpdateLineAsync_ProofRow_DoesNotChangeTotal()
    {
        var report = MakeReport();
        await _sut.AddDraftAsync(report);
        var invoiceId = Guid.NewGuid();
        var proofId = Guid.NewGuid();
        await _sut.AddLineAsync(report.Id,
            new ExpenseLine { Id = invoiceId, Description = "invoice", Amount = 1000m, LineType = ExpenseLineType.Invoice });
        await _sut.AddLineAsync(report.Id,
            new ExpenseLine { Id = proofId, Description = "proof", Amount = 400m, ParentLineId = invoiceId });

        await _sut.UpdateLineAsync(report.Id,
            new ExpenseLine { Id = proofId, Description = "proof edited", Amount = 999m });

        var loaded = await _sut.GetByIdAsync(report.Id);
        loaded!.Total.Should().Be(1000m);
        loaded.Lines.Single(l => l.Id == proofId).Amount.Should().Be(999m);
    }

    [HumansFact]
    public async Task RemoveLineAsync_ProofRow_DoesNotChangeTotal()
    {
        var report = MakeReport();
        await _sut.AddDraftAsync(report);
        var invoiceId = Guid.NewGuid();
        var proofId = Guid.NewGuid();
        await _sut.AddLineAsync(report.Id,
            new ExpenseLine { Id = invoiceId, Description = "invoice", Amount = 1000m, LineType = ExpenseLineType.Invoice });
        await _sut.AddLineAsync(report.Id,
            new ExpenseLine { Id = proofId, Description = "proof", Amount = 400m, ParentLineId = invoiceId });

        var removed = await _sut.RemoveLineAsync(report.Id, proofId);
        removed.Should().NotBeNull();

        var loaded = await _sut.GetByIdAsync(report.Id);
        loaded!.Total.Should().Be(1000m);
        loaded.Lines.Should().HaveCount(1);
    }

    [HumansFact]
    public async Task RemoveLineAsync_InvoiceLine_RemovesProofsInOneSave()
    {
        var report = MakeReport();
        await _sut.AddDraftAsync(report);
        var invoiceId = Guid.NewGuid();
        var proofId = Guid.NewGuid();
        await _sut.AddLineAsync(report.Id,
            new ExpenseLine { Id = invoiceId, Description = "invoice", Amount = 1000m, LineType = ExpenseLineType.Invoice });
        await _sut.AddLineAsync(report.Id,
            new ExpenseLine { Id = proofId, Description = "proof", Amount = 400m, ParentLineId = invoiceId });

        var proofAttachment = new ExpenseAttachment
        {
            Id = Guid.NewGuid(),
            OriginalFileName = "proof.pdf",
            Extension = ".pdf",
            ContentType = "application/pdf",
            SizeBytes = 100,
            UploadedByUserId = Guid.NewGuid(),
            UploadedAt = Instant.FromUtc(2026, 5, 1, 0, 0),
        };
        await _sut.ReplaceLineAttachmentAsync(report.Id, proofId, proofAttachment);

        var removed = await _sut.RemoveLineAsync(report.Id, invoiceId);

        removed.Should().NotBeNull();
        removed.Should().ContainSingle(a => a.Id == proofAttachment.Id);
        var loaded = await _sut.GetByIdAsync(report.Id);
        loaded!.Lines.Should().BeEmpty();
        loaded.Total.Should().Be(0m);
        await using var ctx = await _factory.CreateDbContextAsync();
        (await ctx.ExpenseAttachments.CountAsync()).Should().Be(0);
    }

    [HumansFact]
    public async Task ReplaceLineAttachmentAsync_Replace_ChangesLinkWithMetadata()
    {
        var report = MakeReport();
        await _sut.AddDraftAsync(report);
        var old = NewAttachment();
        var lineId = Guid.NewGuid();
        await _sut.AddLineAsync(report.Id, new ExpenseLine { Id = lineId, Description = "receipt", Amount = 1m });
        await _sut.ReplaceLineAttachmentAsync(report.Id, lineId, old);
        var replacement = NewAttachment();

        (await _sut.ReplaceLineAttachmentAsync(Guid.NewGuid(), lineId, replacement)).Found.Should().BeFalse();
        var replaced = await _sut.ReplaceLineAttachmentAsync(report.Id, lineId, replacement);

        replaced.Found.Should().BeTrue();
        replaced.Replaced!.Id.Should().Be(old.Id);
        var line = (await _sut.GetByIdAsync(report.Id))!.Lines.Single();
        line.AttachmentId.Should().Be(replacement.Id);
        line.Attachment.Should().NotBeNull();
        await using var context = await _factory.CreateDbContextAsync();
        (await context.ExpenseAttachments.ToListAsync()).Should().ContainSingle(a => a.Id == replacement.Id);
    }

    [HumansFact]
    public async Task SubmitAsync_Draft_BecomesSubmittedWithStamp()
    {
        var r = MakeReport();
        await _sut.AddDraftAsync(r);
        await _sut.AddLineAsync(r.Id,
            new ExpenseLine { Id = Guid.NewGuid(), Description = "x", Amount = 5m });
        var line = (await _sut.GetByIdAsync(r.Id))!.Lines.First();
        await _sut.ReplaceLineAttachmentAsync(r.Id, line.Id, NewAttachment());

        var ok = await _sut.SubmitAsync(r.Id, "Alice", "ES9121000418450200051332",
            Instant.FromUtc(2026, 5, 2, 9, 0));
        ok.Should().BeTrue();

        var loaded = await _sut.GetByIdAsync(r.Id);
        loaded!.Status.Should().Be(ExpenseReportStatus.Submitted);
        loaded.PayeeName.Should().Be("Alice");
        loaded.PayeeIban.Should().Be("ES9121000418450200051332");
        loaded.SubmittedAt.Should().NotBeNull();
    }

    [HumansFact]
    public async Task CoordinatorEndorseAsync_WithNoCap_ClearsAnExistingCap()
    {
        var r = MakeReport(status: ExpenseReportStatus.Submitted);
        r.MaxAmount = 50m;
        await SeedAsync(r);

        (await _sut.CoordinatorEndorseAsync(r.Id, Guid.NewGuid(), null, Instant.FromUtc(2026, 5, 3, 12, 0)))
            .Should().BeTrue();

        (await _sut.GetByIdAsync(r.Id))!.MaxAmount.Should().BeNull();
    }

    [HumansFact]
    public async Task CoordinatorRejectAsync_Report_ReturnsToDraftKeepsCap()
    {
        var r = MakeReport(status: ExpenseReportStatus.Submitted);
        r.MaxAmount = 50m;
        await SeedAsync(r);

        (await _sut.CoordinatorRejectAsync(r.Id, Guid.NewGuid(), "no", Instant.FromUtc(2026, 5, 3, 12, 0)))
            .Should().BeTrue();

        var loaded = await _sut.GetByIdAsync(r.Id);
        loaded!.Status.Should().Be(ExpenseReportStatus.Draft);
        loaded.MaxAmount.Should().Be(50m);
    }

    [HumansTheory]
    [Xunit.InlineData(ExpenseReportStatus.Draft)]
    [Xunit.InlineData(ExpenseReportStatus.CoordinatorEndorsed)]
    [Xunit.InlineData(ExpenseReportStatus.Approved)]
    [Xunit.InlineData(ExpenseReportStatus.Withdrawn)]
    public async Task CoordinatorRejectAsync_RefusesAnythingButSubmitted(ExpenseReportStatus status)
    {
        var r = MakeReport(status: status);
        await SeedAsync(r);

        (await _sut.CoordinatorRejectAsync(r.Id, Guid.NewGuid(), "no", Instant.FromUtc(2026, 5, 3, 12, 0)))
            .Should().BeFalse();
        (await _sut.GetByIdAsync(r.Id))!.Status.Should().Be(status);
    }

    [HumansTheory]
    [Xunit.InlineData(ExpenseReportStatus.Draft)]
    [Xunit.InlineData(ExpenseReportStatus.CoordinatorEndorsed)]
    [Xunit.InlineData(ExpenseReportStatus.Approved)]
    [Xunit.InlineData(ExpenseReportStatus.Withdrawn)]
    public async Task CoordinatorEndorseAsync_RefusesAnythingButSubmitted(ExpenseReportStatus status)
    {
        var r = MakeReport(status: status);
        await SeedAsync(r);

        (await _sut.CoordinatorEndorseAsync(r.Id, Guid.NewGuid(), null, Instant.FromUtc(2026, 5, 3, 12, 0)))
            .Should().BeFalse();
        (await _sut.GetByIdAsync(r.Id))!.Status.Should().Be(status);
    }

    [HumansTheory]
    [Xunit.InlineData(ExpenseReportStatus.Draft)]
    [Xunit.InlineData(ExpenseReportStatus.Approved)]
    [Xunit.InlineData(ExpenseReportStatus.Withdrawn)]
    public async Task ApproveAsync_RefusesAnythingButSubmittedOrEndorsed(ExpenseReportStatus status)
    {
        var r = MakeReport(status: status);
        await SeedAsync(r);
        var outboxId = Guid.NewGuid();

        (await _sut.ApproveAsync(r.Id, Guid.NewGuid(), null, null, Instant.FromUtc(2026, 5, 3, 12, 0), outboxId))
            .Should().BeFalse();
        (await _sut.GetByIdAsync(r.Id))!.Status.Should().Be(status);
        await using var ctx = await _factory.CreateDbContextAsync();
        (await ctx.HoldedExpenseOutboxEvents.AnyAsync(e => e.Id == outboxId)).Should().BeFalse();
    }

    [HumansTheory]
    [Xunit.InlineData(ExpenseReportStatus.Draft)]
    [Xunit.InlineData(ExpenseReportStatus.Approved)]
    [Xunit.InlineData(ExpenseReportStatus.Withdrawn)]
    public async Task FinanceRejectAsync_RefusesAnythingButSubmittedOrEndorsed(ExpenseReportStatus status)
    {
        var r = MakeReport(status: status);
        await SeedAsync(r);

        (await _sut.FinanceRejectAsync(r.Id, Guid.NewGuid(), "no", Instant.FromUtc(2026, 5, 3, 12, 0)))
            .Should().BeFalse();
        (await _sut.GetByIdAsync(r.Id))!.Status.Should().Be(status);
    }

    [HumansTheory]
    [Xunit.InlineData(ExpenseReportStatus.Draft)]
    [Xunit.InlineData(ExpenseReportStatus.Approved)]
    [Xunit.InlineData(ExpenseReportStatus.Withdrawn)]
    public async Task WithdrawAsync_RefusesAnythingButSubmittedOrEndorsed(ExpenseReportStatus status)
    {
        var r = MakeReport(status: status);
        await SeedAsync(r);

        (await _sut.WithdrawAsync(r.Id, Instant.FromUtc(2026, 5, 3, 12, 0))).Should().BeFalse();
        (await _sut.GetByIdAsync(r.Id))!.Status.Should().Be(status);
    }

    [HumansTheory]
    [Xunit.InlineData(ExpenseReportStatus.Submitted)]
    [Xunit.InlineData(ExpenseReportStatus.CoordinatorEndorsed)]
    public async Task WithdrawAsync_WithdrawsAPendingReport(ExpenseReportStatus status)
    {
        var r = MakeReport(status: status);
        await SeedAsync(r);

        (await _sut.WithdrawAsync(r.Id, Instant.FromUtc(2026, 5, 3, 12, 0))).Should().BeTrue();
        (await _sut.GetByIdAsync(r.Id))!.Status.Should().Be(ExpenseReportStatus.Withdrawn);
    }

    [HumansFact]
    public async Task ApproveAsync_Report_StampedWithOutboxRow()
    {
        var r = MakeReport(status: ExpenseReportStatus.Submitted);
        await SeedAsync(r);
        var outboxId = Guid.NewGuid();

        var ok = await _sut.ApproveAsync(r.Id, Guid.NewGuid(), null, null,
            Instant.FromUtc(2026, 5, 3, 12, 0), outboxId);
        ok.Should().BeTrue();

        var loaded = await _sut.GetByIdAsync(r.Id);
        loaded!.Status.Should().Be(ExpenseReportStatus.Approved);
        loaded.ApprovedAt.Should().NotBeNull();

        await using var ctx = await _factory.CreateDbContextAsync();
        var ev = await ctx.HoldedExpenseOutboxEvents.FirstAsync(e => e.Id == outboxId);
        ev.ExpenseReportId.Should().Be(r.Id);
        ev.EventType.Should().Be(HoldedExpenseOutboxEventType.CreateIncomingDoc);
    }

    [HumansFact]
    public async Task GetUnprocessedOutboxAsync_Rows_FilteredThenLimited()
    {
        var ev1 = NewOutbox();
        var ev2 = NewOutbox(processedAt: Instant.FromUtc(2026, 5, 5, 0, 0));
        var ev3 = NewOutbox(failedPermanently: true);
        var ev4 = NewOutbox();
        await SeedOutboxAsync(ev1, ev2, ev3, ev4);

        var got = await _sut.GetUnprocessedOutboxAsync(Instant.FromUtc(2026, 5, 10, 0, 0), limit: 10);
        got.Should().HaveCount(2);
        got.Select(e => e.Id).Should().BeEquivalentTo([ev1.Id, ev4.Id]);
    }

    [HumansFact]
    public async Task GetUnprocessedOutboxAsync_HoldsBackEventsStillInsideTheirBackoff()
    {
        var now = Instant.FromUtc(2026, 5, 10, 0, 0);
        var due = NewOutbox(nextRetryAt: now - Duration.FromMinutes(1), retryCount: 2);
        var notDue = NewOutbox(nextRetryAt: now + Duration.FromMinutes(1), retryCount: 2);
        var fresh = NewOutbox();
        await SeedOutboxAsync(due, notDue, fresh);

        var got = await _sut.GetUnprocessedOutboxAsync(now, limit: 10);

        got.Select(e => e.Id).Should().BeEquivalentTo([due.Id, fresh.Id]);
    }

    [HumansFact]
    public async Task GetLatestOutboxForReportAsync_IgnoresTagUpdates()
    {
        // A tag-update event marks itself processed immediately; if it counted as "the latest
        // event" it would report a failed create as Pushed.
        var reportId = Guid.NewGuid();
        var create = NewOutbox(reportId, failedPermanently: true, lastError: "boom",
            occurredAt: Instant.FromUtc(2026, 5, 1, 0, 0));
        var tag = NewOutbox(reportId, processedAt: Instant.FromUtc(2026, 5, 2, 0, 0),
            eventType: HoldedExpenseOutboxEventType.UpdateIncomingDocTag,
            occurredAt: Instant.FromUtc(2026, 5, 2, 0, 0));
        await SeedOutboxAsync(create, tag);

        var got = await _sut.GetLatestOutboxForReportAsync(reportId);

        got!.Id.Should().Be(create.Id);
    }

    [HumansFact]
    public async Task RequeueOutboxForReportAsync_WrittenOff_IsCleared()
    {
        var reportId = Guid.NewGuid();
        var writtenOff = NewOutbox(reportId, failedPermanently: true, retryCount: 10,
            lastError: "gave up", processedAt: Instant.FromUtc(2026, 5, 5, 0, 0));
        await SeedOutboxAsync(writtenOff);

        var ok = await _sut.RequeueOutboxForReportAsync(reportId);

        ok.Should().BeTrue();
        var reloaded = await _sut.GetLatestOutboxForReportAsync(reportId);
        reloaded!.FailedPermanently.Should().BeFalse();
        reloaded.ProcessedAt.Should().BeNull();
        reloaded.RetryCount.Should().Be(0);
        reloaded.LastError.Should().BeNull();
        reloaded.NextRetryAt.Should().BeNull();
    }

    [HumansFact]
    public async Task RequeueOutboxForReportAsync_BackoffOnly_IsCleared()
    {
        var reportId = Guid.NewGuid();
        await SeedOutboxAsync(NewOutbox(reportId, retryCount: 3, lastError: "timeout",
            nextRetryAt: Instant.FromUtc(2026, 5, 20, 0, 0)));

        var ok = await _sut.RequeueOutboxForReportAsync(reportId);

        ok.Should().BeTrue();
        var reloaded = await _sut.GetLatestOutboxForReportAsync(reportId);
        reloaded!.NextRetryAt.Should().BeNull();
        reloaded.RetryCount.Should().Be(0);
    }

    [HumansFact]
    public async Task RequeueOutboxForReportAsync_ReturnsFalse_WhenNothingIsStuck()
    {
        var reportId = Guid.NewGuid();
        await SeedOutboxAsync(NewOutbox(reportId, processedAt: Instant.FromUtc(2026, 5, 5, 0, 0)));

        var ok = await _sut.RequeueOutboxForReportAsync(reportId);

        ok.Should().BeFalse();
    }

    [HumansFact]
    public async Task GetFailedOutboxReportIdsAsync_ReturnsOnlyWrittenOffReports()
    {
        var a = MakeReport(status: ExpenseReportStatus.Approved);
        var b = MakeReport(status: ExpenseReportStatus.Approved);
        var c = MakeReport(status: ExpenseReportStatus.Approved);
        var d = MakeReport(status: ExpenseReportStatus.Approved);
        await SeedAsync(a, b, c, d);
        await SeedOutboxAsync(
            NewOutbox(a.Id, failedPermanently: true),
            NewOutbox(b.Id, failedPermanently: true),
            NewOutbox(c.Id, retryCount: 2, lastError: "timeout"),
            NewOutbox(d.Id, processedAt: Instant.FromUtc(2026, 5, 5, 0, 0)));

        var ids = await _sut.GetFailedOutboxReportIdsAsync();

        ids.Should().BeEquivalentTo([a.Id, b.Id]);
    }

    [HumansFact]
    public async Task GetFailedOutboxReportIdsAsync_SkipsReportsFinanceCannotAction()
    {
        // Withdrawn after approval (legacy rows from before that was refused): absent from the review queue, and RequeueHoldedPush refuses it.
        // Counting it would leave a banner nobody can clear.
        var withdrawn = MakeReport(status: ExpenseReportStatus.Withdrawn);
        var approved = MakeReport(status: ExpenseReportStatus.Approved);
        await SeedAsync(withdrawn, approved);
        await SeedOutboxAsync(
            NewOutbox(withdrawn.Id, failedPermanently: true),
            NewOutbox(approved.Id, failedPermanently: true,
                eventType: HoldedExpenseOutboxEventType.UpdateIncomingDocTag),
            NewOutbox(approved.Id, failedPermanently: true),
            NewOutbox(approved.Id, failedPermanently: true));

        var ids = await _sut.GetFailedOutboxReportIdsAsync();

        // One entry per report, however many of its create events were written off.
        ids.Should().Equal(approved.Id);
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task CompletedOutboxEvent_FailureBookkeepingPreservesSuccess(bool writeOff)
    {
        var reportId = Guid.NewGuid();
        var processedAt = Instant.FromUtc(2026, 5, 5, 0, 0);
        var ev = NewOutbox(reportId, retryCount: 9, processedAt: processedAt);
        await SeedOutboxAsync(ev);

        if (writeOff)
            await _sut.MarkOutboxFailedPermanentlyAsync(ev.Id, "Lost acknowledgement", processedAt + Duration.FromMinutes(1));
        else
            await _sut.IncrementOutboxRetryAsync(ev.Id, "Lost acknowledgement", processedAt + Duration.FromMinutes(2));

        var stored = (await _sut.GetLatestOutboxForReportAsync(reportId))!;
        stored.ProcessedAt.Should().Be(processedAt);
        stored.RetryCount.Should().Be(9);
        stored.FailedPermanently.Should().BeFalse();
        stored.LastError.Should().BeNull();
        stored.NextRetryAt.Should().BeNull();
    }

    [HumansFact]
    public async Task MarkOutboxFailedPermanentlyAsync_CountsTheAttemptThatFailed()
    {
        // The tenth transient failure takes the write-off branch, not IncrementOutboxRetryAsync, so
        // the write-off is what has to record it — otherwise the timeline says 9 and the error 10.
        var reportId = Guid.NewGuid();
        var ev = NewOutbox(reportId, retryCount: 9);
        await SeedOutboxAsync(ev);

        await _sut.MarkOutboxFailedPermanentlyAsync(
            ev.Id, "Gave up after 10 attempts.", Instant.FromUtc(2026, 5, 6, 0, 0));

        var reloaded = await _sut.GetLatestOutboxForReportAsync(reportId);
        reloaded!.RetryCount.Should().Be(10);
        reloaded.FailedPermanently.Should().BeTrue();
    }

    [HumansFact]
    public async Task MarkAttachmentPushedAsync_StampsTheUploadTime()
    {
        var report = MakeReport();
        await _sut.AddDraftAsync(report);
        var lineId = Guid.NewGuid();
        await _sut.AddLineAsync(report.Id,
            new ExpenseLine { Id = lineId, Description = "receipt", Amount = 1m });
        var attachment = NewAttachment();
        await _sut.ReplaceLineAttachmentAsync(report.Id, lineId, attachment);
        var attachmentId = attachment.Id;
        var pushedAt = Instant.FromUtc(2026, 5, 6, 9, 0);

        await _sut.MarkAttachmentPushedAsync(attachmentId, pushedAt);

        await using var ctx = await _factory.CreateDbContextAsync();
        var reloaded = await ctx.ExpenseAttachments.FirstAsync(a => a.Id == attachmentId);
        reloaded.HoldedUploadedAt.Should().Be(pushedAt);
    }

    [HumansFact]
    public async Task SetLineHoldedDocIdAsync_FirstWrite_Persists()
    {
        // Persistence is intentionally separate from outbox-event marking — the
        // service writes the line's HoldedDocId immediately after the Holded create call and
        // marks the outbox event processed only after every line's create + upload + approve
        // succeeds (idempotency: a retry after a failed upload reuses the persisted doc id).
        var report = MakeReport(status: ExpenseReportStatus.Approved);
        await SeedAsync(report);
        var lineId = Guid.NewGuid();
        await _sut.AddLineAsync(report.Id,
            new ExpenseLine { Id = lineId, Description = "x", Amount = 10m });
        var updatedAt = Instant.FromUtc(2026, 5, 5, 1, 0);

        await _sut.SetLineHoldedDocIdAsync(lineId, "doc-123", updatedAt);

        var loaded = await _sut.GetByIdAsync(report.Id);
        loaded!.Lines.Single(l => l.Id == lineId).HoldedDocId.Should().Be("doc-123");
        loaded.HoldedDocId.Should().BeNull();
        loaded.HoldedDocIds.Should().Equal("doc-123");
        loaded.UpdatedAt.Should().Be(updatedAt);
    }

    [HumansFact]
    public async Task SetLineHoldedDocIdAsync_SecondWrite_IsRefused()
    {
        var report = MakeReport(status: ExpenseReportStatus.Approved);
        await SeedAsync(report);
        var lineId = Guid.NewGuid();
        await _sut.AddLineAsync(report.Id,
            new ExpenseLine { Id = lineId, Description = "x", Amount = 10m });
        var firstAt = Instant.FromUtc(2026, 5, 5, 1, 0);

        var first = await _sut.SetLineHoldedDocIdAsync(lineId, "doc-A", firstAt);
        var second = await _sut.SetLineHoldedDocIdAsync(lineId, "doc-B", firstAt + Duration.FromHours(1));

        first.Should().BeTrue();
        second.Should().BeFalse();
        var loaded = await _sut.GetByIdAsync(report.Id);
        loaded!.Lines.Single(l => l.Id == lineId).HoldedDocId.Should().Be("doc-A");
        loaded.UpdatedAt.Should().Be(firstAt);
    }

    private async Task SeedAsync(params ExpenseReport[] reports)
    {
        await using var ctx = await _factory.CreateDbContextAsync();
        await ctx.ExpenseReports.AddRangeAsync(reports);
        await ctx.SaveChangesAsync();
    }

    private async Task SeedOutboxAsync(params HoldedExpenseOutboxEvent[] events)
    {
        await using var ctx = await _factory.CreateDbContextAsync();
        await ctx.HoldedExpenseOutboxEvents.AddRangeAsync(events);
        await ctx.SaveChangesAsync();
    }

    private static ExpenseReport MakeReport(
        Guid? submitter = null,
        ExpenseReportStatus status = ExpenseReportStatus.Draft)
    {
        var now = Instant.FromUtc(2026, 5, 1, 0, 0);
        return new ExpenseReport
        {
            Id = Guid.NewGuid(),
            SubmitterUserId = submitter ?? Guid.NewGuid(),
            BudgetCategoryId = Guid.NewGuid(),
            BudgetYearId = Guid.NewGuid(),
            Status = status,
            CreatedAt = now,
            UpdatedAt = now,
        };
    }

    private static ExpenseAttachment NewAttachment() => new()
    {
        Id = Guid.NewGuid(),
        OriginalFileName = "r.pdf",
        Extension = ".pdf",
        ContentType = "application/pdf",
        SizeBytes = 100,
        UploadedByUserId = Guid.NewGuid(),
        UploadedAt = Instant.FromUtc(2026, 5, 1, 0, 0),
    };

    private static HoldedExpenseOutboxEvent NewOutbox(
        Guid? reportId = null,
        Instant? processedAt = null,
        bool failedPermanently = false,
        Instant? nextRetryAt = null,
        int retryCount = 0,
        string? lastError = null,
        HoldedExpenseOutboxEventType eventType = HoldedExpenseOutboxEventType.CreateIncomingDoc,
        Instant? occurredAt = null) => new()
        {
            Id = Guid.NewGuid(),
            ExpenseReportId = reportId ?? Guid.NewGuid(),
            EventType = eventType,
            OccurredAt = occurredAt ?? Instant.FromUtc(2026, 5, 1, 0, 0),
            ProcessedAt = processedAt,
            FailedPermanently = failedPermanently,
            NextRetryAt = nextRetryAt,
            RetryCount = retryCount,
            LastError = lastError,
        };
}
