<!-- freshness:triggers
  src/Sections/Humans.Store/**
  src/Sections/Humans.Stripe/**
  src/Humans.Base/Authorization/RoleChecks.cs
  src/Sections/Humans.Camps/Contracts/**
  src/Sections/Humans.Teams.Contracts/**
  src/Sections/Humans.Holded/Contracts/**
  src/Sections/Humans.Backdoor/Controllers/BackdoorStoreController.cs
-->
<!-- freshness:flag-on-change
  Store catalog editing, order lifecycle, OrderableUntil gate, invoice issuance idempotency, Stripe Checkout / webhook signature verification, and resource-based authorization — review when Store services/entities/controllers/auth handlers/Stripe surfaces change.
-->

# Store — Section Invariants

Per-camp catalog ordering, multi-method payments, and consolidated Holded factura issuance for Camp Lead purchases.

## Concepts

- A **Store Product** is a catalog item available to Camp Leads and department coordinators for one Settings event (price, VAT rate, optional deposit, ordering deadline). Products are created and edited by StoreAdmin.
- A **Store Order** is owned by exactly one counterparty — either a `CampSeason` (billable, full lifecycle Open → InvoiceIssued, at most one order per camp season — and a camp season is itself one camp's one event) **or** a `Team` (non-billable, department-level only, stays `Open` indefinitely, one order per team per event). The "exactly one" invariant is service-enforced, not DB-enforced. Both kinds reuse the same `Product` catalog and the `OrderableUntil` deadline gate.

  Camp and team creation retain their own eligibility and duplicate checks, then share new-order initialization and persistence: a generated ID, Open state, matching creation/update timestamps, and a creation audit after the order is saved.
- A **Store Order Line** is a line on an order that snapshots the product's price, VAT, and deposit at the time the line was added — later catalog edits never mutate existing lines.
- A **Store Payment** is a payment against a camp order, recorded with one of six methods (`Stripe`, `BankTransfer`, `Manual`, `DepositReturn`, `Refund`, `WriteOff`) and a `Status` (`Paid` / `Pending` / `Failed`) reflecting what Stripe has confirmed about the money — a captured debit mandate is `Pending`, not `Paid`. `Paid` rows count toward the order balance, and so do `Pending` refunds (negative): money on its way out counts at once. A `BankTransfer` (positive) books money received in the bank, citing the Holded bank movement id; a `DepositReturn` (positive) credits a returned deposit back to the order; a `Refund` (negative) books money sent back to the camp. A negative balance is an overage owed to the camp. Team orders never have payments.
- A **Store Invoice** is the consolidated Holded factura issued for a camp order. One invoice per order, written once at issuance. Team orders never receive invoices.

## Data Model

### Product

Catalog item for a given event year. The catalog renders descriptions as sanitized Markdown; sorting catalog rows preserves tables nested inside those descriptions.

**Table:** `store_products`

| Property | Type | Notes |
|----------|------|-------|
| Id | Guid | PK |
| Year | int | The event's year, kept for the fiscal-year accounting reads (plain int, no FK) |
| EventSettingsId | Guid? | The Settings event whose catalog this is. Null only on old rows of a year that had no event; those belong to no event |
| Name | string(200) | Required |
| Description | string(2000) | Required |
| UnitPriceEur | numeric(12,2) | |
| VatRatePercent | numeric(5,2) | |
| DepositAmountEur | numeric(12,2)? | Optional per-unit deposit |
| HoldedRevenueAccountNum | int? | "Income account" in the UI. Holded chart number this item's external revenue books to (`75900001` Bus Tickets, `75900002` ice, …); several products may share one. Set by StoreAdmin from Acountax's numbering; null until issued. |
| HoldedExpenseAccountNum | int? | "Cost account" in the UI. Holded expense account (`6290xxxx`) the item's gross spend books to. Stored and exported; nothing in Humans books to it yet. |
| HoldedTransferAccountNum | int? | "Dept transfers" in the UI. Holded internal-transfer account (`6299xxxx`, cost side) that team-order transfers credit. A product without one is not booked. |
| OrderableUntil | LocalDate | Add-line deadline |
| IsActive | bool | Soft-deactivate |
| CreatedAt | Instant | |
| UpdatedAt | Instant | |

**Indexes:** `(Year, IsActive)`, `(EventSettingsId, IsActive)`.

### Order

A camp's order against a season.

**Table:** `store_orders`

| Property | Type | Notes |
|----------|------|-------|
| Id | Guid | PK |
| CampSeasonId | Guid? | FK only — no nav. Set for camp orders; null for team orders. |
| TeamId | Guid? | FK only — no nav. Set for team orders; null for camp orders. |
| Year | int | The event's year, for the fiscal-year accounting reads. Always set on write; resolved from `CampSeason.Year` for legacy camp rows. |
| EventSettingsId | Guid? | The Settings event the order belongs to: the camp season's event, or the active event at create for team orders. Null only on legacy `Year = 0` orders and old rows of a year that had no event. Indexed. |
| Label | string(100)? | Shadow column, no CLR property; nothing reads or writes it (nobodies-collective/Humans#816) |
| State | OrderState (int) | Open or InvoiceIssued; team orders stay Open. Being retired for `StateName`; still the column every reader uses. |
| StateName | OrderState? (string(50)) | String-stored twin of `State`. Every state write sets both; rows whose state last changed before it stay null. |
| CounterpartyName / CounterpartyVatId / CounterpartyAddress / CounterpartyCountryCode / CounterpartyEmail | string? | Editable by Camp Lead while Open; Store admins (StoreAdmin, FinanceAdmin, Admin) always. Never populated on team orders. |
| IssuedInvoiceId | Guid? | Set when invoice is issued (camp orders only) |
| CheckoutAttemptId / CheckoutSessionId / CheckoutAmountEur | Guid? / string(255)? / numeric(12,2)? | The order's one open Stripe checkout attempt: set together, cleared together when the session completes or expires (see Invariants). |
| CreatedAt / UpdatedAt | Instant | |

**Indexes:** `CampSeasonId`, `TeamId`, `State`.

**Cross-section linkage:** `CampSeasonId` and `TeamId` are bare `Guid?` columns — no FK constraint, no navigation property (per `memory/architecture/no-cross-section-ef-joins.md`). Resolved at the service layer via `ICampService.GetCampSeasonByIdAsync` / `ITeamService.GetTeamAsync`.

**Year repair rule:** new writes always populate `Year`. `/Store/Admin/OrderYears` lists every legacy `Year = 0` row and resolves its camp season before an operator confirms the repair. The POST rescans current rows, persists the season's year, and writes `StoreOrderYearBackfilled` per repaired order. Rows whose camp season no longer exists remain visible and unchanged. `AddLineAsync` performs the same idempotent correction before validating a product, with an audit entry and structured application log line. An unresolved year or a product from another year is refused with localized feedback and no line write. Editable order pages offer the catalog for the stored `Order.Year`, including historical orders. Individual order balances, zero-balance deletion checks, deposit-return caps and invoice snapshot freezing use live prices from that same year, including deactivated products. Legacy `Year = 0` rows retain active-year pricing until an authorized repair; reads never repair them. `GetOrderAsync` remains read-only because callers load the order before authorizing access. `Service` owns the existing year and payment-method review/apply workflows and the shared legacy-year resolver used by authorized line addition.

**Aggregate-local navs:** `Order.Lines`, `Order.Payments`.

### OrderLine

**Table:** `store_order_lines`

| Property | Type | Notes |
|----------|------|-------|
| Id | Guid | PK |
| OrderId | Guid | FK to store_orders, cascade delete |
| ProductId | Guid | FK only — no nav |
| Qty | int | |
| UnitPriceSnapshot | numeric(12,2) | Snapshot at add-time |
| VatRateSnapshot | numeric(5,2) | Snapshot at add-time |
| DepositAmountSnapshot | numeric(12,2)? | Snapshot at add-time |
| AddedAt | Instant | |
| AddedByUserId | Guid | FK only — no nav |

**Indexes:** `OrderId`. `ProductId` — intra-section FK to `store_products` (`OnDelete=Restrict`, no navigation property).

### Payment

**Table:** `store_payments`

| Property | Type | Notes |
|----------|------|-------|
| Id | Guid | PK |
| OrderId | Guid | FK to store_orders, cascade delete |
| AmountEur | numeric(12,2) | Signed — negative = refund |
| MethodName | PaymentMethod? (string(50)) | Stripe / BankTransfer / Manual / DepositReturn / Refund / WriteOff. Set on every insert; nullable only because it was added beside the int `Method` column, dropped 2026-12-11. |
| Status | PaymentStatus (string) | Paid / Pending / Failed. Defaults to Paid (entity initializer; the column carries no default). Paid counts toward balance, plus Pending rows with a negative amount (refunds Stripe is still sending). |
| StripePaymentIntentId | string(200)? | Unique when present (filtered unique index) |
| ExternalRef | string(200)? | e.g. Holded treasury entry id |
| ReceivedAt | Instant | |
| RecordedByUserId | Guid? | FK only — no nav |
| Notes | string(1000)? | A write-off's reason. |
| ProductId | Guid? | The product whose deposit a `DepositReturn` returns; required on new returns. Older returns carry none and count as returning every deposit on their order. |

**Indexes:** `OrderId`, unique-filtered `StripePaymentIntentId`.

### Invoice

One per order; written once at issuance.

**Table:** `store_invoices`

| Property | Type | Notes |
|----------|------|-------|
| Id | Guid | PK |
| OrderId | Guid | Unique |
| HoldedDocId | string(100) | Unique |
| HoldedDocNumber | string(50) | |
| IssuedAt | Instant | |
| IssuedByUserId | Guid | FK only — no nav |
| RequestPayload | jsonb | Full Holded request body for audit |
| ResponsePayload | jsonb | Full Holded response body for audit |
| BookingState | InvoiceBookingState? (string(32)) | NotBooked / WaitingForFeed / Booked / Stopped / NeedsReview: how far the one-shot booking of the order's money got. Null on invoices issued before booking existed (reads as NotBooked). |
| BookingNote | string(2000)? | Why booking waits or stopped, shown to FinanceAdmin on the order page. |
| SentAt | Instant? | When Holded last emailed the invoice. |

**Constraints:** `OrderId` — intra-section FK to `store_orders` (one-to-one, `OnDelete=Restrict`); unique implicit. `HoldedDocId` — unique index.

### OrderState

| Value | Int | Description |
|-------|-----|-------------|
| Open | 0 | Running tab: permitted line and counterparty edits; payment operations retain their own authorization |
| InvoiceIssued | 1 | Line prices frozen; Camp Lead counterparty edits stop, Store administrators may still correct billing details; payments continue |

Stored as int via `HasConversion<int>()`.

### PaymentMethod

| Value | Int | Description |
|-------|-----|-------------|
| Stripe | 0 | From the Stripe webhook |
| BankTransfer | 1 | FinanceAdmin/Admin books money received in the bank, citing the Holded bank movement id and value date. Stored positive. |
| Manual | 2 | Reserved; no code writes this value |
| DepositReturn | 3 | Store admin credits a returned deposit (full or partial) to the order. Stored positive. |
| Refund | 4 | FinanceAdmin/Admin books money sent back by hand from the Stripe dashboard. Stored negative. |
| WriteOff | 5 | FinanceAdmin writes off a camp's shortfall before invoicing, with a required reason. Stored positive (it settles the balance like a payment) and goes on the invoice as a document discount. |

Stored as a string in `MethodName`. The int `Method` column was dropped 2026-12-11 (peterdrier/Humans#1925).

### PaymentStatus

| Value | Description |
|-------|-------------|
| Paid | Stripe confirmed settlement (sync at `completed`; async at `async_payment_succeeded`). Counts toward the order balance. |
| Pending | Async mandate captured, not yet cleared (SEPA, delayed Bizum), excluded from the balance until settlement confirms; or a Stripe refund still being sent, which counts at once. |
| Failed | Mandate rejected or settlement bounced (`async_payment_failed`). Treated as zero. |

Stored as **string** via `HasConversion<string>()`. The column carried a `Paid` default only for the `AddStorePaymentStatus` migration, so pre-async rows landed settled without a data backfill; it was dropped once that migration ran, and `Payment.Status`'s C# initializer covers inserts. `Paid` remains the zero/default enum member deliberately: it is the value every existing row has and the value sync and manual inserts want.

## Routing

- `/Store` — Camp Lead and department-coordinator order browse + create + line edit. Each counterparty (camp-you-lead or department-you-coordinate) is rendered as its own card; when there are none, the page renders its localized read-only catalog alert. Catalog unit-price/VAT breakdowns use the same localized label as order lines. A privileged reader (StoreAdmin/FinanceAdmin/Admin **or** TeamsAdmin) sees every camp season and department for the year, not just the ones they lead/coordinate: `Service.GetIndexDataAsync` decides this from the caller's roles. Per-row Create/Delete affordances are resolved against `OrderAuthorizationHandler` rather than a blanket admin flag.
- `/Store/Order/{id}` — Order detail. Lines (the shared table, with the add-line form directly under it) display the **effective** unit price incl. VAT (live catalog price for an Open order, frozen snapshot once InvoiceIssued — nobodies-collective/Humans#816). Camp orders show summary cards in this order: lines subtotal, VAT, deposits, total payments, deposits returned, and a last box that reads "Balance owed" at a zero or positive balance and "Refund amount" — the positive amount the org owes the camp — at a negative one; the balance and total exclude `Failed` and incoming `Pending` money but include pending refunds, and deposit returns count as payments), an "Order history" table (descriptions never repeat the order id: every entry is filed against the order, so the row is already about it; the actor column never wraps) (`<vc:audit-log layout="table" include-targets="true">` over the order id and its product ids, filtered to `StoreAuditActions.OrderHistory` (or `OrderHistoryForAdmins` for viewers who can record payments, adding deleted payments and repair runs, whose entries carry admin notes and internal references): every entry about the order, its lines, payments and invoice, plus catalog price changes to its products since the order was created, newest first, with who and when; the audit log is the order's history and Store keeps no copy), the payments table (date, method, **status**: Paid, or Returned for a settled deposit return and Refunded for a settled refund, else Pending/Failed; Stripe/external reference; amount), whose footer reads order total, total cleared payments and balance owed (or refund amount) so the payments visibly add up to the order, with a "€X pending settlement" banner when async mandates (positive pending rows) are uncleared, the Pay button, the record-payment form for Store admins, and a counterparty card showing what the invoice will say, with an Edit button that opens the form for viewers who can edit. Team orders show only lines + add-line form + a "non-billable" footer (no counterparty form, no Pay, no payments list).
- `/Store/Order/Create/{campSeasonId}` — POST: creates the camp season's order (authorized as `Create` against the season; refusals redirect to `/Store` with localized feedback).
- `/Store/Team/{teamId}/Create` — POST: department coordinator creates their team's order for the active event year.
- `/Store/Order/{id}/Pay` — POST: opens (or reuses) the order's Stripe Checkout session and redirects to Stripe. Checkout refuses fractional-cent amounts and amounts above Stripe's EUR 999,999.99 per-checkout limit with feedback in all supported cultures before reading or changing an attempt; trailing zeroes remain valid and accepted amounts pass through exactly. The payment form's maximum and default are the lesser of the balance and this limit, permitting larger balances to be paid in installments.
- `/Store/Order/{id}/Delete` — POST: deletes an order (`Delete` requirement) while Open, at zero balance, with no payment rows or retained Stripe checkout attempt; redirects to `/Store`. The service and deletion affordance share that state rule. Deletion uses the existing Stripe-payment lock so an in-flight checkout or webhook finishes before the guard reads its state. Completion/expiry webhooks release the matching attempt; recorded payments still prevent deletion.
- `/Store/Order/{id}/AddLine` — POST: adds a product line (`productId`, `qty`); authorized against an `OrderLineContext` carrying the product's deadline.
- `/Store/Order/{id}/RemoveLine` — POST: removes a line (`lineId`); gated like AddLine.
- `/Store/Order/{id}/UpdateCounterparty` — POST: edits the billing details (`EditCounterparty` requirement).
- `/Store/Admin/Catalog[?eventSettingsId=]` — StoreAdmin catalog CRUD (`StoreAdminController`) for one event (default: the active one; a dropdown picks another when several exist). Save and deactivate return to the product's event. The list is `StorePolicies.Read`; create, edit, save and deactivate are `StorePolicies.Manage`. Its "Accounts" column shows ✓ when a product has all three accounts, else "missing".
- `/Store/Admin/Settings` — POST, `StorePolicies.Manage`: saves the Store tab of `/Settings` (see *Settings* under Architecture) and redirects back to `/Settings#store`.
- `/Store/Admin/Catalog/Edit[/{id}]` — Create / edit product. The form picks the product's event (default: the active one); the product's year follows the event.
- `/Store/Admin/Catalog/Save` — POST save product.
- `/Store/Admin/Catalog/Deactivate/{id}` — POST soft-deactivate product.
- `/Store/Admin/Catalog/Accounts[?eventSettingsId=]` — `StorePolicies.Manage`: one row per product of the event (default: the active event) with its income, cost and dept transfers account pickers, a "copy from row above" button per row and one Save (POST, same route) for the whole table. Shows how many products still lack an income account. Linked from the catalog page ("Map accounts").
- `/Store/Order/{id}/RecordPayment` — POST: Store admin records a `BankTransfer`, `DepositReturn`, `Refund` or `WriteOff` against a camp order, in any state (a write-off only while Open and the camp owes a balance; FinanceAdmin's "Write off shortfall" form, amount and required reason). A deposit return names its product (a select of the order's deposit-bearing products) and is capped at that product's deposit still held. The admin enters a positive amount and an optional value date; a bank transfer requires the value date and a reference (the Holded bank movement id), a refund is stored negative and requires a reference (e.g. the Stripe refund id). Deposit returns are capped at the deposit still held (order deposit total minus returns already recorded); bank transfers and refunds have no cap — a camp may have overpaid. The form renders on the order page for Store admins only; its `BankTransfer`, `Refund` and `WriteOff` operations are FinanceAdmin/Admin only (the controller passes `OrderPaymentContext` to `OrderAuthorizationHandler`, which owns the method-specific grant) — a StoreAdmin can record deposit returns only.
- `/Store/Order/{id}/CheckStripeRefunds` — POST, FinanceAdmin/Admin (`RecordPayment` + `RecordFinancePayment`): books refunds issued on the Stripe dashboard. The order page shows FinanceAdmin/Admin (plain English, admin-only controls) a "Refund in Stripe" button on each paid Stripe payment row, linking to its dashboard page, and a "Check Stripe for refunds" button beside the Payments heading; the person refunds on Stripe, then presses it.
- `/Store/Order/{id}/Payment/{paymentId}/Delete` — POST: **full Admin only** (not FinanceAdmin, not StoreAdmin). Hard-deletes one `store_payments` row of any method or status that belongs to the order, for a row recorded in error; a per-row Delete button with a confirm prompt renders in the payments grid for Admin only. Audited as `StorePaymentDeleted` carrying order id, payment id, amount, method, status, reference, Stripe PI, received date and the acting admin. The order balance and summary boxes are computed, so they follow. Admin-only, so its strings are plain English ([`localization-admin-exempt`](../../../../memory/code/localization-admin-exempt.md)).
- `/Store/Order/{id}/IssueInvoice` — POST: Store admin issues or recovers the order's Holded factura. The button lives on the order page, next to Delete, and renders only for an `Open` camp order with at least one line (`OrderDto.IsInvoiceIssuable`). It is disabled with the reason beside it while the issue gate refuses (`StoreInvoicePlan.Refusal`); its confirm prompt states "Deposits charged X, returned Y, kept Z", the kept part being invoiced as income at 21%. At a nonzero balance it permits recovery of an already approved document only; new issuance and draft approval still refuse. A 403 from Holded for a missing key permission shows "Humans' Holded key lacks X" instead of an error page.
- `/Store/Order/{id}/BookInvoice` — POST, FinanceAdmin/Admin (`RecordFinancePayment`): the Retry button beside the booking badge (Not booked / Waiting for Stripe feed / Booking stopped / Booked in Holded) on an invoiced order. Reruns the one-shot booking (see Invariants).
- `/Store/Order/{id}/ResendInvoice` — POST, FinanceAdmin/Admin (`RecordFinancePayment`): Holded emails the invoice again. Audited as `StoreInvoiceSent`.
- `/Store/Order/{id}/Invoice` — GET (`View`): the invoice PDF, read live from Holded and not stored. The order page links it ("Download invoice F26…") for everyone who can see the order, camp leads included. Order-action success and fallback failure notices use the viewer's Store resource culture.
- `/Store/Admin/Summary` — FinanceAdmin/StoreAdmin/Admin aggregate report: by-counterparty (with Type column distinguishing Camp / Team), by-item (sums lines from both camp and team orders for supplier aggregation), counterparties × products cross-tab for one event, chosen from a dropdown (`?eventSettingsId=`). **Totals use effective pricing** — Open orders are repriced to the live catalog (matching the order-page behavior), InvoiceIssued orders use their frozen snapshots. `StorePolicies.Read` (Board reads too).
- The summary shows the selected event's order count and total across camps and teams. Its counterparty footer shows camp-only totals (due, paid and balance) so due = paid + balance.
- `/Store/Admin/Payments` — FinanceAdmin/StoreAdmin/Admin Stripe payment reconciliation screen: webhook/checkout health banner, every Store Checkout Session matched to its order with a status (Recorded / RecordedPending / RecordedFailed / Missing / Unmatched / Unpaid), and orphan recorded payments. `StorePolicies.Read` (Board reads too); recording missing payments is `StorePolicies.Manage`. Linked from the Store-admin button group on `/Store` and the admin sidebar (**Store → Payments**).
- The reconciliation report owns failed-payment counts and reconciliation status. Only a successful Stripe read with no orphan payments and only recorded/unpaid rows is reconciled; unresolved rows share the review flag used to prioritize the display.
- `/Store/Admin/Payments/RecordMissing` — POST: records every paid, order-matched, not-yet-recorded session via the private idempotent payment-ingestion path shared with webhooks.
- `/Store/Admin/Transfers[?year=]` — team-order internal transfers for the year (default: current event year), `StorePolicies.Read`. Lists the journal entries still to post, from the mirror only (no Holded call on load). Linked from the admin sidebar (**Store → Team transfers**).
- Transfer booking and display share the row readiness predicate. The transfer plan supplies ready rows and ready/blocked summaries; amounts stay signed so negative corrections reduce the displayed totals.
- `/Store/Admin/Transfers/Book` — POST, `StorePolicies.Manage`: posts every ready entry (see *Team transfers* under Invariants).
- `/Store/Admin/OrderYears` — review every legacy order whose stored year is zero, including rows whose camp season can no longer be resolved.
- `/Store/Admin/OrderYears/Repair` — POST: after explicit confirmation, rescan and repair every resolvable row; each save emits `StoreOrderYearBackfilled` with the operator as actor.
- MCP `store_camps` (`Mcp/StoreCampsTool.cs`), `StorePolicies.Manage`, read only: one row per camp order of a year (default: current event year), selected and priced as the accounting reads are, with total, counted payments by method (card, bank, other, refunded, returned, written off; they tie to the balance), kept deposits, balance, and either `ready`, `not ready` with the reason issuing would give (issuing's own checks short of those that ask Holded) or `invoiced` with the invoice number, Holded id, date and booking state. `status` filters; a TOTAL row sums the money columns. Free text is IBAN-masked; no Holded or Stripe call. The same read is published as `IStoreAccountingRead.GetCampInvoicingAsync`.
- `/Store/StripeWebhook` — anonymous endpoint for Stripe checkout-session events (`StoreStripeWebhookController`).
- Stripe session reads require explicit EUR currency. Unsupported or missing currency returns 400 on the webhook and fails the complete reconciliation read before reporting or recording payments; foreign amounts never become euro credits.

## Actors & Roles

| Actor | Capabilities |
|-------|--------------|
| Camp Lead | View / create orders for camp-seasons they lead. Add and remove lines while order is Open and the product's `OrderableUntil` has not passed. Edit counterparty fields while Open. Initiate Stripe checkout to pay. |
| Coordinator (department) | Holder of the `Store.Manage` permission on a department (top-level, active, non-system team; a holding on a sub-team grants nothing). View / create the single team order for that department, scoped to the active event year. Add and remove lines while the product's `OrderableUntil` has not passed. No pay, no counterparty edit, no invoice — team orders are non-billable. |
| StoreAdmin | **Store-domain superset** (per `memory/code/admin-role-superset.md`): catalog CRUD, view all orders, issue invoices, record deposit returns (not refunds — those are FinanceAdmin/Admin), reconcile Stripe payments (`/Store/Admin/Payments`). Bank-transfer, refund and write-off entry still require FinanceAdmin/Admin, and payment deletion requires Admin. EditCounterparty/Pay remain denied on team orders even for admins. |
| TeamsAdmin | **View any order** (camp or team) and **manage team orders only** (Create for any department, not only the ones they coordinate; AddLine / RemoveLine while `Open`; Delete any state). Camp orders are view-only. Never Pay / EditCounterparty (team orders are non-billable). Additive — a TeamsAdmin who is also a camp lead keeps camp-edit rights through the lead path. |
| FinanceAdmin, Admin | All Camp Lead and StoreAdmin capabilities. Issue invoice from the order page. Record bank transfers and refunds (the `RecordFinancePayment` requirement). **Admin alone** may also delete a payment row (the `DeletePayment` requirement). View `/Store/Admin/Summary` and `/Store/Admin/Payments`. Reconcile missing Stripe payments. EditCounterparty/Pay remain denied on team orders. |
| Board | Read the store admin pages (catalog, summary, payments, order years, payment methods); change nothing (`StorePolicies.Read`) |

## Invariants

- Store order routes share one order resolver: load the requested order before operation-specific authorization; a missing order returns 404. Stripe Checkout and Holded issuance retain `CancellationToken.None`; other mutation tokens are unchanged.

- The event time zone is read synchronously from Settings. Membership checks resolve the cookie identity through `IUserService` and use the surviving account's camp leadership and its `Store.Manage` holdings. A missing account or membership held only under the stale cookie ID grants no membership-based access. Existing role-based administrator bypasses remain in effect.

- Account choices exclude archived chart rows and are split into the three permitted account blocks by `CatalogService`. The shared `_AccountPicker` partial owns ascending account-number display order for product editing and bulk mapping, preserving the empty option, selected account and flagged stale selection. Validation depends on membership, not order.
- `CatalogService` owns catalog reads, create/update/deactivate, draft validation and operator save-result handling. Product creation and updates share one editable-field mapping, including trimmed names, year, pricing, VAT, deposits, revenue account, ordering cutoff and active state. Identity, creation/update timestamps and price-change audit handling remain owned by their respective write paths.

- Add/remove line operations read the event time zone synchronously from Settings before changing line rows or writing their audit entries.
- Catalog and order-line/counterparty result wrappers surface only known Store validation/rule feedback. Unexpected dependency failures log Error with the exception and return no diagnostic text, selecting the controller's existing localized fallback (operator-only catalog uses its existing generic error). Cancellation still propagates.

- The admin summary uses one camp/team counterparty projection for order totals, product totals and quantity cross-tabs. Quantity aggregation uses 64-bit totals for product demand and counterparty/product cells, so multiple valid integer line quantities can exceed the per-line integer range without breaking the report. Cross-tab identity includes both counterparty type and id; team payment and balance cells remain zero. Its view orders product totals by quantity descending then name, and cross-tab columns by product name, using ordinal comparison. Headers, body cells and footer totals share that ordered column list; the reader returns unordered aggregates.
- The summary defaults to the active event (before one exists, nothing); `?eventSettingsId=` picks another. The counterparty table includes camp and team orders, ordered by counterparty type then ordinal name, and links to their order pages. Its payment filter classifies a camp as Paid when balance ≤ 0, Partial when paid > 0 with a positive balance, otherwise Unpaid; team rows classify as Paid with blank payment/balance cells. Camp-only footer totals preserve due = paid + balance. Product totals include camp and team demand, including deactivated products still on orders. All three projections use the same effective pricing as the order page. The quantity cross-tab has blank zero cells and per-product footer totals consistent with product demand.
- Admin summary camp totals use the selected UI culture, matching the table’s row amounts. Camp-only totals, payment calculations and invariant sort keys remain unchanged.

- Member order history tables supply localized date/who/action/description headers through the shared audit component’s keyed labels, preserving product predicates, column order and audit entries.

- Member order-list status badges reuse the same localized order-state labels as the detail page, keeping their badge colors and stored state values unchanged.

- Member catalog and camp-order VAT percentage labels use the selected UI culture’s decimal separator. VAT calculation, rounding, price snapshots and invariant payment-input values are unchanged.

- Shared table currency and number cells use the selected UI culture; numeric sort values stay invariant.

- Order projections use the current UI culture for missing-product and missing-counterparty labels in all supported cultures; stored names remain unchanged.
- Stripe checkout localizes its camp-order fallback label in the current UI culture when no billing name is supplied; supplied names and the merchant prefix remain unchanged.

- The Store index resolves the active event once and loads its catalog once: active products populate the visible catalog, while all products supply live prices, including deactivated products already on orders. Selected camp and department orders load in batches and share product-name and live-price snapshots across cards. Price mapping is shared with individual-order reads and historical summaries, which retain their own year selection. Every eligible camp season of that event (`ICampService.GetCampsForEventAsync`) gets a card: leads see all seasons they lead across camps, while privileged readers see all seasons of the event. Each camp-season card selects its highest-balance legacy order directly, retaining the first mapped order on a tie and an empty card when none exists; team cards retain the first matching order.
- Store index and editable-order catalogs sort alphabetically by product name with ordinal comparison in the controller. Catalog service reads retain the source order.
- The payment-method repair table sorts amounts by invariant numeric values while retaining localized euro text in every supported culture.

- `StoreEvents` resolves which event a read or write is about. An order or product with an event id reads that event's catalog, and a legacy `Year = 0` order the active event's; any other row without an event id belongs to no event and reads no catalog. With no active event, the current-event reads (`/Store`, and the admin catalog and summary by default) show nothing, and order creation is refused (`Store_CreateOrderFailed`) for a team, or for a camp season with no event. Store writes no new row without an event id. Accounting reads (`IStoreAccountingRead`, team transfers) stay on the fiscal year: books are kept per year, whatever event an order belongs to.
- **Handover `store.event-ids`** (`ISectionHandovers`, `Data/EventIdsHandover.cs`) gives each product and order without an event id the earliest non-deleted event of its year (by gate opening, then id), one `StoreEventIdStamped` audit entry per row. A year with no such event, a legacy `Year = 0` order and a row already stamped are left alone. Retired: it is off the Backfills page, and start-up runs it on every deployment; on ours it found nothing (production and a QA clone, 2026-12-19). It runs at every start-up, so if an event is later created for a year that still has unstamped rows, the next start-up files them under it, audited as `StoreEventIdStamped`. A future drop of the `Year` columns, or a migration making `EventSettingsId` non-null, names it as its `Before`.

- An order has **exactly one counterparty** — `CampSeasonId` xor `TeamId` is non-null. The invariant is service-enforced (in `Service.CreateOrderAsync` / `CreateTeamOrderAsync`), not DB-enforced.
- **Team orders are non-billable.** `UpdateCounterpartyAsync` and `CreateStripeCheckoutSessionAsync` return localized refusals for any order whose `TeamId is not null`; `IssueInvoiceAsync` returns an operator refusal and completed-checkout ingestion rejects it with `InvalidOperationException`. The auth handler also permanently denies the `EditCounterparty` and `Pay` operations on team orders regardless of role.
- A team order is restricted to a **department** (top-level team — `ParentTeamId is null`). Sub-team orders are not supported.
- At most **one team order per team per event** — enforced by `CreateTeamOrderAsync` via a repo lookup before insert.
- Camp orders follow the lifecycle: **Open → InvoiceIssued**. There is no return-to-Open transition.
- An order may be deleted only while `Open`, at zero balance, **and with no payment rows of any status** — payments cascade on delete, and a paid-in-full or pending-only order reads zero-balance, so the payment check is what keeps money records from being deleted with their order (`Service.DeleteOrderAsync`; the order page's Delete button reads the same state rule from `OrderDto.IsDeletable`).
- Team orders stay in **Open** indefinitely. The implicit close-out signal is per-product `OrderableUntil` — once every catalog product has passed its deadline, the order is effectively read-only.
- Lines may only be added or removed while the order is `Open` AND `today <= Product.OrderableUntil`. The deadline gate is per-product and identical for camp and team orders. It is enforced by `StoreCaller`, which `Service.AddLineAsync` / `RemoveLineAsync` call with the product's deadline (and which `OrderAuthorizationHandler` asks for the page's affordances): non-admins are denied past the deadline; Store admins are exempt and may edit lines on any Open order regardless of `OrderableUntil`, and the audit entry then carries `(past order deadline …)`.
- Counterparty fields (`CounterpartyName`, `CounterpartyVatId`, `CounterpartyAddress`, `CounterpartyCountryCode`, `CounterpartyEmail`) are editable only while the order is `Open` (Camp Lead) or by Store admins (StoreAdmin, FinanceAdmin, Admin) always.
- Billing-detail edits respect the storage limits: name 200, tax ID 50, address 500, country code 2, email 320 characters. An overlong field returns a localized refusal before changing any fields, timestamp, persistence or audit; values within those limits are preserved without truncation.
- Line snapshots (`UnitPriceSnapshot`, `VatRateSnapshot`, `DepositAmountSnapshot`) are written at add-time and never recomputed. **Effective pricing differs by order state (nobodies-collective/Humans#816):** an `Open` order is a live running tab — `BalanceCalculator.Compute` reprices its lines to the *current* catalog price for the event year (falling back to the snapshot when the product is absent from the catalog), so catalog edits DO propagate to Open orders. An `InvoiceIssued` order is frozen and always reads each line's add-time snapshot.
- **Product accounts come from the chart mirror.** The edit form and the bulk accounts page offer each account field as a searchable dropdown of the mirror's unarchived chart accounts (`IHoldedService.GetChartAsync`, no live Holded call), one block per field: income 7xxxxxxx (store items normally 759xxxxx), cost 6290xxxx, dept transfers 6299xxxx. A save that sets an account outside its field's list (removed, archived or another block) is refused with the account and field named; a bulk save with one such row writes nothing. An account the product already holds is not re-checked, so one that later drops out of the chart never blocks unrelated edits; the pickers show it flagged "no longer in the chart". Bulk saves write and audit (`StoreProductUpdated`) only the rows whose accounts changed.
- Catalog saves require an explicit unit price, VAT rate and active choice. Missing fields cannot reset prices/VAT or reactivate a product; explicit zero values and false remain valid.
- Payments may be recorded regardless of order state — payments do not freeze on issuance.
- **Bank transfers, deposit returns and refunds are Store-admin ledger entries** (`RecordAdminPaymentAsync`). Only `BankTransfer`, `DepositReturn` and `Refund` are accepted there; the amount must be positive. A `BankTransfer` must carry a non-blank reference (`ExternalRef`, the Holded bank movement id) and a value date. A `Refund` is stored negated and must carry a non-blank reference (e.g. the Stripe refund id); a `DepositReturn` reference is optional. All land `Paid` with the admin as `RecordedByUserId`. A value date, when given, becomes `ReceivedAt` at midnight UTC (the same calendar day in UTC and Europe/Madrid); without one `ReceivedAt` is the recording time. A deposit return that would take the order's returned total past its deposit total is refused; bank transfers and refunds have no cap. Manually recorded amounts must fit the payment column exactly: positive, at most two decimal places and within `numeric(12,2)`; invalid values create no payment or audit entry. Trailing zeroes remain valid. Money-out itself is always issued in the Stripe dashboard ([`stripe-money-out`](../../../../memory/architecture/stripe-money-out.md), nobodies-collective/Humans#1254).
- **Stripe refunds are read back, never issued** (`RecordStripeRefundsAsync`). For each `Paid` `Stripe` payment on a camp order it lists the PaymentIntent's refunds from Stripe and books every one whose refund id no `Refund` row on the order cites yet: negative, `Paid` when Stripe says `succeeded` and `Pending` while it is `pending` or `requires_action` (so the amount owed drops at once and nobody refunds it twice), `ExternalRef` = refund id, `ReceivedAt` = the refund's creation time, the PaymentIntent in `Notes`, audited as `StorePaymentRecorded`. A `failed` or `canceled` refund is not booked. On later checks a booked refund moves forward with Stripe: `Pending` → `Paid` (`StorePaymentSettled`), and `Pending` or `Paid` → `Failed` when Stripe reports it failed or cancelled (`StorePaymentFailed`, shown as an error so the money can be sent again); it never moves back. If any payment's refunds can't be read, nothing is booked. The write runs under the Stripe payment lock after rereading the order, so repeated or concurrent checks book each refund once. A Stripe refund booked by hand under any reference other than its `re_` id will be booked again by the check.
- Manual payment references and notes are trimmed before checking their 200/1000-character storage limits. Overlong metadata is refused before recording a payment or audit; blank optional values remain null.
- **Spanish VAT applies to every order regardless of buyer country** — all goods are physically handed over on-site in Spain, so place of supply is Spain and there is no B2B reverse-charge path. VAT comes solely from the per-product `VatRatePercent` snapshot; `CounterpartyCountryCode` is stored for the factura but never consulted for tax.
- **Deposits on the order are VAT-free** (refundable security deposits / fianzas are not subject to VAT): `BalanceCalculator.Compute` adds deposit amounts without applying VAT.
- **The invoice holds goods and kept deposits only** (`StoreInvoicePlan`). A product's kept deposit is its deposits charged minus its `DepositReturn` rows; it goes on as one line "<product> – kept deposit" on the product's revenue account, at 21% VAT inside the amount (the net is solved to the cent). Returned deposits never become lines: each is listed in the invoice notes with its amount and date. The notes renderer orders returns by timestamp; the plan carries them unordered. Returns recorded without a product return every deposit on their order. Overpayments never reach the invoice; they are refunded from Stripe. A write-off is a document discount percentage (4 decimals) solved so Holded's per-line rounding lands the total on goods + kept deposits − write-off to the cent.
- **The issue gate** refuses new issuance while a refund is pending in Stripe, while the camp is owed a refund (balance below zero), while it still owes (balance above zero), when a kept deposit or write-off can't be hit to the cent, or when an order without full counterparty details (a receipt, no contact) had a refund; the reason shows beside the disabled button. The invoice's description and notes name the camp.
- **New issuance and draft approval require an exactly zero balance.** Recovery of an already approved document runs first and may adopt it after payments change, provided its line totals still match the order. The existing name/billing-info rules (factura vs simplificada above the threshold) still apply to new issuance.
- Issuing an invoice is idempotent: re-issuing an order that already has `IssuedInvoiceId` set (or is already `InvoiceIssued`) returns a typed operator refusal without calling Holded.
- Issue-invoice failure mid-flight leaves the order in `Open` state with no `Invoice` row (atomic on success only — `IStoreRepository.SaveIssuedInvoiceAsync` writes the invoice row and the frozen order in one `SaveChanges`).
- **Issuance freezes the price (nobodies-collective/Humans#816).** Before flipping to `InvoiceIssued`, each line's `UnitPriceSnapshot` / `VatRateSnapshot` / `DepositAmountSnapshot` is rewritten from the live catalog, so the issued document and the order agree forever after.
- **Every issued document is approved.** A Holded draft books no revenue, so `IssueInvoiceAsync` calls `POST /api/v2/{invoices|sales-receipts}/{id}/approve` before writing anything locally, then reads the doc back for its assigned `document_number`. Both first issuance and recovery refuse to freeze the order if that read still reports a draft or lacks a nonblank document number; the next attempt recovers the same tagged document. Every read-back, including first issuance, must match the order subtotal (including deposits), VAT and total before the order freezes. Draft recovery also checks totals before approval. Recovery alone, before any approval, also requires the document's line set to match (quantity, unit price and VAT rate per line, each deposit a tax-0 line; names are not compared), and refuses a document whose lines could not be read (peterdrier/Humans#2155); a document this attempt just approved is never refused on its lines, since that would strand a legal factura. A mismatch leaves the order open without a local invoice or issuance audit; retries recover the same tagged document and refuse its mismatched totals rather than creating another invoice.
- **Factura vs factura simplificada.** An order carrying name **and** address **and** tax id (NIF, a foreign tax id, or a passport number) issues a full `invoice` against an upserted Holded `client` contact. Anything less issues a `sales-receipt` with no contact — and only up to the simplified invoice limit on the Store tab of `/Settings` (default €400). Above it the counterparty details are mandatory and issuance is refused rather than downgraded.
- **Team transfers.** Team orders never invoice; `StoreTransferBooking` books them into Holded as internal transfers, one journal entry per team, product and closed month (Europe/Madrid), dated the month's last day: **Dr** the team's department account, **Cr** the product's `HoldedTransferAccountNum`, at the effective store price excluding VAT and deposits (the export's `LineNet`). No invoice, no VAT, no 7xx. The department account is Finance's category-map account (`IFinanceService.GetCategoryMapAsync`) for the team's category in the active budget year's department group (`IBudgetService.GetActiveYearAsync`); for any other order year the accounts are unreadable and nothing books. Store stores no Holded ids: an entry is booked when a line on a transfer account carries the key `Store transfer {year} {yyyy-MM} T{teamId:N} P{productId:N}:` in its description. Each month books the difference between the team's lines added by that month's end and the sum already booked for that team and product, so a removed line or a live-price change is corrected by a later entry (negative amounts swap the sides); a team and product resumes after its latest booked month, never back-dating before it. A team whose last line for a product is gone has its booked amount reversed. Booked entries are read from every transfer account a product of the year names plus every chart account in the `6299xxxx` block, so when a product's transfer account changes, whatever was booked on the old account is reversed there and the new account books the full amount. A run takes a process-wide gate, re-pulls every one of those accounts (`IHoldedService.SyncAccountLedgerAsync`) before planning, posts through `IHoldedWrite.PostJournalEntryAsync` with `CancellationToken.None`, stops on a Holded timeout, re-pulls afterwards, and audits each post as `StoreTransferBooked` (entity `StoreTransfer`, the team id). Nothing schedules a run; it is the button.
- **Revenue books per item.** Each line carries `items[].account` resolved from its product's `HoldedRevenueAccountNum` (Holded's field takes the account *id*; `IHoldedWrite.IssueSalesDocumentAsync` resolves the number through the chart mirror, which issuance syncs first). A product with no account number, or a number absent from Holded's chart, refuses issuance by name rather than booking to a catch-all.
- **Malformed transfer history blocks planning and posting.** A ledger description starting with the reserved `Store transfer ` prefix must contain a valid key with ASCII date digits and a month from 01 to 12. An invalid key makes the entire preview unavailable and refuses booking before any journal post or audit, naming the account, entry and line. Partial history is never used to plan transfers; unrelated descriptions remain ignored.
- **One-shot booking** runs right after issuance and on Retry. Every leg's feed line is found first, before anything is posted: a Stripe charge's line on the Store's Stripe gateway treasury is the one whose amount and `booking_date` equal the charge's gross and `created` to the second (the feed carries no Stripe id); a Stripe refund's is its negative amount at its `created`, read from Stripe by the refund id (a refund recorded by hand carries the entry time); a bank transfer's or bank refund's is the bank (Sabadell, Finance's `BankTreasuryAccountId`) movement whose id is the payment's reference. If any line is missing, nothing is booked and the order waits ("Waiting for Stripe feed"). Then, oldest first, each charge pays the invoice (`POST /invoices/{id}/payments`) up to exactly its total; what a charge brings beyond it is a collection on the camp's contact (`POST /payments`, type collection), and the feed line is reconciled to both legs. Each refund is a payment to the contact, its line reconciled. A reconciled line or a payment already on the invoice (amount, treasury, date) is skipped, so a rerun or an order booked by hand is a no-op. End check: the invoice owes nothing, the camp's 430 account reads 0.00 after a re-pull, and every leg's line is reconciled; otherwise booking stops with the reason and posts nothing more. A stop before anything was posted (`Stopped`: a missing setting, a `Manual` payment) can be retried; a stop after posting (`NeedsReview`, "Finish in Holded by hand", the note listing what was posted) is never rerun, since a collection or refund payment has no key to find it by and could be posted twice. Any failure, not only a Holded one, is recorded and audited with what was posted. A `Manual` payment or a pending refund holds booking. Every run that changes state or posts writes `StoreInvoiceBooked`; once booked, Holded emails the invoice to the order's email (else the contact's) and `StoreInvoiceSent` is written.
- Issuing is **Store-admin only** and never applies to a team order (see Negative Access Rules).
- A Stripe `checkout.session.completed` event with a known `humans_store_order_id` inserts at most one `Payment` per `StripePaymentIntentId` (filtered unique index + service-level dedup check). The inserted row's `Status` is **`Paid`** when `session.payment_status == "paid"` (sync card/wallet) and **`Pending`** otherwise (`"unpaid"` — async mandate captured but not yet cleared, e.g. SEPA).
- **One payable checkout per order** (peterdrier/Humans#2025). The order holds its open attempt (`CheckoutAttemptId`, `CheckoutSessionId`, `CheckoutAmountEur`). Pay with the same amount replays that attempt through its Stripe idempotency key, so repeated clicks, reloads and second tabs get the same session while Stripe still reports it open; a replay that is expired or fails (e.g. the counterparty changed) is handled as a changed amount, and one that completed opens nothing. A changed amount expires the open session before a new attempt is created; if that session had already completed, no replacement is opened and the member sees the pending-payment refusal. `checkout.session.completed`, `checkout.session.expired`, and reconciliation recording a session's missing payment clear the attempt when they name the order's current session. Attempt changes ride the payment-ingestion lock, write only the three checkout columns onto a fresh read of the row, and are not audited: they are bookkeeping for the member's own Pay click, and the resulting payment is audited when it is recorded.
- **Balance counts `Paid` plus pending refunds.** `BalanceCalculator.Compute` sums payments where `Status == Paid`, plus `Pending` rows with a negative amount; `Failed` rows and positive `Pending` rows are excluded, so a captured-but-uncleared mandate never makes an order look paid, and a refund Stripe is still sending never leaves the order looking owed. The order DTO supplies the positive-pending settlement total and flag shared by checkout validation, page eligibility and the pending-settlement banner; pending refunds never block Pay. Accounting reads (`IStoreAccountingRead.GetPaymentsAsync`) still export `Paid` rows only.
- **Async-payment state machine** (`HandleStripeCheckoutWebhookEventAsync`, all idempotent):
  - `checkout.session.async_payment_succeeded` → the matching `Pending` row transitions to `Paid` (`StorePaymentSettled` audit). Re-delivery of an already-`Paid` row is a no-op. Out-of-order delivery (succeeded before `completed`, so no row yet) records a `Paid` payment directly so settled money is never lost.
  - `checkout.session.async_payment_failed` → the matching `Pending` row transitions to `Failed` (`StorePaymentFailed` audit), leaving the order unpaid — never paid-then-reversed. Out-of-order delivery (failed before `completed`, so no row yet) records a `Failed` payment directly when order metadata and a positive amount are present. Later `completed` and terminal-event re-deliveries preserve that state; failed payments never count toward the balance. Without sufficient metadata no row is created.
  - `checkout.session.expired` → defensively deletes an orphan `Pending` row for the session's PI (`StorePaymentExpired` audit); a `Paid` or `Failed` row is never touched.
- Reconciliation marks a paid Stripe session as Recorded only when its local payment is Paid. Local Pending and Failed rows remain visible as settlement and terminal-state discrepancies; existing rows are never auto-recorded again. The success banner requires a successful Stripe read with no missing, unmatched, pending, failed or orphan payments.
- Stripe webhook ingestion and direct/reconciliation payment recording share a process-local lock around their fresh PI-id/status reads and writes. Concurrent completed/settlement deliveries create one payment and preserve its terminal state; settlement cannot be acknowledged as a duplicate while leaving a concurrently inserted Pending row unchanged. Expiry handling shares the same boundary. Existing terminal-state anomaly rules and audit actions remain unchanged.
- **Reconciliation is the recovery path when the webhook misses a payment** (e.g. `STRIPE_STORE_WEBHOOK_SECRET` unset → webhook 503s). `RecordMissingStripePaymentsAsync` lists Store Checkout Sessions, and records only those that are `payment_status == paid`, resolve to an existing **billable** (non-Team) order via `humans_store_order_id` metadata, and are not already recorded. Amount + PaymentIntent id come **from Stripe** — never fabricated. Idempotent (same PI-id guard as the webhook), so it is safe to re-run. Unmatched sessions and orphan recorded payments are surfaced read-only, never auto-recorded or auto-deleted.
- Services read their caller: every Store write takes no actor and asks `StoreCaller` (`Services/StoreCaller.cs`), the one copy of the order rules, throwing `AccessDeniedException` on a deny. Catalog, settings, repairs, Stripe reconciliation and transfer booking need a Store admin (Admin, StoreAdmin or FinanceAdmin). `OrderAuthorizationHandler` is an adapter over `StoreCaller` for the controllers' checks and page affordances. `OrderOperationRequirement` gates Camp Lead writes against the order's parent camp-season. Operations: `View`, `Create`, `AddLine`, `RemoveLine`, `EditCounterparty`, `Pay`, `Delete`, `IssueInvoice`, `RecordPayment`, `RecordFinancePayment`, `DeletePayment`. Mutating ops (`AddLine`, `RemoveLine`, `EditCounterparty`) are gated on `State = Open`; `View` and `Pay` carry no state gate. `Delete` is admin-only (Admin/FinanceAdmin/StoreAdmin on any order; TeamsAdmin on team orders) — camp leads and team coordinators never delete their own orders. A **TeamsAdmin** additionally passes `View` on any order and manages team orders only — `Create` (any department, not just the ones they coordinate: departments buy from the collective too, and this is how that gets tracked) and `AddLine`/`RemoveLine` (Open only); camp orders stay view-only for them, and `EditCounterparty`/`Pay` are never granted on team orders. The **product deadline gate** is also enforced here: when the authorization resource is a `OrderLineContext` (carrying the product's `OrderableUntil`), non-admin line edits (`AddLine` / `RemoveLine`) are denied once today's event-zone date is past the deadline; Store admins are exempt.

- `InvoiceService` refuses missing and non-billable orders before any Holded call, using the same refusal text and its invoice-specific warning, then creates, approves and recovers the invoice and saves invoice and order atomically. Views and issuance share `Service`'s live catalog pricing and counterparty lookup.

## Negative Access Rules

- A Camp Lead **cannot** add or remove lines after the product's `OrderableUntil` has passed (deadline is per-product, enforced by `StoreCaller` at request time; Store admins are exempt).
- A Camp Lead **cannot** edit lines or counterparty on an order in `InvoiceIssued` state.
- A Camp Lead **cannot** view or edit orders for camp-seasons they do not lead (resource-based auth). Leadership of another event's season of the same camp, even in the same year, grants no access. The handler uses the order's parent season directly, without an annual camp lookup.
- Anyone other than StoreAdmin/FinanceAdmin/Admin **cannot** issue an invoice.
- Re-issuing an already-issued order **cannot** succeed — the second call returns a typed operator refusal without contacting Holded.
- An order holding any payment row — `Paid`, `Pending` or `Failed` — **cannot** be deleted, by anyone.
- A camp lead, department coordinator or TeamsAdmin **cannot** issue an invoice — `IssueInvoice` is Store-admin only.
- A team order **cannot** be invoiced, by anyone, including admins.
- Anyone other than StoreAdmin/FinanceAdmin/Admin **cannot** record a deposit return or refund; nobody can on a team order.
- A StoreAdmin **cannot** record a `BankTransfer` or `Refund` — only FinanceAdmin and Admin can.
- Anyone other than a full Admin (including FinanceAdmin and StoreAdmin) **cannot** delete a payment; nobody can on a team order.
- A new invoice **cannot** be issued or a draft approved while the order balance is nonzero; an already approved document may still be recovered.
- A deposit return **cannot** exceed its product's deposit still held on the order, and a new one **cannot** be recorded without its product.
- Anyone other than a store admin (StoreAdmin, FinanceAdmin, Admin) **cannot** call the `store_camps` MCP tool or `IStoreAccountingRead.GetCampInvoicingAsync`, Board included: it shows what the order page shows, and the read behind both makes the same check (`AccessDeniedException`). It only reads, so issuing and booking stay on the order page.
- A StoreAdmin **cannot** write off a shortfall, retry booking or resend the invoice — FinanceAdmin and Admin only. Nobody can write off after invoicing.

## Triggers

**Live:**
- Line add entries name the quantity, product, unit price, VAT rate and any deposit; line remove entries name the quantity, product and the price it was added at, so the order history reads without a lookup.
- Order create, legacy-year repair, line add/remove, counterparty edit, Stripe payment record, admin deposit-return / refund record, and Admin payment delete (`StorePaymentDeleted`) emit audit log entries via `IAuditLogService` (`StoreOrderCreated`, `StoreOrderYearBackfilled`, `StoreLineAdded`, `StoreLineRemoved`, `StoreCounterpartyEdited`, `StorePaymentRecorded`). Async-payment transitions emit `StorePaymentSettled` (Pending → Paid), `StorePaymentFailed` (Pending → Failed), and `StorePaymentExpired` (orphan Pending removed on session expiry), all with the `StripeWebhook` job actor. The Stripe refund check emits `StorePaymentSettled` / `StorePaymentFailed` for refund rows it moves, with the FinanceAdmin as actor.
- Product create, update, and deactivate emit `StoreProductCreated`, `StoreProductUpdated`, `StoreProductDeactivated`. A product update that changes the unit price additionally emits a dedicated, queryable `StoreProductPriceChanged` entry (nobodies-collective/Humans#816); the order page's history surfaces these for an order's products since it was created and the catalog edit page shows per-product price history — both through `<vc:audit-log>`, never a Store-side audit read.
- The Stripe webhook controller (`StoreStripeWebhookController`) verifies the request signature via `IStripeService.ParseStoreCheckoutEvent` and dispatches to `Service.HandleStripeCheckoutWebhookEventAsync`, which handles all four `checkout.session.*` events (completed + the async-payment state machine above). Idempotent on `StripePaymentIntentId`. Completed-checkout payment-recording failures are logged and propagated, so the controller cannot acknowledge them as success; duplicate deliveries remain idempotent on the payment intent.
- Malformed or incomplete Stripe event payloads return HTTP 400 before dispatch, even when correctly signed. Missing event identity/type/data and checkout events carrying a non-session object cannot reach payment writes; unrelated well-formed event types retain their HTTP 200 ignore path.
- `/Store/Admin/Payments/RecordMissing` reconciles Stripe → ledger on demand (admin-triggered), recording missing paid sessions via the same idempotent path and emitting one `StorePaymentsReconciled` summary audit entry (with the human actor) plus the per-payment `StorePaymentRecorded` entries. The webhook and this admin action both write Stripe payments; the webhook is the only automatic writer.

- `IssueInvoiceAsync` (nobodies-collective/Humans#1029) — upserts the Holded `client` contact for an identified counterparty, creates the v2 sales document with per-line revenue accounts, approves it, reads it back, and writes `store_invoices` (both payloads) + the frozen order in one save. Emits `StoreInvoiceIssued` against `StoreInvoice`, cross-referenced to the order.

**Not built:**
- Cash entry (`Manual`) and the `/Store/Admin/Orders` ledger. No service member, endpoint, or view exists.
- Treasury sync. No job, table or entity exists. Finance owns the Holded bank-movement feed, so automatic matching of bank transfers to store orders would start there; today a FinanceAdmin records each transfer by hand with its movement id.

## Cross-Section Dependencies

- **Audit actions:** declared on `StoreAuditActions` (`src/Sections/Humans.Store/StoreAuditActions.cs`), one `AuditActionDefinition` each, written through `IAuditLogService`: `StoreOrderCreated`, `StoreOrderDeleted`, `StoreLineAdded`, `StoreLineRemoved`, `StoreCounterpartyEdited`, `StoreProductCreated`, `StoreProductUpdated`, `StoreProductPriceChanged`, `StoreProductDeactivated`, `StoreInvoiceIssued`, `StoreInvoiceBooked`, `StoreInvoiceSent`, `StorePaymentRecorded`, `StorePaymentSettled`, `StorePaymentFailed`, `StorePaymentExpired`, `StorePaymentDeleted`, `StorePaymentsReconciled`, `StoreTransferBooked`, `StoreOrderYearBackfilled`, `StoreEventIdStamped` (written only by the `store.event-ids` handover), `StorePaymentMethodBackfilled` (retired: nothing writes it since the repair page went, declared so stored rows resolve), `StoreOrderHistoryExported`, `StoreSettingsUpdated`.
- **Camps:** `ICampService` for `CampSeason` lookups (camp name, lead resolution for resource-based auth).
- **Teams:** `ITeamService` for department lookups (team name, department check via `ParentTeamId is null`). Existing methods only.
- **Permissions:** `IPermissionService` for the `Store.Manage` check (`HasAsync` in the handler, `GetOwnersAsync` for the index cards).
- **Settings:** `ISettingsService.GetActiveEventSettings()` for the active event's `Year` and `TimeZoneId` — used to (a) resolve the active event's catalog on `/Store` and `/Store/Admin/Catalog`, (b) stamp `EventSettingsId` and `Year` on new team orders, and (c) compute "today in event time zone" for the `OrderableUntil` deadline gate.
- **Auth/Roles:** `StoreRoles.StoreAdmin` (this section), `FinanceRoles.FinanceAdmin`, `RoleNames.Board` (read only), `RoleNames.Admin`.
- **Holded connector** (`Humans.Holded`, through its `Contracts/` folder): `IHoldedWrite.CreateContactAsync`, `IssueSalesDocumentAsync` / `ApproveSalesDocumentAsync` (kind-parameterized over invoice vs sales receipt), `FindSalesDocumentsByTagAsync` for recovering an already-created document by its order tag, `SendSalesDocumentAsync` / `PaySalesDocumentAsync` / `CreateTreasuryPaymentAsync` / `ReconcileBankMovementAsync` and `IHoldedService.GetSalesDocumentAsync` / `GetSalesDocumentPdfAsync` / `SyncBankMovementsAsync` / `GetBankMovementsAsync` / `GetAccountBalancesAsync` for booking, and `IHoldedService.IsConfigured`, `SyncChartAsync` / `GetChartAsync` for the account check; `IHoldedWrite.PostJournalEntryAsync`, `IHoldedService.SyncAccountLedgerAsync` / `GetLedgerLinesAsync` for team transfers. Never the connector's internals — the vendor stays swappable (`memory/architecture/vendor-connectors-own-sections.md`).
- **Budget / Finance**: `IBudgetService.GetActiveYearAsync` (team → department category) and `IFinanceService.GetCategoryMapAsync` (category → Holded account) for team transfers; `IFinanceService.BankTreasuryAccountId` (the bank treasury, Sabadell) for booking bank money. Read-only.
- **Stripe** (`Humans.Stripe`): `IStripeService.CreateCheckoutSessionAsync` for camp-lead payments; `GetStoreChargeAsync` for a charge's gross and `created` when booking; `StoreStripeWebhookController` for ingestion of the four `checkout.session.*` events it handles (completed, async_payment_succeeded, async_payment_failed, expired). Checkout creation is marked `[ExternalWrite]` on both the Store wrapper and Stripe contract; the Pay action keeps its order read cancellable and passes `CancellationToken.None` for the vendor write.
- **Users:** `IUserService` resolves the caller's surviving account in `StoreCaller`.
- **Auth:** `ISystemRoleService` answers the caller's Admin, StoreAdmin, FinanceAdmin and TeamsAdmin roles in `StoreCaller`.
- **Audit Log:** `IAuditLogService` for every mutation.
- **GDPR:** no `IUserDataContributor`. Orders, lines, payments and invoices belong to a camp season; their user FKs record which lead acted and are provenance, not user-scoped data (design-rules.md, *Personal data obligations*). Store data reaches the export through the audit log.
- **Backdoor** (consumer): `/api/backdoor/store/*` reads the accounting export through `IStoreAccountingRead` (`Contracts/`) — order lines with team id, effective price / stored snapshot price / VAT / revenue, expense and transfer accounts / invoice number, `Paid` payments with their Stripe payment intent ids, and each order's history (`GetOrderHistoryAsync`: the admin order-page history from `IAuditViewerService`, the order's own entries via `includeRelated` filtered to `StoreAuditActions.OrderHistoryForAdmins`, plus price changes to its products since the order was created; it names members, so each call writes `StoreOrderHistoryExported` with the key owner, year and row count), per year. Amounts come from the same `BalanceCalculator` pass as `/Store/Admin/Summary`, so an order's `LineGross` rows sum to the summary's total. Unlike the summary, the export selects orders by their persisted `Year` (`GetOrdersForYearAsync`, plus legacy `Year = 0` rows via the year's season ids), not through the counterparty — an order whose camp was deleted since, or whose team was reparented, still exports, labelled `(unknown camp)` / `(unknown team)`, because the money on it is still in the books (peterdrier/Humans#1719).
- **Finance** (consumer): `/Finance/ToDo` reads `IStoreAccountingRead.GetCampInvoicingAsync(year)`, the `store_camps` read as DTOs: each camp order of the year with its state, total, balance (positive: the camp owes; negative: a refund is owed), creation time and, while Open, the reason issuing would refuse. Camp name and reason are IBAN-masked. Store admins only; any other caller gets `AccessDeniedException`.

## Stripe Connector

The Store section uses `IStripeService` (`Humans.Stripe.Contracts`; internal impl in `src/Sections/Humans.Stripe/Services/StripeService.cs` — see [Stripe.md](../../Humans.Stripe/Docs/Stripe.md)).

- `STRIPE_STORE_KEY` — `checkout_session:write` (Write ⊇ Read, so it also creates Checkout Sessions **and** lists/reads them for reconciliation via `ListStoreCheckoutSessionsAsync`). Each session is created with `humans_store_order_id` stamped on **both** the session metadata and the PaymentIntent metadata, plus a legible description, so payments are matchable from the dashboard, receipts, and PI search. Refunds, payouts and chargebacks stay manual via the Stripe dashboard; a refund issued there is booked by "Check Stripe for refunds" (`/Store/Order/{id}/CheckStripeRefunds`), which reads it through `IStripeService.ListStoreRefundsAsync` (the org read key on the `Store` mirror account), so `STRIPE_STORE_KEY` never needs refund scopes.
- `STRIPE_STORE_WEBHOOK_SECRET` — signing secret for `StoreStripeWebhookController`. Set manually in QA/prod; auto-provisioned at boot in PR-preview envs via `StoreWebhookRegistrationService` (requires `STRIPE_STORE_WEBHOOK_REGISTRAR_KEY`).
- Webhook events subscribed and handled: `checkout.session.completed` (records Paid or Pending by `payment_status`), `checkout.session.async_payment_succeeded` (Pending → Paid), `checkout.session.async_payment_failed` (Pending → Failed), `checkout.session.expired` (orphan-Pending cleanup) — the async-payment state machine (nobodies-collective/Humans#638).
- Boot-time `StripeStartupSmokeService` validates each key with one low-risk read (Checkout.Sessions.list for Store key). Positive-confirmation only — cannot detect over-granted scopes.

## Architecture

**Owning services:** `Service` (orders and payments), `CatalogService` (products and settings), `InvoiceService` (invoices)
**Owned tables:** `store_products`, `store_orders`, `store_order_lines`, `store_payments`, `store_invoices`, `store_settings`
**Status:** (A) Migrated.
**Project:** `src/Sections/Humans.Store` — the whole vertical is one assembly: `Domain/ Data/ Services/ Controllers/ Models/ Views/ Authorization/ Docs/ Contracts/` plus `Section.cs`. Everything is `internal` except `Section`, `StoreResource`, and in `Contracts/` the accounting read contract (`IStoreAccountingRead`, its DTOs and the `OrderCounterpartyType` / `OrderState` enums they carry) plus the `StoreRoles` / `StorePolicies` / `StorePermissions` constants.

- `Service` (`Services/Service.cs`), `CatalogService` and `InvoiceService` reach other sections only through their public contracts (see Cross-section calls below) — nothing in Store reaches another section's internals.
- `Repository` (`Data/Repository.cs`, Singleton + `IDbContextFactory<StoreDbContext>`) is the only type that touches Store tables. `IStoreRepository` keeps its prefix where the rest of the internals drop theirs, because it derives from `IRepository` and cannot itself be called that. Store publishes **one cross-section read contract**, `IStoreAccountingRead` (`Contracts/IStoreAccountingRead.cs`), implemented by `Service` for Backdoor's `/api/backdoor/store` export (peterdrier/Humans#1719) and Finance's `/Finance/ToDo` — four year-filtered reads returning DTOs, never entities. The summary DTO graph stays `internal`. Store still has no caching decorator (see below).
- `IStoreAccountingRead` resolves to `Service`.
- **Decorator decision — no caching decorator.** Store is admin / camp-lead only, low-traffic; same rationale as Budget / Governance.
- **Schema decision — one polymorphic `Order`, not a second table.** Nullable `CampSeasonId` / `TeamId` on the same row was chosen over a separate `store_team_orders` table so team orders reuse the existing catalog, line, authorization and audit machinery instead of duplicating it for the non-billable case. The "exactly one of the two is non-null" invariant is service-enforced, not a DB constraint.
- **Cross-domain navs:** none. `CampSeasonId`, `ProductId`, `AddedByUserId`, `RecordedByUserId`, `IssuedByUserId` are all FK-only with no navigation property. Intra-section back-navs `OrderLine.Order` and `Payment.Order` are aggregate-local and are kept.
- **Cross-section calls** route through `ICampService` (camp / camp-season lookups), `ITeamService` (department lookups for team orders), `IPermissionService` (`Store.Manage` holdings), `ISettingsService` (active event year + time-zone), `IUserService` (current-user resolution in the controllers), `IAuditLogService`, `IHoldedService` / `IHoldedWrite`, `IStripeService`.
- **Architecture test:** none — `StoreArchitectureTests` was deleted at G5. Both its assertions became false or vacuous once the section became one assembly (the assembly now contains `StoreDbContext` by design, and interface-implementation is a tautology). What it encoded is policed by the `DbContextOwnershipRule` analyzer (HUM0009: only repositories use a section DbContext) plus the assembly boundary itself. Store's unit tests live in `tests/Humans.Store.Tests`; its controller tests stay in `Humans.Integration.Tests`.

### Settings

One `store_settings` row, edited on the Store tab of `/Settings` (`StoreSettingsTabViewComponent`, `StorePolicies.Manage`), posted to `/Store/Admin/Settings`. Never appsettings. Until the first save the defaults apply. The invoice limit is Acountax's call:

| Setting | Default | Meaning |
|---|---|---|
| Stripe gateway treasury | unset | Holded treasury id of the Store's Stripe gateway feed (production: `6a22e0f6e5e9f791670d311a`, ledger 44100003). Unset stops booking of Stripe money. The `DepositLiabilityAccountNum` column is no longer read. |
| Simplified invoice limit | €400 | Order total at or below which a counterparty-less order may issue as a *factura simplificada*. Spanish law allows €400 generally / €3,000 for retail-type B2C; the conservative figure is the default until Acountax rules. |

Each save writes `StoreSettingsUpdated` (entity `StoreSettings`) with both values. The settings form must explicitly post the simplified-invoice limit, including zero; omission is a binding refusal before any settings write or success audit, rather than a reset to zero.

Implementation status: catalog CRUD (create, update, deactivate), order create, add/remove line, counterparty edit, Stripe payment recording, bank-transfer / deposit-return / refund / write-off recording, and Holded invoice issuance are live. Cash entry, treasury sync, and the Orders admin view are unbuilt — no code for them exists. See [`Store-feature.md`](features/Store-feature.md).

- `Service` owns checkout validation, reconciliation report assembly, payment ingestion, missing-payment recovery and webhook state transitions through the same private idempotent recording path and shared ingestion lock. Webhooks and reconciliation acquire the lock before invoking ingestion. Reconciliation reuses `GetOrderAsync` for the same order DTO projection as the order page.
- Line and counterparty mutations return resource-key refusals for invalid quantity, missing records, wrong-order lines, frozen line edits, unavailable products, catalog-year mismatch, and non-billable orders. Controllers localize these in all supported cultures; expected refusals log a warning without an exception and perform no mutation (apart from the existing audited legacy-year repair). Dependency faults and cancellation propagate rather than becoming business feedback.

- Checkout returns resource-key refusals for unavailable configuration, non-positive or excessive amounts, and a pending settlement. The controller localizes the outstanding balance and logs actual Stripe failures at Error with generic localized feedback; a dependency InvalidOperationException cannot become a business refusal. Stripe writes remain detached from request cancellation.
- Checkout and manual-payment forms parse the HTML number amount invariantly (including exponent notation), without grouping separators, in every supported request culture. Missing, malformed or unrepresentable amounts and other binding failures return 400 with a Warning after authorization and before any Stripe session or payment write. Service validation retains positive amounts, precision, balance/deposit caps and payment signs; valid writes remain detached from request cancellation.

- Camp and department order creation returns the created id on success or a localized refusal for a missing counterparty, subteam, or existing order. Camp-season uniqueness includes legacy zero-year orders; department uniqueness uses the active event. Refusals warn without an exception and write no order or audit. Dependency failures propagate unchanged.

- Invoice issuance returns typed operator refusals for missing/non-billable orders, state, payment balance, invoice details, account configuration, and recovered-document mismatch. Refusals warn without an exception; actual Holded or persistence faults propagate and are logged at Error with generic invoice-failure feedback. Operator-only refusal reasons are localization-exempt. Existing recovery, approval, snapshot freeze, atomic save, audit, and detached-write boundaries remain.

- Manual payment entries, payment deletion and order deletion return typed operator refusals for validation/state/scope/balance gates. They preserve amount signs, deposit caps, money-record retention and deletion audits. Repository failures propagate instead of being rendered as expected refusal text; payment writes retain detached cancellation and order deletion retains its existing token boundary.

- Catalog prices, deposits and VAT percentages must fit their existing numeric columns exactly. Inputs requiring database rounding or exceeding the column range are refused before create/update writes and audits. Zero prices/rates/deposits, absent deposits and trailing zeroes remain valid.
- Catalog create/update/deactivation use typed operator refusals for invalid drafts and missing products, warning without an exception before any write. The catalog form preserves generic feedback and Error logging for actual save failures; deactivation dependency faults propagate and cannot be displayed as refusal text. Operator messages remain localization-exempt, and product/price-change audits remain.

`Service` owns guarded order deletion, manual deposit-return/refund recording and payment deletion, including their shared admin-refusal logging.
