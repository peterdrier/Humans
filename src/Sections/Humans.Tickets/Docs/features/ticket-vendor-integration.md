<!-- freshness:triggers
  src/Sections/Humans.Tickets/Services/TicketSyncService.cs
  src/Sections/Humans.Tickets/Services/TicketQueryService.cs
  src/Sections/Humans.Tickets/Controllers/TicketController.cs
  src/Sections/Humans.Tickets/ViewComponents/MemberTicketStatusViewComponent.cs
  src/Sections/Humans.TicketTailor/**
  src/Sections/Humans.Onboarding/Controllers/WelcomeController.cs
-->
<!-- freshness:flag-on-change
  Legacy vendor sync, ticket-accounting reports, member ticket status or post-purchase routing changed.
-->

# 24. Ticket Vendor Integration

TicketTailor served the 2026 event. Its Tickets-owned mirror gives operators sales, attendee and accounting views, enriched with Stripe fees and Campaigns redemption information. [Checkout](checkout.md) describes the separate Humans purchase flow used for 2027; it does not replace the legacy mirror's records.

## Operator and Member Journeys

### Inspect sales and attendees
TicketsAdmin, Board and Admin inspect the dashboard, search/filter orders and attendees (including barcodes), follow campaign-code redemptions, and drill into unmatched or unpaid records. Mutation and export rights follow their individual policies rather than the read role alone.

### Refresh the mirror
Authorized operators trigger incremental sync; global Admin can request a full re-sync. The scheduled job follows configured timing. Inspect a reported failure and retry through the same sync path.

### Reconcile accounting reports
Compare weekly, quarterly and monthly views, donation/VIP splits, VAT, fees and net revenue. Inspect ticket-type face value separately from gross receipts, and use the appropriate audited accountant/donor export.

### Follow a member's ticket status
Members see their own ticket holdings and the applicable buy/non-attendance actions. A buyer who bought only for others is not treated as the holder. A post-purchase visitor to `/Welcome` follows Onboarding's sign-in/shift guidance.

## Functional Contracts

- [Tickets invariants](../Tickets.md#invariants) owns paid/live inclusion, VIP/VAT calculations, fee buckets, dashboard and member-card behavior.
- [Data model](../Tickets.md#data-model), [routing](../Tickets.md#routing), [roles](../Tickets.md#actors--roles), [triggers](../Tickets.md#triggers) and [architecture](../Tickets.md#architecture) own mirror entities, sync/cache boundaries, exports and configuration.
- [TicketTailor](../../../Humans.TicketTailor/Docs/TicketTailor.md) owns vendor authentication, paging, check-in normalization, discount writes and the non-production stub.
- [Stripe](../../../Humans.Stripe/Docs/Stripe.md) owns payment-method and fee enrichment reads.
- [Onboarding routing](../../../Humans.Onboarding/Docs/Onboarding.md#routing) owns `/Welcome`, including its active/non-active redirects and Tour link.

## Related Features

- [Campaigns](../../../Humans.Campaigns/Docs/features/Campaigns-feature.md)
- [Event Participation](event-participation.md)
- [Accountant Donor List](accountant-donor-list.md)
