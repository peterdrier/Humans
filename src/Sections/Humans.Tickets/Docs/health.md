# Tickets — Target Shape

## What the section does

Humans sells event tickets through each event's payment platform and retains historical Ticket
Tailor records for reporting and contact import. For current sales the ticketing team saves an event's ticketing settings (prices, capacity, child types,
donation purposes, switches for partners, companions and resale), a signed-in member buys for
themselves, their partners and their children, and a ticketing platform (Box Office, pretix or
Hi.Events) takes the money. Paid orders become issued tickets with a code, mailed to each holder
and shown on their profile. A holder who cannot come can put their ticket in the resale queue or
offer it to named people; when it sells, the holder is refunded in the evening batch after a
holding period. A holder may ask for a companion; the ticketing team approves or declines. The
team can refund, rename, void and restore tickets, look up an order or a person, and cancel a whole
event, which voids every ticket and refunds every paid order. Every night the section reconciles
its own record of money and tickets against each platform and against card payments, and says where
they disagree.

The rest of the app asks it: does this person hold a ticket and what are they holding; mint discount
codes for a campaign wave; is this code at the gate a valid ticket, and record that it was admitted. Holding a ticket becomes
the member's participation record for that event, and a member's erasure scrubs their name and email from the sales records without deleting
them.

## The shapes

| Shape | Members | Notes |
|---|---|---|
| Historical records | `TicketQueryService`, `TicketSyncState` | Stored orders and attendees feed reports. The archived import state supplies the dashboard timestamp and the vendor event for contact import. |
| "Does this human hold a ticket" | `ITicketService` (`GetTicketOrdersAsync`, `GetUserTicketHoldingsAsync`) | One projection per question; orders combine historical orders and checkout's paid or settling orders (`IsCheckout`), holdings rows are vendor tickets, and Humans-issued tickets feed only the post-event deletion hold |
| Ticketing settings | `/Tickets/Admin/Sales`, `/Tickets/Admin/Sales/Edit/{id}`, `SaveTicketingSettingsAsync`, `SetResaleOpenAsync`, `/Tickets/Admin/Platforms/{key}` | One set of ticketing settings per event; the switches live on them |
| Buy | `/Tickets/Buy`, `/Tickets/Buy/Public`, `/Tickets/Buy/Resale/{token}`, `StartCheckoutAsync`, `/Tickets/Buy/Order/{id}` | One checkout path; partners, children, VIP tickets and donations are lines on one order |
| Ticketing platforms | `ITicketingPlatform`, `ITicketingPlatformEvents`, `PlatformOrderChangedAsync`, `RefreshOrderAsync` | The port the adapter sections implement; GETs apply read-only platform status, while webhooks and reconcile also recover cancellations and refunds |
| Keep orders true | `ReconcileOpenOrdersAsync`, `TicketCheckoutReconcileJob` | One sweep: open orders, unsettled refunds, crash repair, resale queue, cancelled events |
| My tickets | `/Tickets/Buy/Mine`, `GetHeldTicketsAsync`, `<vc:issued-tickets>`, `/Tickets/Code/{token}` | Offer, withdraw, invite, cancel invite, ask for a companion |
| Resale | `OfferForResaleAsync`, `InviteBuyersAsync`, `RunResaleRefundBatchAsync`, `TicketResaleRefundJob`, `/Tickets/Admin/Sales/{id}/Resale` | Queue plus directed offers; one evening refund batch |
| Companions | `RequestCompanionAsync`, `DecideCompanionRequestAsync`, `/Tickets/Admin/Sales/{id}/Companions` | Holder asks, team decides; Admin may override |
| Team tools | `RefundAsync`, `RenameTicketAsync`, `VoidTicketAsync`, `RestoreTicketAsync`, `CancelEventAsync`, `/Tickets/Admin/Sales/Lookup`, `/Tickets/Admin/Sales/{id}/Report` | Every mutation writes the order timeline; admin actions on members audit |
| Delivery | `ITicketDelivery`, `TicketDeliveryService`, `TicketCodeImages` | Ticket mail with code image, resale and companion notices, keyed by delivery id |
| Reconciliation | `ReconcilePlatformAsync`, `ReconcilePaymentsAsync`, `TicketReconBuilder`, `TicketPaymentReconBuilder`, `TicketReconJob`, `/Tickets/Admin/Sales/Recon` | Ours vs platform and ours vs card payments, per period, with drill-down |
| Gate | `ITicketGateLookup` (`FindIssuedTicketAsync`, `GetIssuedTicketsForEventAsync`), `ITicketWrite` | Looks a code up; the Gate section owns the scan |
| Member holdings | `<vc:my-ticket-stubs>`, `<vc:ticket-holdings>`, `<vc:ticket-stub>`, `<vc:member-ticket-status>`, `<vc:guest-ticket-orders>` | One stub renderer reused by homepage and profile |
| Sales reporting | `/Tickets`, `/Tickets/Orders`, `/Tickets/Attendees`, `/Tickets/Codes`, `/Tickets/SalesAggregates`, `/Tickets/Export/*` | Lists, aggregates and CSVs from stored orders |
| Onsite and gate tooling | `/Tickets/Admin/Onsite`, `/Tickets/Admin/Gate` | One roster join, one credential rotation |
| Contact import | `/Tickets/Admin/Contacts` | Plan/apply over unmatched attendees |
| Event participation | `EventParticipationService`, `/Tickets/DeclareNotAttending`, `/Tickets/UndoNotAttending`, `<vc:onsite-chip>`, `/Tickets/Participation/Backfill` | One record per user and event |
| Vendor access | `ITicketDiscountCodes`, `ITicketVendorService` | Discount mapping stays at the boundary |
| GDPR | `IUserDataContributor` on `TicketQueryService`, `EventParticipationService` and `TicketCheckoutService` | Export plus tombstone erasure; open offers and companion requests are withdrawn |
| Caches | `CachingTicketQueryService`, `CachingTicketVendorService` | Two decorators, each evicting on its own writes |
| Health | `TicketVendorHealthCheck` | Vendor reachability probe |

## Structure

- Two ports, each implemented outside the section: `ITicketVendorService` (health and discount codes, by
  `Humans.TicketTailor`) and `ITicketingPlatform` (selling, by the BoxOffice, Pretix and
  HiEvents sections, one keyed implementation each). The section never names a platform's own
  vocabulary.
- One checkout service, split by lane into partial files (buy and refresh, tickets and resale,
  companions, team tools, admin, gate, recon), over one checkout repository and the new checkout
  tables. Pure builders turn loaded rows into reconciliation views.
- One repository for archived order and attendee rows and settings, and one for historical transfers.
- One query service behind `ITicketManagement` and `ITicketService`, wrapped once by a caching
  decorator that owns invalidation.
- Controllers per audience: buyer, code page, vendor dashboard and exports, sales admin, support
  admin, platforms, contacts, gate credential, onsite. Each translates and formats only.
- Member-facing views localized through `TicketsResource`; admin views unlocalized.

## Invariants

- Historical holdings belong to the matched attendee. Humans-issued holdings drive current ticket status and post-event deletion holds.
- Checkout holder reconciliation and Gate admissions drive live participation. See [Tickets invariants](Tickets.md#invariants) and [authorization](authorization.md) for reporting and write access.
- A member buying for themselves holds at most one adult ticket per event
  (`Services/Checkout/TicketCheckoutService.cs:286`, `Services/Checkout/TicketCheckoutService.cs:1155`).
- A paid order issues its tickets exactly once (`Services/Checkout/TicketCheckoutService.cs:1664`).
- A refund needs a paid order and never exceeds what its tickets can still be refunded, chargebacks
  included (`Services/Checkout/TicketCheckoutService.cs:776`,
  `Services/Checkout/TicketCheckoutService.cs:778`); the refund row is saved before the platform is
  called.
- A resale refund is paid only by the evening batch, only after the holding period, only while the
  buyer's order is paid with nothing refunded or charged back, and never for a cancelled event
  (`Services/Checkout/TicketCheckoutService.cs:1898`,
  `Services/Checkout/TicketCheckoutService.cs:1901`,
  `Services/Checkout/TicketCheckoutService.cs:1930`).
- An unsold-resale notice ("no refund, your ticket still admits you") goes only for an event that
  closed, never for a cancelled one (`Services/Checkout/TicketCheckoutService.cs:2051`).
- A cancelled event voids every live ticket, withdraws its offers and refunds each paid order once,
  waiting while a buyer's unpaid order holds a ticket in resale
  (`Services/Checkout/TicketCheckoutService.cs:2648`).
- An adult ticket carries at most one valid companion and one pending request
  (`Services/Checkout/TicketCheckoutService.cs:2540`).
- Erasure withdraws the member's open and reserved offers and pending companion requests
  (`Services/Checkout/TicketCheckoutService.cs:1030`).
- A reconciliation is balanced only when counts and totals match on both sides and no row that
  moved money has an issue (`Services/Checkout/TicketRecon.cs:110`).

## Seams

- **`VendorStepsJson`** is dormant until prod soak; the drop is a scheduled follow-up.
- **Manual bank transfer** as a ticketing platform is specified but not built.
- **Low income** is a separate section; ticketing holds only a placeholder for it.

## Deliberately not done

- No guest checkout: a signed-out buyer gets a sign-in link first.
- No signing or consent step anywhere in buying, holding or admitting a ticket.
- No platform keys, secrets or instance URLs editable in Humans; they stay in server config.
- No concurrency tokens on order rows; repeats are made safe by ids (delivery ids, the
  cancellation refund id) instead.
- No read-through cache on the dashboard stats.
- Paging stays on the orders, attendees and who-hasn't-bought lists, the one place the dataset is
  large enough for it to buy something.
- No volunteer-coverage figure on the dashboard; the who-hasn't-bought list is the operational answer.

## Load-bearing weirdness

- **Email matching uses `NormalizingEmailComparer`** so aliases and casing collide; raw matching
  would split one person into two.
- **Historical ticket counts fall back to verified emails** while `MatchedUserId` is unset. Checkout supplies current-event ticket status.
- **The caching decorators are Singletons wrapping Scoped or keyed inners**, because `TrackedCache`
  slices must outlive a request.
- **`TicketCheckoutService` stays one large class.** Ticket issuance, resale, refunds, companions, the
  team's exceptions and event cancellation all write checkout tickets, which feed the holdings cache
  (one writer per cached graph), and share the order refresh, the timeline and the refund core; only
  the read-only gate lookup (`TicketGateLookup`) and platform reconciliation (`TicketReconService`)
  split out cleanly.
- **The reconcile sweep does everything in one pass with a time budget on cancellation**, because
  one job on one server is the whole concurrency story; each step is safe to repeat.
- **Resale refunds wait for the evening batch** so a buyer's chargeback or refund within the holding
  period holds the holder's resale refund back instead of paying twice.
- **`TicketRepository` and `TicketTransferRepository` are Singletons** over a context factory while the
  services are Scoped.
- **The Scanner gate card builds `TicketStubInfo` itself** to show the scanned attendee's Early Entry,
  not the operator's; every holder-facing surface goes through `TicketStubInfo.From`.
- **The gate-terminal account is a real user with no roles** and a rotating password.
- **Contact import re-queries at apply time**, to recheck matches, erased rows and the selected records.

## History

| Run | Date | Headline | PR |
|---|---|---|---|
| section-doctor | 2026-09-05 | First doctoring: invariant doc rebuilt against the code, narration purged, dead resx keys cut, sync-cursor test pinned | peterdrier/Humans#1589 |
| section-doctor | 2026-10-05 | Dashboard computes and docs describe only what `/Tickets` renders; view model renders the service DTOs | peterdrier/Humans#1905 |
| section-doctor | 2026-11-21 | Target covers Humans' own ticket sales; a cancelled event no longer tells resale sellers there is no refund | peterdrier/Humans#2556 |
