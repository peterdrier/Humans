<!-- freshness:triggers
  src/Sections/Humans.Backdoor/Controllers/BackdoorFinanceController.cs
-->
<!-- freshness:flag-on-change
  Finance API use cases: reconcile Humans with Holded and review authorized expense reports. Functional rules live in Backdoor.md and Expenses.md.
-->

# Backdoor finance read use cases

Bookkeeping investigations need both Holded's records and Humans' view of expense reports, creditor bindings, transfers and sync state. The API makes Humans' side available to authorized tooling without requiring screenshots of finance pages.

[Backdoor.md](../Backdoor.md) owns the routes, key eligibility, response fields and authorization. [Expenses.md](../../../Humans.Expenses/Docs/Expenses.md) owns report access and financial-field visibility; [Finance.md](../../../Humans.Finance/Docs/Finance.md) owns creditor and reconciliation behavior.

## Reconcile Humans with Holded

As an authorized key owner with finance access, I want to read reports, creditor bindings and ledgers, category mappings, SEPA booking state and reconciliation results so I can identify differences between Humans and the accounting records.

## Review an expense report

As a key owner who may review an expense report, I want tooling to show the same report information and attachments I may see in the browser so I can investigate it without gaining broader access.
