# Contracts

**Store publishes one cross-section surface:** `IStoreAccountingRead` (peterdrier/Humans#1719),
the year-filtered order-line and payment export Backdoor serves at `/api/backdoor/store/*` plus
the camp invoicing read Finance's `/Finance/ToDo` lists, with its four DTOs
(`AccountingOrderLineDto`, `AccountingPaymentDto`, `AccountingOrderHistoryDto`,
`AccountingCampInvoicingDto`)
and the `OrderCounterpartyType` / `OrderState` enums they carry. The role, policy and permission
names (`StoreRoles`, `StorePolicies`, `StorePermissions`) are `public` too. Everything else in
this folder is `internal`, like the rest of the section; outside it only two more types are
`public` — `Section` and `StoreResource`, the latter because the boot localization diagnostic
discovers resource markers via `GetExportedTypes()`.

The summary DTOs (`SummaryDto`, `OrderSummaryDto`, `ProductAggregateDto`,
`CrossTabDto`/`CrossTabRow`) stay here, `internal`, rather than moving to
`Services/Dtos`, so the day another section needs them the graph is already assembled in the
folder that would publish it. Making them `public` is a one-word change per type, plus the
interface. `Section`'s own `ISectionAdminTiles` tile resolves `Service` directly for the admin
dashboard.
