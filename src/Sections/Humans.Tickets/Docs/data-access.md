<!-- freshness:triggers
  src/Sections/Humans.Tickets/Services/**
  src/Sections/Humans.Tickets/Data/**
  src/Sections/Humans.Tickets/Section.cs
  src/Sections/Humans.Tickets.Contracts/**
-->

# Tickets — Data Access

## Tickets

Project: `src/Sections/Humans.Tickets` spans these projects: `src/Sections/Humans.Tickets` (orders, attendees,
sync orchestration, the admin surface — everything `internal
sealed`), `src/Sections/Humans.Tickets.Contracts` (the leaf:
`ITicketService`, `ITicketDiscountCodes`,
`ITicketWrite`), and
`src/Sections/Humans.TicketTailor` (the vendor adapter — the sole
implementation of the vendor port; owns no tables, publishes nothing, and
references `Humans.Tickets` directly to name the port).
`ITicketVendorService` (the vendor port itself) lives in
`src/Sections/Humans.Tickets/Contracts/`. **DbContext:** `TicketsDbContext`.
`TicketRepository`, `TicketTransferRepository` and `EventParticipationRepository` inject
`IDbContextFactory<TicketsDbContext>` directly. Owns `TicketOrders`,
`TicketAttendees`, `TicketSyncStates`, `TicketSettings`, `TicketTransferRequests`,
`EventParticipations` (`ticket_event_participations`, Users decomposition commit 13).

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

Sync orchestration and its result (`ITicketSyncService`, `TicketSyncResult`) are internal.

The read path is split: `TicketQueryService` is the **inner** read service,
registered keyed under `CachingTicketQueryService.InnerServiceKey`
(`"ticket-query-inner"`), and is wrapped by the Singleton
`CachingTicketQueryService` decorator (`Services/Stores/`).
The decorator is the registered
`ITicketManagement`, the budgeted cross-section `ITicketService`, and every
interface whose writes touch cached rows: `ITicketSyncService`, `IAttendeeContactImportService`,
and the section's `IUserDataContributor` and `IUserMerge`. Each write delegates to
its keyed inner (all keyed under the same `InnerServiceKey`) and evicts in a
`finally`; nothing outside the decorator evicts. External sections inject `ITicketService`
(`GetTicketOrdersAsync`, `GetUserTicketHoldingsAsync` and shared current-event barcode lookup)
rather than the full `ITicketManagement`. Tickets caching is entirely
`TrackedCache`-based: an orders slice (`Tickets.Orders`, warmed on startup)
and a user-holdings slice (`Tickets.UserHoldings`, lazy with a 5-minute
freshness deadline embedded in the cached value).

### TicketQueryService (Scoped, keyed `"ticket-query-inner"` — inner of CachingTicketQueryService)

Repositories: `ITicketRepository`, `ITicketTransferRepository`, `IEventParticipationRepository`.

| Table | R/W |
|-------|-----|
| TicketOrders | R/W (W: GDPR Art. 17 erasure tombstones `BuyerName`/`BuyerEmail` and stamps `PiiErasedAt`, which sync then never clears) |
| TicketAttendees | R/W (W: GDPR Art. 17 erasure tombstones `AttendeeName`/`AttendeeEmail` and stamps `PiiErasedAt`, which sync then never clears) |
| EventParticipations (`ticket_event_participations`) | R (merge-aware member history and all participation snapshots; uncached) |
| TicketSyncStates | R |
| TicketTransferRequests | R/W (R: approved transfers joined into the orders projection — void attendees carry recipient/decided-at; W: GDPR erasure scrubs receiver name/email + free-text reason/notes, via `ITicketTransferRepository.ErasePiiForUserAsync`) |

The inner service holds no cache — invalidation methods are no-ops on the
inner; `CachingTicketQueryService` intercepts. Cross-section calls via
`IBudgetService`, `ICampaignService`, `ICampaignWrite`, `IUserService`,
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
projection carries the now-stale names/emails.

`ComputeUserTicketCountAsync` matches a user's tickets by fetching the
valid attendee emails (`ITicketRepository.GetValidAttendeeEmailsAsync`) and
looking each up **in-memory** in the same verified-email → user index the
sync builds (`VerifiedEmailLookup` over `IUserService.GetAllUserInfosAsync`;
an email verified by two users maps to nobody) — no extra repository round-trip.

Email-to-user matching for ticket sync routes through
`IUserService.GetAllUserInfosAsync` (see
`TicketSyncService.BuildEmailLookupAsync`); no cross-section `UserEmails`
reads remain.

`TicketAttendees` has a `Barcode` column, synced from Ticket Tailor.
`TicketAttendeeInfo` in the cached orders projection carries `Barcode`
plus transfer detail (`TransferredToName` / `TransferredAt` for void
attendees, resolved from approved `TicketTransferRequests` via the
`ITicketTransferRepository` read in `TicketQueryService`). The admin
attendee search predicate in `TicketRepository` matches barcode alongside
name/email. The Scanner ticket card (`ScannerController`) resolves a barcode
by filtering `ITicketService.GetTicketOrdersAsync` in memory.

`TicketAttendees` also has a `CheckedInAt` column — `TicketSyncService`
syncs vendor check-ins from the TicketTailor `/check_ins` endpoint so the
onsite roster and the Gate section see gate check-ins made directly at the
vendor. `TicketAttendeeInfo` in the cached orders projection carries
`CheckedInAt` alongside `Barcode`.

### CachingTicketQueryService (Singleton, `Humans.Tickets.Services.Stores`)

| Cache | Type | Read | Write | Invalidate |
|-------|------|------|-------|------------|
| `TrackedCache<Guid, TicketOrderInfo>` (`Tickets.Orders`, warmed on startup; Ticket Tailor orders only, checkout's merged in live on read) | Per-Entity | yes | yes (warm + lazy) | own write pass-throughs: clear-all on sync, contact-import apply, GDPR erasure, merge fold |
| `TrackedCache<Guid, CachedUserTicketHoldings>` (`Tickets.UserHoldings`, lazy, 5-min freshness inside value) | Per-User | yes | yes (lazy load) | own write pass-throughs: both users on merge fold; clear-all on the rest |

Implements `ITicketManagement`, `ITicketService`, `ITicketSyncService`,
`IAttendeeContactImportService`, `IUserDataContributor`,
`IUserMerge`, `IHostedService` (its `StartAsync` warms the orders slice). Resolves
each keyed Scoped inner per-call via `IServiceScopeFactory`. Both `TrackedCache`
instances are surfaced on `/Debug/CacheStats`.
`GetDashboardStatsAsync` is a straight pass-through to the inner (compute-only,
no read-through cache).

### CachingTicketVendorService (Singleton, `Humans.Tickets.Services.Stores`)

| Cache | Type | Read | Write | Invalidate |
|-------|------|------|-------|------------|
| `TrackedCache<string, CachedVendorEventSummary>` (`Tickets.VendorEventSummary`, lazy, 15-min freshness inside value) | Per-Entity | yes | yes (lazy load) | own `GetOrdersAsync` pass-through (per event, after a successful pull) |

Implements `ITicketVendorService`. Wraps the keyed vendor-port inner, resolved via
`IServiceScopeFactory`; every other port member forwards through uncached. A
successful order pull for an event (the ticket sync's first vendor read, its only
caller) evicts that event's summary, so it is never older than the synced orders.

### TicketSyncService (Scoped, keyed — inner of CachingTicketQueryService)

Repositories: `ITicketRepository`, `ITicketTransferRepository`.

| Table | R/W |
|-------|-----|
| TicketOrders | R/W |
| TicketAttendees | R/W |
| TicketSyncStates | R/W |
| TicketSettings | R/W (the scheduled-sync switch) |
| TicketTransferRequests | W (merge reassignment of sender/receiver) |

Cache-free; the decorators evict around it (see above).
Cross-section calls via `ITicketVendorService`, `IStripeService`,
`IUserService`, `ICampaignWrite`,
`ISettingsService`, and the section's own
`IEventParticipationManagement` for participation derivation. Implements
`ITicketSyncService`, whose `ReassignAsync` the decorator fronts as the
section's `IUserMerge`. `BuildEmailLookupAsync` builds the
verified-email → user-id map by fanning out over `IUserService.GetAllUserInfosAsync`.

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
| TicketAttendees | R |

Cross-section calls via `IUserEmailService`, `IAccountProvisioningService`,
`IUserService`, `ISettingsService`,
`IAuditLogService`; records each matched attendee's participation through the section's own
`IEventParticipationManagement`. Imports attendee contact data into the system; the decorator
clears both ticket slices after `ApplyAsync`. No `IMemoryCache` directly.

### EventParticipationService (Scoped)

Repository: `IEventParticipationRepository` (Singleton, `IDbContextFactory<TicketsDbContext>`).

| Table | R/W |
|-------|-----|
| EventParticipations (`ticket_event_participations`) | R/W (W: member declaration, ticket sync, Gate admit and its undo via `ITicketWrite`, admin backfill, merge fold; a `null` `Status` is a historical cleared row) |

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
