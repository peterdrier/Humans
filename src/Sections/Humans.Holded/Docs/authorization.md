# Holded — Authorization

| Controller | Scope | Roles | Source |
|---|---|---|---|
| `HoldedController` | Class | `FinanceAdmin, Board, Admin` to read; `SyncNow`/`RefreshUsage`/`FullSync` `FinanceAdmin, Admin` | `FinancePolicies.Read` on the class, `FinancePolicies.Manage` on the POSTs (the ledger mirror's own admin screen at `/Holded` — overview, per-account statement, per-entry legs, `SyncNow`/`RefreshUsage`/`FullSync` triggers; same policy as `FinanceController`) |

Every route inherits the class-level policy; the POSTs (`SyncNow`, `RefreshUsage`, `FullSync`) additionally
carry `[ValidateAntiForgeryToken]`. No action opts out with `[AllowAnonymous]`.
