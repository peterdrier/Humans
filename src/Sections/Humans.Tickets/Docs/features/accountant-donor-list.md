<!-- freshness:triggers
  src/Sections/Humans.Tickets/Controllers/TicketController.cs
  src/Sections/Humans.Tickets/Services/TicketQueryService.cs
  src/Sections/Humans.Tickets/Data/TicketRepository.cs
-->
<!-- freshness:flag-on-change
  Donor disclosure authorization, donation selection, CSV shape or export audit changed.
-->

# Accountant Donor List

Acountax needs the donations recorded through ticketing to reconcile the accountant report. Humans can distinguish a ticket's donation portion from ticket income and a separate donation, and retains the buyer context needed for that disclosure.

## Operator Journeys

- An Admin opens Sales Aggregates and downloads Ticketing Donations for the accountant.
- An order with both a VIP premium and a separate donation contributes distinct rows; paid Humans orders contribute their donation lines using the receipt reference.
- Board can inspect the export audit, while TicketsAdmin and Board roles alone cannot download this personal-data file.

## Disclosure Contract

[Ticket routing](../Tickets.md#routing) owns the Admin-only endpoint, CSV contents and export audit. [Tickets invariants](../Tickets.md#invariants) and [donation ordering](../Tickets.md#cross-section-dependencies) own the selection, retained financial records and stable date ordering. The role and columns were explicit disclosure decisions, rather than defaults of a generic export.

## Related

- [Ticket Delivery](ticket-delivery.md)
- [Ticket authorization](../authorization.md)
- Implemented in peterdrier/Humans#1872
