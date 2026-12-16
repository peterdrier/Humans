# Expenses — Authorization

| Controller | Scope | Roles | Source |
|---|---|---|---|
| `ExpensesController` | Class | `[Authorize]` (authenticated) | — |
| `ExpensesController.Review` | In-method | Any authenticated human — the list is `IExpenseReportService.GetVisibleReviewQueueAsync`, scoped in the service (see "Reads" below); `FinancePolicies.Manage` via `AuthorizeAsync` adds the failed-Holded-push report list and the creditor column | Service + policy check |
| `ExpensesController.Approve` | Action | `FinanceAdmin, Admin` | `FinancePolicies.Manage` |
| `ExpensesController.Reject` | Action | `FinanceAdmin, Admin` | `FinancePolicies.Manage` |
| `ExpensesController.HoldedRetry` | Action | `FinanceAdmin, Admin` | `FinancePolicies.Manage` (re-queues a stuck Holded push for an approved report; `ExpenseReportOperation.RequeueHoldedPush`) |
| `ExpensesController` runtime guards | In-method | `authService.AuthorizeAsync(User, report, new ExpenseReportOperationRequirement(ExpenseReportOperation.X))` — `View` (Detail + Attachment), `Edit` (`Edit` GET/POST, `NewLine`, `AddLine`, `UpdateLine`, `RemoveLine`, `AttachFile`, `RemoveAttachment`, and the render flag on `LineEdit`/`LineProofs`), `Submit`, `Withdraw`, `Endorse`, `CoordinatorReject`, `DeclineLine` (`DeclineLine`/`UndoDeclineLine` POSTs), `AddNoReceiptLine` (`NewLine?type=NoReceipt`, `AddNoReceiptLine`, and the no-receipt card on the type choice), `Approve`, `FinanceReject`, `RequeueHoldedPush`. `View` on Detail and Attachment is also enforced by the reads themselves (see "Reads" below) | Resource-based (see handler below) |
| `ExpensesController` owner guards | In-method | Owner checks compare the report's submitter with the signed-in id (a merge moves reports to the survivor). `LineEdit`/`LineProofs` add the submitter as a read-only viewer past the `Edit` grant, and `Iban` GET/POST admits the submitter at any status or whoever `Edit` covers (`CanSetReportIbanAsync`) | Inline owner check |
| `ExpensesController.New` | In-method | The **For member** picker renders, and a non-self `SubmitterUserId` is accepted, only for `FinancePolicies.Manage`; anything else posting one gets `Forbid()` | Policy check (`IsFinanceAdminAsync`) |

## Resource-Based Authorization Handlers

| Handler | Requirement | Resource | Path |
|---|---|---|---|
| `ExpenseReportAuthorizationHandler` | `ExpenseReportOperationRequirement` (`View`, `Edit`, `Submit`, `Withdraw`, `Endorse`, `CoordinatorReject`, `DeclineLine`, `Approve`, `FinanceReject`, `RequeueHoldedPush`, `AddNoReceiptLine`). `AddNoReceiptLine` grants a finance admin someone else's report in Draft / Submitted / CoordinatorEndorsed, never their own. `DeclineLine` grants a finance admin any report in Submitted / CoordinatorEndorsed and the first reviewer a Submitted one (the window in which each holds Endorse); never the submitter. The first reviewer is the category's coordinator, or for a pre-approved report (no category) a named manager of the grant's program (`GrantOption.ManagerUserIds`, any merged id), who also holds `View`, `Endorse` and `CoordinatorReject` on it. `Edit` grants the submitter their own Draft, and a finance admin any report in Draft / Submitted / CoordinatorEndorsed; `Submit` grants either of them a Draft; `Withdraw` grants the submitter alone (Submitted / CoordinatorEndorsed; never Approved, whose Holded push is already queued); withdrawal is never done on a member's behalf; `Approve` and `FinanceReject` grant a finance admin a Submitted / CoordinatorEndorsed report only (the repository's own status gate) | `ExpenseReportDto` | `Authorization/ExpenseReportAuthorizationHandler.cs` (registered in `Section.cs`) |

## Reads

Every read on `IExpenseReportService` reads the signed-in caller (`ExpenseCaller`) and applies one rule, for
`/Expenses` and the Backdoor finance API alike (peterdrier/Humans#2834):

- `GetAsync`, `GetHoldedTimelineAsync`, `GetReportOwningAttachmentAsync` and `TryReadAttachmentAsync` throw
  `AccessDeniedException` unless the caller holds `View` on the report. Nobody and system callers hold it on nothing.
- Whoever may view a report sees all of it, Holded ids and push state included
  (`memory/architecture/one-view-rule-per-record.md`). Only the raw IBAN is withheld; pages and the API show it
  masked. What a viewer may *do* (re-queue the push, bind a creditor) stays with the operation checks above.
- `GetVisibleReviewQueueAsync` is the review queue: every candidate for a finance admin; for anyone else the
  candidates they may view that they submitted, that are pre-approved, or that book to the active year's budget.
  Nobody and system callers are refused.
- `GetReviewQueueAsync` stays the unscoped queue for Finance's own pages and overview, which `FinancePolicies.Manage`
  gates.

Raw-IBAN access has no resource handler. The only raw reveal is `/Finance/Admin/Members/{id}/RevealIban`
(`[Authorize(Policy = AdminOnly)]`, audited per reveal, in `Humans.Finance`); `/Expenses/{id}/Iban`
renders masked and gates *setting* the value on submitter-or-`Edit`.
