<!-- freshness:triggers
  src/Sections/Humans.Workgroups/**
  src/Sections/Humans.Finance/Services/Service.cs
  src/Sections/Humans.Finance.Contracts/**
  src/Sections/Humans.Expenses/Services/ExpenseReportService.cs
-->
<!-- freshness:flag-on-change
  Which section owns the budget amount vs the Holded account registry, the account naming and
  dedup rules, and the "unmapped accounts skip endorsement" decision — review when Workgroups'
  budget fields, Finance's managed-account registry, or Expenses' spend-target model change.
-->

# Workgroup Budgets

Some workgroups receive an allocation outside the event budget. Recurring subjects use a new workgroup for each year, such as “ALM 2027”, with its own expense account. The allocation belongs on the Workgroups register; Finance owns the Holded account registry and Expenses owns the resulting reports.

Design settled with Peter, 2026-09-25; the implementation is shipped.

## Board and admin journey

1. On a workgroup page or Register Existing, enable its budget and enter the allocation.
2. Create an account named `Workgroups / {Name}` or choose an existing expense account. Creating by a name that already exists links it instead.
3. Review the saved allocation and account number on the group page. Budget cards and budget history are Board/Admin-only, including when a viewer is a Colaborador or Asociado.
4. Change the allocation without rebinding the account, explicitly choose another account, or clear the allocation while keeping the account and its ledger history.
5. Close, mark done or withdraw the group to retire its managed account from new-booking choices; reactivate to restore it. A Finance failure does not undo the group's lifecycle decision.

## Expense filing journey

A report selects an active Finance expense account. An ordinary report booked outside the budget-category map has no coordinator endorsement stage and goes to Finance review. Finance can override its account at approval; pre-approved reports have their separate account-lock rules.

## Functional contract

- [Workgroups](../../../src/Sections/Humans.Workgroups/Docs/Workgroups.md) owns the allocation, opaque account binding, allowed statuses, amount validation, authorization, form choices, system log and lifecycle hooks.
- [Finance](../../../src/Sections/Humans.Finance/Docs/Finance.md) owns account creation/linking, normalized-name deduplication, numbering, active choices and managed-account attribution. It stores no workgroup ID and does not read the allocation.
- [Expenses](../../../src/Sections/Humans.Expenses/Docs/Expenses.md) owns report account/category mapping, review, account overrides and Holded booking. It does not read the workgroup allocation.

Clearing or rebinding a budget never deletes a Holded account. Documents booked to managed accounts stay out of Finance's Unmatched queue without becoming event-budget actuals.

## Not implemented

The group page has no spent-versus-budget or account-ledger view, and ending a group does not archive the remote Holded account. A future ledger display would be Workgroups reading through Holded's existing interface. No WorkgroupAdmin role is introduced by this feature.
