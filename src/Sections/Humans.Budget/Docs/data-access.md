# Budget — Data Access

## Budget

Project: `src/Sections/Humans.Budget` — services under `Services/`,
repository under `Data/`. **DbContext:** `BudgetDbContext`.
`BudgetRepository` injects `IDbContextFactory<BudgetDbContext>` directly.
Owns `BudgetYears`, `BudgetGroups`, `BudgetCategories`, `BudgetLineItems`,
`BudgetChanges`, `TicketingProjections`.

### BudgetService (Scoped)

Repository: `IBudgetRepository`.

| Table | R/W |
|-------|-----|
| BudgetYears | R/W |
| BudgetGroups | R/W |
| BudgetCategories | R/W |
| BudgetLineItems | R/W |
| BudgetChanges | R (retired; data migration and GDPR export) |
| TicketingProjections | R/W |

Cross-section calls via `ITeamService`, `IUserService`, `ISettingsService`, `IAuditLogService`, `ITemporaryAuditImport`, plus `IClock`. Summary math lives in the static `BudgetSummaryCalculator`.
Team labels are stitched at the service layer via `ITeamService`.
Implements `IUserDataContributor`. No `IMemoryCache`.
Cash flow (`/Finance/CashFlow`) is not Budget's: Finance's `CashFlowService`
computes it from `IBudgetService.GetActiveYearAsync`.

### TicketingBudgetService (Scoped)

No repository, no DB access of its own, no cache. The Tickets→Budget bridge:
reads paid ticket sales through `ITicketService.GetTicketOrdersAsync` (the
cached read surface), aggregates them into weekly ticketing actuals, and hands
those to `IBudgetManagement.SyncTicketingActualsAsync`, which owns every resulting
`BudgetLineItem` / `TicketingProjection` write. Cross-section calls via
`ITicketService`, plus `IClock` and `ILogger`.

The class is `internal` per HUM0034 and its contract
`ITicketingBudgetService` is a single-member internal interface — the test seam
for `TicketingBudgetSyncJob` in `Humans.Budget/Jobs/`; `BudgetAdminController`
deliberately injects the concrete class for its sync/projection actions. The job's constructor is
internal too, so its DI registration lives in Budget's own `Section.Register`;
Hangfire scheduling names the public job class from Shell's roll-call.
