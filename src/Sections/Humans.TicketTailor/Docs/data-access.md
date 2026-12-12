# TicketTailor — Data Access

## TicketTailor

Project: `src/Sections/Humans.TicketTailor` — services under `Services/`. **No
DbContext, no repository, no tables:** the section is the adapter behind Tickets'
`ITicketVendorService` port; Tickets owns the historical records imported from the vendor.
Invariants: `Docs/TicketTailor.md`.

### TicketTailorService (typed HttpClient, Production only)

No repository. Implements `ITicketVendorService` against the Ticket Tailor v1 HTTP
API over an injected `HttpClient` for health probes and discount-code creation. Tickets caches
health summaries in `CachingTicketVendorService`.

### StubTicketVendorService (Scoped, every other environment)

No repository. Provides a sample event summary and generates discount codes locally. The environment name decides which
implementation is bound (`Section.cs`), never the presence of a key.

---
