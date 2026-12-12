<!-- freshness:triggers
  src/Sections/Humans.Tickets/Services/**
  src/Sections/Humans.Tickets/Data/**
  src/Sections/Humans.Tickets/Section.cs
  src/Sections/Humans.Tickets.Contracts/**
-->

# Tickets — Data Access

## Tickets

Project: `src/Sections/Humans.Tickets` owns orders, attendees and the ticketing admin surface.
`Humans.Tickets.Contracts` exposes `ITicketService`, `ITicketDiscountCodes` and `ITicketWrite`.
`Humans.TicketTailor` implements vendor health and discount-code generation and owns no tables.
`ITicketVendorService` (the vendor port itself) lives in
`src/Sections/Humans.Tickets/Contracts/`. **DbContext:** `TicketsDbContext`.
`TicketRepository`, `TicketTransferRepository` and `EventParticipationRepository` inject
`IDbContextFactory<TicketsDbContext>` directly. Owns `TicketOrders`,
`TicketAttendees`, `TicketSyncStates`, `TicketSettings`, `TicketTransferRequests`,
`EventParticipations` (`ticket_event_participations`), and the native checkout tables listed below.

The section's public surface is small: `ITicketService` (no `SurfaceBudget` pinned; adds
`GetParticipationsAsync` / `GetAllParticipationsAsync`), `ITicketDiscountCodes`,
`ITicketWrite` (`RecordParticipationAsync`, Gate's admit; `UndoCheckInAsync`, Gate's undo). `TicketDashboardDtos` is `internal`. Campaigns' grant waves call `ITicketDiscountCodes.GenerateAsync`
(in the application's own `TicketDiscountCodeRequest`/`TicketDiscountKind`
vocabulary — `TicketVendorGateway` in `Humans.Tickets` maps that to the
port's `DiscountCodeSpec`/`DiscountType` at the edge). `TicketVendorPortArchitectureTests`
pins that only `Humans.Tickets` may inject `ITicketVendorService`,
its own `TicketVendorHealthCheck` included. `TicketStubViewComponent` lives in the
section's own `Contracts/` folder — its model names Tickets DTOs, so it
can't live in `Humans.UI`.

The read path is split: `TicketQueryService` is the **inner** read and archive maintenance service,
registered keyed under `CachingTicketQueryService.InnerServiceKey`
(`"ticket-query-inner"`), and is wrapped by the Singleton
`CachingTicketQueryService` decorator (`Services/Stores/`).
The decorator is the registered
`ITicketManagement`, the budgeted cross-section `ITicketService`, and every
interfaces whose writes touch cached ticket rows: `IAttendeeContactImportService`,
`IUserDataContributor` and `IUserMerge`. Each write delegates to
its keyed inner (all keyed under the same `InnerServiceKey`) and evicts in a
`finally`. Native checkout invalidates holdings through the decorator when a holder gains an issued ticket. External sections inject `ITicketService`
(`GetTicketOrdersAsync`, `GetUserTicketHoldingsAsync` and shared current-event barcode lookup)
rather than the full `ITicketManagement`. Tickets caching is entirely
`TrackedCache`-based: an orders slice (`Tickets.Orders`, warmed on startup)
and a user-holdings slice (`Tickets.UserHoldings`, lazy with a 5-minute
freshness deadline embedded in the cached value).

### TicketQueryService (Scoped, keyed `"ticket-query-inner"` — inner of CachingTicketQueryService)

Repositories: `ITicketRepository`, `ITicketTransferRepository`, `IEventParticipationRepository`.

| Table | R/W |
|-------|-----|
| TicketOrders | R/W (GDPR tombstones buyer name and email and stamps `PiiErasedAt`. Account merge reassigns the matched user.) |
| TicketAttendees | R/W (GDPR tombstones attendee name and email and stamps `PiiErasedAt`. Account merge reassigns the matched user.) |
| EventParticipations (`ticket_event_participations`) | R (merge-aware member history and all participation snapshots; uncached) |
| TicketSyncStates | R (archived dashboard timestamp) |
| TicketSettings | R/W (post-event hold days) |
| TicketTransferRequests | R/W (R: approved transfers joined into the orders projection — void attendees carry recipient/decided-at; W: GDPR erasure scrubs receiver name/email + free-text reason/notes, via `ITicketTransferRepository.ErasePiiForUserAsync`. Account merge reassigns sender and receiver.) |

The inner service holds no cache — invalidation methods are no-ops on the
inner; `CachingTicketQueryService` intercepts. Cross-section calls via
`ICampaignService`, `IUserService`,
`IUserEmailService`, `ITeamService` (read-split surface),
`ISettingsService`, `IGovernanceService` (membership tier column on the ticket-holder rows),
`IAuditLogService` (one entry per attendee / order export), plus `IClock`. Carries the GDPR export/erasure bodies
(`ContributeForUserAsync`, `EraseForUserAsync` on `ITicketManagement`) and the
static `Erasure` table; the decorator fronts them as the section's one
`IUserDataContributor`. `EraseForUserAsync` erases via
`ITicketRepository.EraseUserPiiAsync` +
`ITicketTransferRepository.ErasePiiForUserAsync` (order/attendee/transfer rows
stay as sales/chain-of-custody records — Código de Comercio Art. 30, Ley
58/2003 Art. 66, GDPR Art. 17(3)(b) — only identifiers are tombstoned); the
decorator then clears both slices, since the warmed `Tickets.Orders`
projection carries the now-stale names/emails. Reads `ITicketCheckoutService` for native checkout reporting and holdings. Order, attendee and transfer reassignment share one transaction.

`ComputeUserTicketCountAsync` matches a user's tickets by fetching the
valid attendee emails (`ITicketRepository.GetValidAttendeeEmailsAsync`) and
looking each up **in-memory** in the verified-email → user index (`VerifiedEmailLookup` over `IUserService.GetAllUserInfosAsync`;
an email verified by two users maps to nobody) — no extra repository round-trip.

`TicketAttendees` has a `Barcode` column for stored Ticket Tailor barcodes.
`TicketAttendeeInfo` in the cached orders projection carries `Barcode`
plus transfer detail (`TransferredToName` / `TransferredAt` for void
attendees, resolved from approved `TicketTransferRequests` via the
`ITicketTransferRepository` read in `TicketQueryService`). The admin
attendee search predicate in `TicketRepository` matches barcode alongside
name/email. The Scanner ticket card (`ScannerController`) resolves a barcode
by filtering `ITicketService.GetTicketOrdersAsync` in memory.

`TicketAttendeeInfo` carries the historical `CheckedInAt` scan timestamp alongside `Barcode`. Current admissions use Gate's records.

### CachingTicketQueryService (Singleton, `Humans.Tickets.Services.Stores`)

| Cache | Type | Read | Write | Invalidate |
|-------|------|------|-------|------------|
| `TrackedCache<Guid, TicketOrderInfo>` (`Tickets.Orders`, warmed on startup; Ticket Tailor orders only, checkout's merged in live on read) | Per-Entity | yes | yes (warm + lazy) | own write pass-throughs: clear-all on contact-import apply, GDPR erasure and merge fold |
| `TrackedCache<Guid, CachedUserTicketHoldings>` (`Tickets.UserHoldings`, lazy, 5-min freshness inside value) | Per-User | yes | yes (lazy load) | own write pass-throughs: both users on merge fold; clear-all on hold change, contact-import apply and GDPR erasure |

Implements `ITicketManagement`, `ITicketService`,
`IAttendeeContactImportService`, `IUserDataContributor`,
`IUserMerge`, `IHostedService` (its `StartAsync` warms the orders slice). Resolves
each keyed Scoped inner per-call via `IServiceScopeFactory`. Both `TrackedCache`
instances are surfaced on `/Debug/CacheStats`.
`GetDashboardStatsAsync` is a straight pass-through to the inner (compute-only,
no read-through cache).

### CachingTicketVendorService (Singleton, `Humans.Tickets.Services.Stores`)

| Cache | Type | Read | Write | Invalidate |
|-------|------|------|-------|------------|
| `TrackedCache<string, CachedVendorEventSummary>` (`Tickets.VendorEventSummary`, lazy, 15-min freshness inside value) | Per-Entity | yes | yes (lazy load) | 15-minute expiry |

Implements `ITicketVendorService` over the keyed adapter. Health probes read the cached event summary. Discount-code generation passes through uncached.

Tickets is also read from the outside by `TicketingBudgetService`, which
consumes `ITicketService.GetTicketOrdersAsync` to build the budget's
ticketing actuals. It is a Budget service and is documented in
[Budget's map](../../Humans.Budget/Docs/data-access.md).

### TicketsEmails (Scoped, internal)

No repository. Pure builder — reads `TicketsResource`, writes nothing.
Returns `EmailMessage` values for checkout, delivery and resale to pass to
`IEmailService.SendAsync`. Member-facing copy is localized in the
recipient's preferred language. No DB access, no cache.

### TicketsEmailPreviews (Scoped)

No repository. Read-only gallery contributor (`IEmailPreviewContributor`,
`Section.cs:70`) — builds one sample per template via `TicketsEmails` for
`/Email/EmailPreview`. No DB access, no cache.

### TicketingPreferenceLock (Scoped)

No repository. Email's `ICommunicationPreferenceLock` fan-out: reports Ticketing as
locked for a human whose `ITicketService.GetUserTicketHoldingsAsync` has an attendee
match. No DB access; reads the cached holdings.

### AttendeeContactImportService (Scoped, keyed — inner of CachingTicketQueryService)

Repository: `ITicketRepository`.

| Table | R/W |
|-------|-----|
| TicketAttendees | R/W (preview unmatched attendees and attach matched users on apply) |
| TicketSyncStates | R (last imported vendor event) |

Cross-section calls use `IUserEmailService`, `IAccountProvisioningService`, `IUserService` and
`IAuditLogService`. The decorator clears both ticket slices after `ApplyAsync`.

### EventParticipationService (Scoped)

Repository: `IEventParticipationRepository` (Singleton, `IDbContextFactory<TicketsDbContext>`).

| Table | R/W |
|-------|-----|
| EventParticipations (`ticket_event_participations`) | R/W (W: member declaration, checkout holder reconciliation, Gate admit and its undo via `ITicketWrite`, admin backfill, merge fold; a `null` `Status` is a historical cleared row) |

Implements the internal `IEventParticipationManagement` (and so `ITicketWrite`),
`IUserDataContributor` (slice `EventParticipations`, retained on erasure) and
`IUserMerge`. Participation reads belong to `TicketQueryService` through the same repository;
its `ITicketService.GetParticipationsAsync` resolves merged ids through `IUserService`,
and both participation read methods remain uncached through the decorator.
The export contributor reads through `ITicketService`; writes and retention policy stay here.
Audit calls use `IAuditLogService` (`ParticipationBackfilled`). No cache.

### UserParticipationBackfillService (Scoped)

No repository. Parses the `/Tickets/Participation/Backfill` CSV and calls
`IEventParticipationManagement.BackfillParticipationsAsync`; the active event comes from
`ISettingsService`. No cache.

### OnsiteRosterService (Scoped)

No repository. "Who's onsite" roster orchestrator. Pure read
orchestration over `ITicketService` (this year's onsite
participations), `IUserService`, `ICampService`, `ITeamService`,
`ISystemRoleService` (the controller resolves the active year via
`ISettingsService`). Implements
`IOnsiteRosterService`, `IApplicationService`. No direct DB access, no cache.

`TicketQueryService.GetUserTicketHoldingsAsync` applies the attendee-only ownership predicate directly;
the buyer never supplies ownership for an unmatched attendee.

### GateTerminalAccountSeeder (Scoped)

No repository, no `IApplicationService`-derived interface (plain class, not
part of the verifier's service inventory). Provisions and manages the shared
gate-terminal account (`SystemUserIds.GateTerminal` — a real `User` row, not
a person) the first time a ticket admin sets its password from
`/Tickets/Admin/Gate`. Creates the account
via `IAccountProvisioningService.CreateAccountAsync`, sets the password through
`IUserSignInService`, saves its profile through Users' canonical
`IProfileEditorService.SaveProfileAsync`, marks it fake via Users'
`IUserWrite.MarkFakeAsync` (keeping it out of the Consent Admin review
queue), and logs via `IAuditLogService`. Users refreshes its own `UserInfo`
entry on the create and the profile save. No direct
DB or cache access of its own — every mutation goes through another
section's public service surface.

### TicketVendorGateway (Scoped)

No repository. Thin design-rules-compliant facade over `ITicketVendorService` (the
vendor port, `src/Sections/Humans.Tickets/Contracts/`). Implements `ITicketDiscountCodes` (`Humans.Tickets.Contracts`) so cross-section callers
(`CampaignService`'s discount-code grant waves) depend on the section's own
leaf rather than the raw vendor port. No DB access, no cache in this gateway.

### TicketCheckoutService (Scoped, `Services/Checkout/`)

Repository: `ITicketCheckoutRepository`.

| Table | R/W |
|-------|-----|
| ticket_sales_events | R/W (ticketing settings per event: save, open/close) |
| ticket_checkout_orders | R/W (start, platform status, paid claim, merge, erasure) |
| ticket_checkout_refunds | R/W |
| ticket_checkout_order_events | W (append-only), R (order history) |
| ticket_checkout_tickets | R/W (issue, holder change, resale, void) |
| ticket_resale_offers | R/W |
| ticket_companion_requests | R/W |

The in-house checkout lane. Implements `ITicketCheckoutService` (which carries
`ITicketingPlatformEvents`, the callback surface each platform adapter calls),
`IUserDataContributor` (slices `TicketCheckoutOrders`, `TicketCheckoutTickets`,
`TicketResaleOffers`; erasure scrubs PII via `ErasePiiForUserAsync`) and `IUserMerge`.
Payment runs through every registered `ITicketingPlatform` (the BoxOffice, HiEvents and Pretix adapter sections);
issued tickets hand off to `ITicketDelivery`. Cross-section calls via `IGrantService`
(active grants), `ISettingsService`, `IUserService`, `IAccountProvisioningService`
(find-or-create buyer by email), `IUserEmailService`, `ICommunicationPreferenceService` /
`ICommunicationPreferenceWrite`, `IEmailService` (messages built by `TicketsEmails`),
Gate's `IGateAdmissions` (a ticket already admitted, or with an admitted companion, cannot be offered for resale) and
`IAuditLogService`, plus `IClock`. Rules come from `ITicketRulesSource`
(`GitHubTicketRulesSource`, Singleton, `IMemoryCache` key `tickets:rules:{folder}`).
Evicts holder entries on `CachingTicketQueryService` via `InvalidateHoldings` after holder
changes. No `IMemoryCache` of its own.

### TicketGateLookup (Scoped, `Services/Checkout/`)

Repository: `ITicketCheckoutRepository`. Serves `ITicketGateLookup` to Gate, live with no cache.

| Table | R/W |
|-------|-----|
| ticket_sales_events | R |
| ticket_checkout_tickets | R (by barcode, by event, parent ticket) |

Maps issued tickets to `IssuedTicketInfo`: a child enters with its adult's holder, and a ticket
in an open resale offer is not valid at the gate while the event can still sell. `IClock` only;
no cross-section calls.

### TicketReconService (Scoped, `Services/Checkout/`)

Repository: `ITicketCheckoutRepository`.

| Table | R/W |
|-------|-----|
| ticket_sales_events | R |
| ticket_checkout_orders | R |
| ticket_checkout_refunds | R |
| ticket_checkout_tickets | R |

Implements `ITicketReconService`: platform health checks and the order/refund reconciliation
of Humans' checkout rows against each `ITicketingPlatform`'s own records, for the recon page
and `TicketReconJob`. Outside production the platforms are treated as a shared account. No
writes, no cross-section service calls, no cache.

---
### TicketCheckoutRepository (Singleton)

`ITicketCheckoutRepository` over `IDbContextFactory<TicketsDbContext>`: `ticket_sales_events`,
`ticket_checkout_orders`, `ticket_checkout_refunds`, `ticket_checkout_order_events` (append-only), `ticket_checkout_tickets`, `ticket_resale_offers`, `ticket_companion_requests`. Updates load the
tracked row and copy values in, because the jsonb owned lists cannot be attached detached. `TryClaimPaidAsync` is a conditional `ExecuteUpdate`, and `AddTicketsAsync` returns false on the (`OrderId`, `LineIndex`) unique violation, so concurrent fulfilment issues once. `TicketCheckoutService` is its only writer; `TicketReconService` and `TicketGateLookup` read it. Delivery and the donor list read through `ITicketCheckoutService`. Holder lookups load the
whole orders table and filter the jsonb lines in memory.
