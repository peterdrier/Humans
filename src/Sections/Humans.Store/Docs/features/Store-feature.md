<!-- freshness:triggers
  src/Sections/Humans.Store/**
  src/Sections/Humans.Stripe/Contracts/**
  src/Sections/Humans.Holded/Contracts/**
  src/Sections/Humans.Camps/Contracts/**
  src/Sections/Humans.Teams.Contracts/**
-->
<!-- freshness:flag-on-change
  Store catalog/order journeys, payment and invoice operations, reporting or implementation status changed.
-->

# 30 — Store

Camp Leads build a running tab for infrastructure and services, pay incrementally, and receive a consolidated factura. Department orders reuse the catalog to record non-billable internal demand. Orders belong to their camp season or department; acting-user IDs record provenance.

## User Stories

### US-30.1: Manage the Store Catalog (StoreAdmin)
Publish, edit or deactivate products for the event year. Set pricing, deposits, VAT, ordering deadlines and accounting mappings, and inspect a product's price history. Deactivation prevents new purchases while retaining existing order history.

### US-30.2: Build a Camp's Running Tab (Camp Lead)
Open the season's order, add or remove products while permitted, maintain billing details and follow its payments and balance. Open orders follow current catalog prices; invoice issuance freezes the effective prices. Department coordinators use their separate, non-billable team-order path.

### US-30.3: Pay Online via Stripe Checkout (Camp Lead)
Pay an outstanding camp-order balance through hosted Stripe Checkout. Repeated clicks reuse the current attempt where possible; pending settlement receives feedback instead of opening another payment. Webhook processing or operator reconciliation brings Stripe's recorded outcome into the order ledger.

### US-30.4: Record Deposit Returns and Refunds (Store admin)
Credit a returned deposit against the camp order. FinanceAdmin/Admin records bank transfers and write-offs, or books a refund already sent through Stripe's dashboard, including the read-back action. Humans does not initiate Store refunds or payouts.

### US-30.5: Issue the Consolidated Factura (Treasurer)
A Store administrator finalizes an eligible camp order, issues its Holded document and follows booking/sending status. Retry a recoverable issuance or booking failure using the same order; a state requiring manual review stays visible for the operator to resolve.

### US-30.6: Treasury Sync (Background)
**Unbuilt proposal:** match Holded bank movements against outstanding bank-transfer payments and flag unmatched entries for Treasurer review. Store has no treasury-sync job or cursor. Any future implementation would read the bank-movement feed through its owning section's public interface; this story does not describe shipped automation.

### US-30.7: Admin Aggregate Summary (StoreAdmin / FinanceAdmin / Admin)
Choose a year and compare counterparty orders, product demand and the quantity cross-tab. Filter camp orders by payment status and drill into an order. Team demand remains visible without treating teams as owing payments; Board also has read access under the canonical policy.

### US-30.8: Repair Legacy Rows (Store admin)
Review zero-year orders or payments missing their string method name on the corresponding admin repair pages. Confirm the proposed repair to populate those values with per-row audit records.

## Functional Contract

[Store invariants](../Store.md#invariants) owns live pricing, authorization deadlines, balances, checkout attempts, webhook ingestion, reconciliation, invoice recovery and booking. The same document's [data model](../Store.md#data-model), [actors](../Store.md#actors--roles), [routing](../Store.md#routing) and [settings](../Store.md#settings) are authoritative.

[Stripe's configuration](../../../Humans.Stripe/Docs/Stripe.md#configuration) owns connector keys and preview-webhook registration. [Store's Stripe connector notes](../Store.md#stripe-connector) describe how the order flow consumes it.

## Related Sections

- [Camps](../../../Humans.Camps/Docs/Camps.md)
- [Stripe](../../../Humans.Stripe/Docs/Stripe.md)
- [Finance](../../../Humans.Finance/Docs/Finance.md)
