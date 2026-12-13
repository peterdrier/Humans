# TicketTailor — target shape

## What the section does

The adapter serves Tickets' health probes and campaign discount-code generation. It uses the
Ticket Tailor API in Production and a stub elsewhere. See [TicketTailor invariants](TicketTailor.md)
for configuration, response validation, and error behavior.

## The shapes

| Operation | Port method | Vendor endpoint |
|---|---|---|
| Health probe | `GetEventSummaryAsync` | `GET /events/{id}` |
| Generate campaign discount codes | `GenerateDiscountCodesAsync` | `POST /discounts` |

## Structure

- `Section.cs` selects the environment-specific implementation under Tickets' shared key. Tickets owns the public port and the cache for health summaries.
- `Services/TicketTailorService.cs` implements the HTTP operations through `ApiClientBase` and deserializes the wire records.
- `Services/StubTicketVendorService.cs` provides a sample event summary and generates discount codes locally.
- `tests/Humans.TicketTailor.Tests` covers configuration, health and discount-code responses, the stub, and the port signatures.

## History

| Run | Date | Headline | PR |
|---|---|---|---|
| 1 | 2026-09-05 | First doctoring — invariant doc written, wire records collapsed to one naming mechanism, dead test scaffolding cut, untested invariants pinned | peterdrier/Humans#1595 |
| 2 | 2026-09-24 | Cache-move drift cleared from the docs; one issued-ticket mapping; dead test setup cut | peterdrier/Humans#1817 |
| 3 | 2026-10-10 | One page-walk invariant; raw-exception and no-retry contracts pinned; target cites corrected | peterdrier/Humans#1944 |
| 4 | 2026-12-03 | Dead ticket void and reissue removed from the adapter and the port; discount codes share the one send path | peterdrier/Humans#2888 |
