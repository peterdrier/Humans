# Expenses — Data Access

## Expenses

Folder: `src/Sections/Humans.Expenses/Services/` (namespace
`Humans.Expenses.Services`). **DbContext:** `ExpensesDbContext`.
`ExpenseRepository`
(`src/Sections/Humans.Expenses/Data/ExpenseRepository.cs`) injects
`IDbContextFactory<ExpensesDbContext>` directly. Owns `ExpenseReports`,
`ExpenseLines`, `ExpenseAttachments`, `HoldedExpenseOutboxEvents`.

### ExpenseReportService (Scoped)

Repository: `IExpenseRepository`. Also implements `INotificationMeterContributor`: submitter-owned reports needing correction are matched to Preapprovals' exact grant/report prompt identity and checked with `ExpenseCaller`.

| Table | R/W |
|-------|-----|
| ExpenseReports | R/W |
| ExpenseLines | R/W |
| ExpenseAttachments | R/W |
| HoldedExpenseOutboxEvents | R/W (outbox to Holded) |

Cross-section calls via `IFileStorage`, `IBudgetService`,
`IUserService`, `IFinanceService` / `IFinanceWrite` (Finance section — `GetIbanAsync` /
`SetIbanAsync`: the submitter's IBAN is read and written through its owner), `IAuditLogService`,
`IHoldedService.IsConfigured`, `IFinanceService` (Finance section — creditor balance exposure to
expense submitters; `ListExpenseAccountsAsync` / `GetCategoryMapAsync` resolve the
account a report books to and the budget category it maps to), `IPreapprovalService`
(Preapprovals section — `GetGrantsAsync`, every grant, for the one a report
files against and who manages it) and `IPreapprovalWrite` (`ClaimAsync` / `ReleaseAsync` / `ConsumeAsync` — the
grant's lifecycle follows the report's), plus
`IClock` and `IOptions<TravelReimbursementConfig>`. Implements `IUserDataContributor`. No
`IMemoryCache`.

### ExpenseReviewService (Scoped — `IExpenseReview`, and itself for the demo story)

Coordinator and finance decisions, the coordinator queue and the Holded push re-queue.
Repository: `IExpenseRepository`. Also implements `INotificationMeterContributor`: submitter-owned reports needing correction are matched to Preapprovals' exact grant/report prompt identity and checked with `ExpenseCaller`.

| Table | R/W |
|-------|-----|
| ExpenseReports | R/W (endorse, reject, approve) |
| ExpenseLines | R/W (decline, undo decline) |
| HoldedExpenseOutboxEvents | R/W (approval queues the push; re-queue) |

Resolves an approval's account override through `IExpenseReportManagement.ResolveBookingAsync`.
Cross-section calls via `IBudgetService` and `ITeamService` (coordinator queue),
`IUserService`, `IEmailService` with `ExpensesEmails` (approval email), `IAuditLogService`,
`IPreapprovalService` / `IPreapprovalWrite` (`ConsumeAsync` at approval), plus `IClock`.
No `IMemoryCache`.

### ExpensesDemoStory (Scoped, non-production only)

No repository. Writes through `ExpenseReportService` and `ExpenseReviewService` core methods as the admin who started
the run; withdrawals as the submitter. Reads `IFinanceService.ListExpenseAccountsAsync` / `GetIbanAsync`,
`IBudgetService.GetActiveYearAsync` and `IHoldedService.IsConfigured` (a host with a Holded key gets no demo claims).
Never approves, so nothing is ever queued for Holded.

### ExpenseReportBackgroundProcessor (Scoped — `IExpenseReportBackgroundProcessor`)

Repository: `IExpenseRepository` (reads approved reports, updates
`HoldedExpenseOutboxEvents`). Selection, the in-process single-drain gate, retry/backoff, permanent-failure audit, the
configured-key gate and the resumable Holded document + attachment conversation live here; the section's `HoldedExpenseOutboxJob` drives it. Cross-section
calls via `IFileStorage`, `IUserService`, `IHoldedService`, `IHoldedWrite`, `IFinanceService`,
`IFinanceWrite`, `IAuditLogService`, plus `IClock`. No `IMemoryCache`.

Expense lines can be travel reimbursements (mileage / per-diem; an
`ExpenseLineType` column on `ExpenseLines` — same table, no new DbSet).
`PerDiemKind` is a service-side argument, not a persisted column: the rate
it selects is baked into the line's amount at creation. The service has an
`IOptions<TravelReimbursementConfig>` dependency (rates from
`appsettings.json`); rate math happens in the service, not the DB. Travel
lines can no longer be created — see `health.md` §5.

### ExpenseHoldedBookingService (Scoped — `IExpenseHoldedBookingService`)

Repository: `IExpenseRepository`. Also implements `INotificationMeterContributor`: submitter-owned reports needing correction are matched to Preapprovals' exact grant/report prompt identity and checked with `ExpenseCaller`. Read-only: every booked expense line (Finance's duplicate
check) and every expected Holded document with its report's outbox state (Finance's expense
reconciliation, outbox events read in one query); it carries no `ExpenseReportService`
dependency so Finance can inject it without a DI cycle.

| Table | R/W |
|-------|-----|
| ExpenseReports | R |
| ExpenseLines | R |
| ExpenseAttachments | R (included with the lines) |
| HoldedExpenseOutboxEvents | R (latest create event per report) |

Cross-section calls via `IUserService` (the submitter's name for the creditor
`ExpenseReportBackgroundProcessor` binds) and `IHoldedService.IsConfigured` (the
`NotConfigured` sync state). No `IMemoryCache`.
