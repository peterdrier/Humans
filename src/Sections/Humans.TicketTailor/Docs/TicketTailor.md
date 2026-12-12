<!-- freshness:triggers
  src/Sections/Humans.TicketTailor/**
  src/Sections/Humans.Tickets/Contracts/ITicketVendorService.cs
  src/Sections/Humans.Tickets/Contracts/TicketVendorSettings.cs
  src/Sections/Humans.Tickets/Services/Stores/CachingTicketVendorService.cs
  src/Sections/Humans.Tickets/Section.cs
  tests/Humans.Web.Tests/Architecture/TicketVendorPortArchitectureTests.cs
  tests/Humans.TicketTailor.Tests/**
  src/Sections/Humans.Tickets.Contracts/TicketVendorServiceKeys.cs
  src/Sections/Humans.Tickets/Services/TicketVendorGateway.cs
  src/Sections/Humans.Tickets/Health/TicketVendorHealthCheck.cs
  src/Humans.Base/Extensions/LoggerTimingExtensions.cs
  src/Humans.Base/Http/ApiClientBase.cs
-->
<!-- freshness:flag-on-change
  The environment switch in Section.cs, the wire mapping and error contract in TicketTailorService.cs, and the stub behavior.
-->

# TicketTailor — Section Invariants

The adapter behind Tickets' `ITicketVendorService` port: the application's connection to the Ticket Tailor v1 API for health probes and campaign discount-code generation.

## Concepts

- The **port** is `Humans.Tickets.Contracts.ITicketVendorService`, its DTOs and `TicketVendorSettings`. Tickets owns it; this section implements it and publishes nothing.
- **`TicketTailorService`** is the live client: one method per port method over an injected `HttpClient`, bound in Production only.
- **`StubTicketVendorService`** is the in-memory stand-in for health and code generation, bound in every other environment.
- A **wire record** (`TtEvent` or `TtDiscountCode`) is the vendor's JSON shape, nested inside the client and named by its `snake_case` policy.

## Data Model

None — the section owns no tables. Tickets owns the historical records imported from the vendor.

## Actors & Roles

| Actor | Capabilities |
|-------|--------------|
| Tickets (`TicketVendorGateway`, `TicketVendorHealthCheck`, `CachingTicketVendorService`) | The only injectors of the port (`tests/Humans.Web.Tests/Architecture/TicketVendorPortArchitectureTests.cs`) |
| Any human | None — the section has no controllers, views or routes |

## Invariants

- The environment name decides the binding, never the presence of a key: only an exactly-`Production` host environment binds `TicketTailorService`; every other value, or none, binds `StubTicketVendorService` (`Section.cs`; `tests/Humans.TicketTailor.Tests/SectionRegistrationTests.cs`).
- Outside Production, empty event and key settings receive fixture placeholders. The stub has no network dependency.
- The Basic auth header is set only when `ApiKey` is non-empty.
- Each vendor response is disposed after its body is read or its failure is classified, to release its response stream.
- `HttpClient.Timeout` is 90s (`Section.cs`).
- The health probe reads `GET /events/{id}`. A missing or unreadable event body, blank name or missing issued-ticket count throws `HttpRequestException`. An explicit count of zero is valid. Tickets owns [summary caching](../../Humans.Tickets/Docs/Tickets.md#architecture).
- Every method throws `HttpRequestException`, carrying the response's status code where there was one; a transport failure or timeout is one too. Unreadable JSON in a successful response keeps its cause and never retries the request.
- Discount generation posts form-encoded requests to `/discounts`, with the generated `NOBO-` code also used as the required name. Percentage discounts use `type=percentage` and `price_percent`; fixed discounts use `type=fixed_amount` and `price` in cents. Numeric fields use invariant formatting, and a supplied expiry is sent as Unix seconds; an absent expiry is omitted. Missing or blank response codes throw `HttpRequestException` without retrying the creation. Wire fields follow [TicketTailor’s discount API](https://developers.tickettailor.com/docs/api/create-discount-code/).
- The stub returns a sample event summary and generates local discount codes.

## Negative Access Rules

- Sections other than Tickets **cannot** inject `ITicketVendorService`; they ask Tickets through `Humans.Tickets.Contracts`.
- Code outside this project **cannot** name `TicketTailorService` or `StubTicketVendorService`.
- A non-Production environment **cannot** reach the live vendor, whatever `TICKET_VENDOR_API_KEY` holds.

## Triggers

Tickets calls the adapter when health probes or campaign discount-code requests reach the vendor port.

## Cross-Section Dependencies

- **Tickets**: implements `Humans.Tickets.Contracts.ITicketVendorService`; reads `TicketVendorSettings` through `IOptions<>`, which Tickets' `Section.Register` binds so that deleting this project cannot take the port's configuration with it. The `.csproj` references `Humans.Tickets` (the owner, not a leaf) directly and `Humans.Tickets.Contracts`.
- **Base**: `TimeOperation`; `ApiClientBase` (`Humans.Base.Http`), which `TicketTailorService` derives from for its HTTP send path.

## Architecture

**Owning services:** `TicketTailorService`, `StubTicketVendorService`
**Owned tables:** None — adapter over Tickets' port.
**Status:** (A) Migrated — the G5 adapter shape (`docs/sections/G5-SECTION-TEMPLATE.md`): plain `Microsoft.NET.Sdk`, no tables, an empty `Contracts/`.

### Cross-section read interface

| Read interface | Methods | Notes |
|---|---:|---|
| — | — | Not cross-section-consumed; the port is Tickets' |

- **Decorator decision** — no caching decorator here: `CachingTicketVendorService` lives beside the port in Tickets so it survives a vendor swap, and Tickets' own `Section.cs` registers it. This section's `Section.cs` registers only its keyed live/stub inner, under the shared `TicketVendorServiceKeys.InnerServiceKey` from the Tickets Contracts leaf — it names none of Tickets' internals. Nothing in this section caches.
- **Cross-section calls** — none beyond the port.
- **Architecture tests** — `tests/Humans.Web.Tests/Architecture/TicketVendorPortArchitectureTests.cs` pins the injection sites and the port's implementations (this section's live/stub pair plus Tickets' caching decorator); `tests/Humans.TicketTailor.Tests/Architecture/TicketVendorArchitectureTests.cs` pins that the port's signatures expose no vendor or HTTP types.
