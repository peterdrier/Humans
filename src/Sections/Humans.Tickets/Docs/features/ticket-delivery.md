<!-- freshness:triggers
  src/Sections/Humans.Tickets/Services/Delivery/**
  src/Sections/Humans.Tickets/Services/TicketsEmails.cs
  src/Sections/Humans.Tickets/Controllers/TicketCodeController.cs
  src/Sections/Humans.Tickets/Views/Tickets/Buy/Mine.cshtml
  src/Sections/Humans.Tickets/ViewComponents/IssuedTicketsViewComponent.cs
-->
<!-- freshness:flag-on-change
  Holder ticket/receipt journeys, QR delivery, delayed invitations, recovery or operator resend changed.
-->

# Ticket delivery (2027)

Each named holder needs a barcode ticket they can find at the gate. Humans emails that ticket and keeps it available in My Tickets, separately from the buyer's receipt.

## Holder, Buyer and Operator Journeys

- A named holder receives their ticket; a child without an address rides on the adult's message. Open the ticket again at `/Tickets/Buy/Mine` or in profile ticket holdings.
- The buyer receives an order-reference receipt, including for a donation-only purchase. It separates ticket VAT from donations and is labelled a receipt rather than an invoice.
- Two days later, an eligible holder receives an invitation to complete their profile and choose a shift, subject to VolunteerUpdates preferences.
- Buyers and holders receive the applicable payment-ended, resale, corrected-ticket or event-cancellation notice when their order/ticket takes that path.
- TicketsAdmin/Admin can resend a paid order with live tickets from its admin page, creating a fresh ticket/receipt send without another volunteer invitation.

## Functional Contract

[Tickets triggers](../Tickets.md#triggers) owns template categories, recipients, language, stable delivery IDs, timeline/audit entries and resend behavior. [Tickets' checkout/delivery contract](../Tickets.md) owns recovery and QR rendering; [routing](../Tickets.md#routing) owns the anonymous protected-code image and admin resend endpoints.

[The donor export](accountant-donor-list.md) includes paid Humans donation lines using the same receipt reference. Ticket delivery has no PDF attachment, and Humans does not collect a donor tax ID for donation certificates.

## Related

- [Checkout](checkout.md)
- [Checkout design record](../2026-11-20-checkout-design.md)
