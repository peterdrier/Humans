# TicketTailor — target shape

## What the section does

The application's only conversation with the Ticket Tailor ticketing service. It answers
Tickets' questions — which orders, issued tickets and gate check-ins changed since a moment,
and how an event's capacity stands — and carries out the one instruction Tickets still gives
it: mint discount codes for a campaign.

Outside Production it substitutes a deterministic in-memory event so every other environment
runs the same sync, dashboard and campaign code against a realistic dataset without a vendor
account. It stores nothing, caches nothing, and talks to nobody but Tickets and Ticket Tailor.

## The shapes

| Shape | Port methods | Vendor side | What the section adds |
|---|---|---|---|
| Changed-since list | `GetOrdersAsync`, `GetIssuedTicketsAsync`, `GetCheckInsAsync` | `GET /orders`, `/issued_tickets`, `/check_ins` — cursor-paged | One page walk for all three: `starting_after=<last id>` until `links.next` is null, at most 500 pages, each page timed alone, a malformed walk thrown rather than truncated; maps cents to euros; orders: discount code, discount and donation amounts from line items; tickets: attendee email from the "Email" custom question; check-ins: net quantity per ticket, earliest positive scan |
| Snapshot read | `GetEventSummaryAsync` | `GET /events/{id}` | Capacity from `ticket_groups.max_quantity` (fallback `ticket_types.quantity_total`) |
| Discount codes | `GenerateDiscountCodesAsync` | form-encoded `POST /discounts` | `NOBO-` prefixed codes; percentage (`price_percent`) vs fixed amount (`price`, cents); optional `expires` (Unix seconds) |

## Structure

- `Section.cs` — the environment switch: Production binds the HTTP client, anything else the
  stub plus placeholder settings. Both under Tickets' keyed inner-service key; the unkeyed port
  and its caching decorator are Tickets' own registration.
- `Services/TicketTailorService.cs` — the client: the port methods around one private page
  walk, every request sent through `ApiClientBase`'s one send path, then the private mapping
  helpers, then the wire records it deserializes. One naming mechanism for the wire shape (the
  snake_case policy).
- `Services/StubTicketVendorService.cs` — the fixture: a lazily built, process-wide sample
  event.
- `Docs/` — the invariant doc (`TicketTailor.md`), the data-access map, this target, the
  section debt ledger.
- `Contracts/` — deliberately empty (the port is Tickets'); a README says so.
- `tests/Humans.TicketTailor.Tests` — a read-side and a discount-code client test class over a
  single request-capturing handler and one service factory; a stub dataset test; a registration test for the environment switch;
  the port-signature test.

## Invariants

- The environment name decides the binding, never the presence of a key: only an exactly
  `Production` host environment binds `TicketTailorService`; every other value, or none,
  binds `StubTicketVendorService` (`src/Sections/Humans.TicketTailor/Section.cs:27`).
- Outside Production `TicketVendorSettings.EventId` and `ApiKey` are filled with placeholders
  when empty, so `IsConfigured` is true and Tickets' sync runs against the fixture
  (`src/Sections/Humans.TicketTailor/Section.cs:40`).
- The Basic auth header is set only when `ApiKey` is non-empty
  (`src/Sections/Humans.TicketTailor/Services/TicketTailorService.cs:40`).
- Every list read pages until `links.next` is null
  (`src/Sections/Humans.TicketTailor/Services/TicketTailorService.cs:184`); missing data or
  links, an item without an id, and an empty page that still links onward each throw
  `HttpRequestException` (`src/Sections/Humans.TicketTailor/Services/TicketTailorService.cs:174`),
  as do a repeated cursor and a walk past the 500-page cap (`src/Humans.Base/Http/ApiClientBase.cs:129`),
  so a broken walk never returns a partial list.
- Each page is timed on its own under the public method's name, never the whole walk
  (`src/Sections/Humans.TicketTailor/Services/TicketTailorService.cs:160`).
- Orders and issued tickets filter on `updated_at.gte`; check-ins filter on `created_at.gte`
  (upload time, not scan time) so a late-uploaded offline scan is never skipped
  (`src/Sections/Humans.TicketTailor/Services/TicketTailorService.cs:134`).
- A check-in is reported only when a ticket's net quantity across records is positive; its
  time is the earliest positive record's `check_in_at`, falling back to `created_at`
  (`src/Sections/Humans.TicketTailor/Services/TicketTailorService.cs:280`).
- Attendee email is the answer to the custom question whose text is exactly `Email`,
  else the ticket's top-level email
  (`src/Sections/Humans.TicketTailor/Services/TicketTailorService.cs:366`).
- Money crosses the boundary in euros: vendor cents divided by 100 on the way in
  (`src/Sections/Humans.TicketTailor/Services/TicketTailorService.cs:91`), monetary discount
  values multiplied by 100 on the way out
  (`src/Sections/Humans.TicketTailor/Services/TicketTailorService.cs:235`).
- An order without a total, status, EUR currency or creation time throws rather than being
  mapped with invented values
  (`src/Sections/Humans.TicketTailor/Services/TicketTailorService.cs:72`).
- A missing event body, name or issued-ticket count throws rather than reporting an unnamed or
  zero-sold event (`src/Sections/Humans.TicketTailor/Services/TicketTailorService.cs:204`).
- Every method throws `HttpRequestException` on failure, with the response's status code where
  there was one (`src/Sections/Humans.TicketTailor/Services/TicketTailorService.cs:57`).
- Both implementations are `internal` — the HUM0034 analyzer keeps every type outside
  `Contracts/` internal (`src/Sections/Humans.TicketTailor/Services/TicketTailorService.cs:19`) —
  so only `Section.Register` binds them; only Tickets injects the port, and the port has this
  live/stub pair plus Tickets' caching decorator as its implementations
  (`tests/Humans.Web.Tests/Architecture/TicketVendorPortArchitectureTests.cs`).
- The stub dataset is deterministic: the first order is `peter@nobodies.team`; every paid
  order holds one or two valid tickets and every non-paid order one void ticket; check-ins
  fall on 2026-07-08; incremental syncs (`since` set) return no tickets and no check-ins
  (`src/Sections/Humans.TicketTailor/Services/StubTicketVendorService.cs:51`). Exact totals
  are the tests' to own.

## Seams

- The 2027 vendor swap: this project is deleted and `Humans.<NewVendor>` added; nothing in
  Tickets or any consumer changes. Every item here is shaped by keeping that true.

## Deliberately not done

- No caching here: the event-summary cache is Tickets' `CachingTicketVendorService`, beside
  the port, so a vendor swap keeps it.
- No retry or backoff in the client: Tickets owns the retry decision, and a discount-code
  creation is not idempotent.
- No local copy of vendor data: Tickets owns every mirrored row.
- No `Humans.TicketTailor.Contracts` leaf: the port and its DTOs are Tickets', so the
  adapter publishes nothing.
- No key-presence switch between stub and live client (see the first invariant).
- No `IOptions<TicketVendorSettings>` binding here: Tickets binds the port's settings, so
  deleting the adapter cannot take them with it.
- No vendor SDK: the client is `HttpClient` plus `System.Text.Json`.
- No pagination of the discount-code endpoint: it is called a handful of times a year.
- No ticket void or reissue: the transfer pages that used them are gone, and directed resale
  replaces them.

## Load-bearing weirdness

- The adapter takes a direct `ProjectReference` on `Humans.Tickets` (owner), not on a leaf.
  Sanctioned and acyclic: Tickets names nothing here.
- `Contracts/` holds only a README. The folder is the section shape the G5 template names;
  the README is what keeps it in git.
- `Failure` is overridden so a 5xx or 429 keeps its status code on the
  `HttpRequestException`; the base class would route those through `Transient`, which carries
  none. That leaves the required `Permanent` override unreachable.
- Per-page timing, not per-walk, is the fix for the orders sync's false Error entries
  (nobodies-collective/Humans#946): `HttpClient.Timeout` and the timing threshold are both
  per request.
- The nested wire records are `internal`, not `private`, because `System.Text.Json`
  cannot bind private nested types.
- `InternalsVisibleTo("DynamicProxyGenAssembly2")` is the universal per-section
  convention, not a sign these tests substitute internals.
- `StubTicketVendorService.BuildSampleData` is long and branchy by design: it is the one
  deterministic fixture, and a split earns nothing until the dataset grows a second shape.

## History

| Run | Date | Headline | PR |
|---|---|---|---|
| 1 | 2026-09-05 | First doctoring — invariant doc written, wire records collapsed to one naming mechanism, dead test scaffolding cut, untested invariants pinned | peterdrier/Humans#1595 |
| 2 | 2026-09-24 | Cache-move drift cleared from the docs; one issued-ticket mapping; dead test setup cut | peterdrier/Humans#1817 |
| 3 | 2026-10-10 | One page-walk invariant; raw-exception and no-retry contracts pinned; target cites corrected | peterdrier/Humans#1944 |
| 4 | 2026-12-03 | Dead ticket void and reissue removed from the adapter and the port; discount codes share the one send path | peterdrier/Humans#2888 |
