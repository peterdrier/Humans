<!-- freshness:triggers
  src/Sections/Humans.Preapprovals/**
  src/Sections/Humans.Expenses/Services/ExpenseReportService.cs
  src/Sections/Humans.Expenses/Domain/ExpenseReport.cs
  src/Sections/Humans.Finance.Contracts/**
-->
<!-- freshness:flag-on-change
  Program kinds, the per-program total ceiling, the claim deadline semantics, which role creates
  programs vs manages grants, and how a grant stamps and locks an expense report — review when
  Preapprovals' model, Expenses' cap/account model, or Finance's account registry change.
-->

# Pre-approvals

The association can authorize spending before receipts exist: a creativity pool with a different allowance for each project, or a travel pool with a fixed amount per person. A program defines the account, sizing rule, managers, optional ceiling and claim deadline. A grant authorizes one person to file one expense report against it.

Design settled with Peter, 2026-10-07; the section and Expenses integration are shipped. The bare noun “Application” remains reserved for Colaborador/Asociado tier applications; members **apply for a pre-approval** here.

## Member journey

1. Follow a notification, email or manager-supplied link to `/Preapprovals`. Own grants show their program, amount, status and claim deadline. Programs accepting requests offer an apply form; submitting again edits the pending request.
2. Open File Expense from a claimable grant, or select the grant on the New Expense form. The draft shows the allowance and program account.
3. Submit by the claim deadline. The report claims the grant and takes its current cap and account; another report cannot claim it too.
4. If Finance or the program manager rejects the report, fix the draft and resubmit. The same report was filed in time, so it can resubmit after the deadline and receives a fresh stamp.
5. Withdraw before approval to release the grant for a new report. Approval consumes it; an approved report cannot be withdrawn. A revoked grant can be dropped or replaced on a draft, but cannot be claimed or consumed.

## Manager and finance journey

- FinanceAdmin/Admin creates a program, selects an active Finance account and names managers. Board has read access to every program; program managers manage grants only in their programs.
- A manager issues grants directly, issues a fixed-amount batch, or approves/declines requests. Commitment must fit the ceiling; a manager can change an Open or Claimed grant's amount within those rules.
- Program managers perform the first expense review in place of budget coordinators. Finance retains the approval decision, can lower the allowance and cannot change the program's account or raise the cap beyond the grant's current amount.
- Closing a program stops new grants and requests while existing grants retain their amounts and claim deadline. Passing that date changes no stored state. Moving it later can make an Open grant claimable again.

## Functional contract

- [Preapprovals](../../../src/Sections/Humans.Preapprovals/Docs/Preapprovals.md) owns program/grant state, ceilings, authorization, deadlines, notices, reminder delivery, fiscal retention and merge handling. Its [public contract](../../../src/Sections/Humans.Preapprovals/Docs/Preapprovals.md#public-contract) describes the existing read/write seam; source interfaces own exact signatures.
- [Expenses](../../../src/Sections/Humans.Expenses/Docs/Expenses.md) owns report stamping, payable allocation, review, account/cap locks, atomic report/grant transitions and Holded push. [Finance](../../../src/Sections/Humans.Finance/Docs/Finance.md) owns active expense-account choices.
- [Workgroup budgets](workgroup-budget.md) describes the shared account-based expense foundation; a preapproval program is independent of workgroups and teams.

## Scope limits

One grant funds one report, without partial draw-down across reports. Programs have one shared deadline, without per-grant extensions. The program page has no spent-versus-granted Holded ledger. A future Creativity section would need a narrow issue command added when it exists; it does not receive the internal management interface. No program-to-workgroup or program-to-team relationship is introduced here.
