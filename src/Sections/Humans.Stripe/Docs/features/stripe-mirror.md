<!-- freshness:triggers
  src/Sections/Humans.Stripe/Services/StripeMirrorService.cs
  src/Sections/Humans.Stripe/Services/StripeMirrorClient.cs
  src/Sections/Humans.Stripe/Controllers/StripeController.cs
  src/Sections/Humans.Stripe/Views/Stripe/**
  src/Sections/Humans.Stripe/Jobs/StripeMirrorSyncJob.cs
-->
<!-- freshness:flag-on-change
  Mirror coverage, operator reporting journeys, search or read/sync authorization changed.
-->

# Stripe mirror

Finance operators and the Board inspect a read-only mirror of Stripe accounts before deciding what to book into Holded. It supports finding a buyer's payment, matching payouts to the bank and understanding funds held back as reserves.

## Operator Journeys

- Compare each configured account's Stripe balance with the mirrored ledger, and inspect its sync status, charges, fees, refunds, payouts and retained funds.
- Search transactions by buyer, order reference or Stripe identifier; filter by account, type or payout and open a transaction's full detail.
- Inspect automatic-payout contents and discrepancies, while recognizing that manual payouts have no linked transaction list.
- Review risk-reserve history separately from the minimum balance held around a payout.
- A Finance administrator refreshes the mirror with Sync now; Board members can read the screens without triggering a sweep.

For example, a Finance administrator starts a refresh for two accounts. One fetch fails and the other completes. The first retains its previous snapshot and the second can show new transactions. Check each account's sync status before comparing the ledger. A stale snapshot alone cannot establish a discrepancy. A Board reader can report the gap to the administrator.

## Functional Contract

[Stripe's mirror invariants](../Stripe.md#invariants) own account replacement, failure handling, financial-field validation, attribution, currency treatment and screen behavior. [Configuration](../Stripe.md#configuration) owns the account list and keys; account IDs are not duplicated here. [Actors and roles](../Stripe.md#actors--roles) and [negative access rules](../Stripe.md#negative-access-rules) own read/sync permissions and the absence of an operator bulk export.

The mirror performs reads only: it neither books into Holded nor binds buyers to Humans members. Other Stripe connector operations, such as Store checkout creation, are outside this mirror feature. [GDPR](../Stripe.md#gdpr) defines the financial-record export and retention behavior.
