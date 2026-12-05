<!-- freshness:triggers
  src/Sections/Humans.Grants/**
  tests/Humans.Grants.Tests/**
  src/Sections/Humans.LowIncome/Controllers/LowIncomeAdminController.cs
-->
<!-- freshness:flag-on-change
  Who issues a program's grants, the one-live-grant rule, expiry, or the notice paths may have shifted; verify against the invariants doc.
-->

# Grants

An individual grant records what a person is entitled to; the delivering section decides how they receive it. [Grants.md](../Grants.md) owns program configuration, issuance authority, grant states, eligibility, expiry, audit and delivery rules.

## Use Cases

- A Grants Admin or Admin creates an event's program, explains the entitlement, chooses manual or source issuance, and assigns its managers.
- A program manager selects people for a manually managed entitlement and can choose a grant-specific expiry before issuing the batch.
- A deciding section such as [Low Income](../../../Humans.LowIncome/Docs/LowIncome.md) records or revokes the entitlement through its source program, without making its operators issue the same grant by hand.
- A manager reviews a program's holders, revokes an entitlement with an optional reason, or resends a missed notice when permitted.
- A holder receives email and in-app notices and checks their own My grants card to understand what they hold and when it ends.
- A UsersAdmin, Board member or Admin reviews a person's grants in all states on their admin detail page.

## Related

[Campaigns](../../../Humans.Campaigns/Docs/features/Campaigns-feature.md) describes the older code-distribution workflow; entitlement delivery belongs to its consuming section.
