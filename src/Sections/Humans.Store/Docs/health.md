# Store — target shape

Derived fresh each section-doctor run, before any scan. History at the bottom.

## 1. What the section does

Camps and departments order physical goods from the collective ahead of an event, and the
collective bills the camps for them and books the money.

A store admin publishes a catalog per event: each item has a price, a VAT rate, an optional
refundable deposit, a date after which it can no longer be ordered, and the three accounting
accounts its money books to. A camp lead opens one order for their camp's season and adds
quantities; while the order is open it is a running tab priced at whatever the catalog says now,
so a price correction reaches every open order. A department coordinator does the same for their
department, but a department's order is never billed: it shows suppliers total demand, and its
cost is booked once a month as an internal transfer from the department's budget account.

A camp lead pays by card or bank mandate through the payment processor. Card money counts at
once; mandate money counts only once it clears, and while it is clearing no second payment can
start. If the processor's notification never arrives, an admin sees which payments the processor
holds that the store does not and pulls them in. Money that moves outside checkout is entered by
hand: a store admin credits returned deposits per item; a finance admin books bank transfers by
their bank movement, refunds sent from the processor's dashboard (or reads them back from the
processor), and writes off a camp's shortfall with a reason; only a full admin may erase a money
row entered in error.

When a camp's balance is exactly zero the store admin issues the bill: a legally numbered Spanish
sales document at the accountants' system, a full factura when the camp's name, address and tax
id are on file, a simplified one otherwise and only up to a ceiling set on the Settings page.
Issuing freezes the camp's prices and closes the order. Kept deposits are billed as income;
returned deposits are listed but never billed; a write-off is a discount. The money already
received is then booked against that document by matching each payment to its line in the
bank or processor feed; a booking that cannot finish says why and waits for a retry or a person.

An admin sees per event what each counterparty owes, the total quantity of each item, and the two
crossed. The finance side pulls a year's order lines, settled payments and order histories as
rows, priced exactly as the admin sees them. One repair screen brings legacy rows up to shape: payments
from before the method was stored as text. A second, for orders that predate a stored year, remains
until no such row is left. A one-off data migration stamps legacy rows with their event.

## 2. The shapes

| # | Shape | Surface |
|---|---|---|
| 1 | *What can be ordered for this event?* | `GET /Store`, `GET /Store/Admin/Catalog` |
| 2 | *Change what can be ordered and where its money books* | `GET /Store/Admin/Catalog/Edit`, `POST /Store/Admin/Catalog/Save`, `POST /Store/Admin/Catalog/Deactivate/{id}`, `GET`/`POST /Store/Admin/Catalog/Accounts` |
| 3 | *Open or close a counterparty's order* | `POST /Store/Order/Create/{campSeasonId}`, `POST /Store/Team/{teamId}/Create`, `POST /Store/Order/{id}/Delete` |
| 4 | *What is on this order and what does it cost?* | `GET /Store/Order/{id}`, `GET /Store/Order/{id}/Invoice` |
| 5 | *Change what is on this order* | `POST /Store/Order/{id}/AddLine`, `…/RemoveLine`, `…/UpdateCounterparty` |
| 6 | *Pay it* | `POST /Store/Order/{id}/Pay`, `POST /Store/StripeWebhook` |
| 7 | *Did the processor's money arrive?* | `GET /Store/Admin/Payments`, `POST /Store/Admin/Payments/RecordMissing`, `POST /Store/Order/{id}/CheckStripeRefunds` |
| 8 | *Enter or erase money by hand* | `POST /Store/Order/{id}/RecordPayment`, `POST /Store/Order/{id}/Payment/{paymentId}/Delete` |
| 9 | *Bill it and book it* | `POST /Store/Order/{id}/IssueInvoice`, `…/BookInvoice`, `…/ResendInvoice` |
| 10 | *Book department usage* | `GET /Store/Admin/Transfers`, `POST /Store/Admin/Transfers/Book` |
| 11 | *What was ordered and paid?* | `GET /Store/Admin/Summary`, the `/Admin` dashboard tile, and `IStoreAccountingRead` (served by Backdoor under `/api/backdoor/store`) |
| 12 | *Store settings* | the Store tab of `/Settings`, `POST /Store/Admin/Settings` |
| 13 | *Bring legacy rows up to shape* | `GET /Store/Admin/OrderYears`, `POST /Store/Admin/OrderYears/Repair`, `GET /Store/Admin/PaymentMethods`, `POST /Store/Admin/PaymentMethods/Repair`, data migration `store.event-ids` |

Shape 11 is the only one another section reaches: Backdoor reads it through
`IStoreAccountingRead`. Shape 13 retires itself row by row.

## 3. Structure

- **One aggregate, one repository.** Order (with its lines and payments), Product, Invoice and
  the settings row are one section's data behind one `IStoreRepository` over one `StoreDbContext`.
  Nothing else reads `store_*`.
- **Four services, one job each, plus one resolver.** `CatalogService` owns products, account
  pickers and settings. `Service` owns orders, lines, counterparties, money rows, the processor,
  the index, order projection, summary and accounting reads, and implements `IStoreAccountingRead`.
  `InvoiceService` owns issuing, booking, resending and the PDF; it prices through `Service`, and its
  issue save also freezes the order, so two services write `store_orders` (no cache holds orders).
  `StoreTransferBooking` owns no table: it plans department transfers from orders and Holded's
  ledger mirror and posts them. `StoreEvents` answers which event a row or request is about.
- **Pricing lives in one pure function.** `BalanceCalculator.Compute(order, currentPrices)`
  answers what an order costs everywhere, the invoice plan and transfer amounts included.
  `StoreInvoicePlan.Build` is the one place that turns an order into invoice lines.
- **Authorization is resource-based and lives in one handler.** Every "may this actor do this to
  this order" question, including the ordering deadline and the narrower finance and
  payment-delete grants, is `OrderAuthorizationHandler`'s. Admin pages use `StorePolicies`.
- **Controllers split by audience.** `StoreController` is the counterparty's surface and hosts the
  per-order admin money and invoice actions, gated per order; `StoreAdminController` the admin's;
  `StoreStripeWebhookController` the processor's.
- **Vendors through their own sections' contracts:** `IStripeService`, `IHoldedService` /
  `IHoldedWrite`; Finance and Budget for the bank treasury and department accounts.
- **Public surface is the accounting read** (`IStoreAccountingRead`, its three row DTOs and the two
  enums they carry), the role, policy and permission constants, `Section` and `StoreResource`.

## 4. Invariants

- An order has exactly one counterparty, set only at create — `Service.CreateOrderAsync`,
  `Service.CreateTeamOrderAsync`.
- At most one order per camp season, whatever its year — `Service.CreateOrderAsync`; at most one
  team order per department per event, departments only — `Service.CreateTeamOrderAsync`.
- Team orders are non-billable: the service refuses counterparty edits, checkout, hand-entered
  money, refund checks and issuance (`Service.UpdateCounterpartyAsync`,
  `Service.CreateStripeCheckoutSessionAsync`, `Service.RecordAdminPaymentAsync`,
  `Service.RecordStripeRefundsAsync`, `InvoiceService.IssueInvoiceCoreAsync`), processor ingestion
  throws (`Service.RecordStripePaymentCoreAsync`), and the handler never grants a billing operation
  on one (`OrderAuthorizationHandler.IsTeamBillingBlocked`).
- Camp orders run `Open → InvoiceIssued`, one way; the only writer of that transition is
  `InvoiceService.CommitInvoiceAsync`.
- An `Open` order is priced at its event's live catalog, an `InvoiceIssued` one at its frozen line
  snapshots — `BalanceCalculator.Compute`; issuance rewrites the snapshots from the live price
  first — `InvoiceService.IssueInvoiceCoreAsync`.
- A line is added only to an open order, from an active product of the order's own event —
  `Service.AddLineAsync`, `Service.SameEvent`; lines change for everyone but a store admin only up
  to the product's deadline — `OrderAuthorizationHandler.HandleAsync`.
- An order is deleted only while open, at zero balance, with no money row and no open checkout —
  `Service.DeleteOrderAsync`.
- Money in counts toward the balance once `Paid`; a pending refund counts at once —
  `BalanceCalculator.Compute`. A pending payment blocks another checkout —
  `Service.CreateStripeCheckoutSessionAsync`.
- Processor payments are recorded once per PaymentIntent whichever path sees them, under one
  process lock — `Service.RecordStripePaymentCoreAsync`, `Service.StripePaymentLock`, backed by the
  filtered unique index in `PaymentConfiguration.cs`.
- An order holds at most one open checkout; an unchanged amount replays it, a changed one expires
  it first — `Service.OpenCheckoutSessionAsync`.
- Hand-entered money: only bank transfers, deposit returns, refunds and write-offs; positive input;
  a refund is stored negative and needs a reference; a bank transfer needs a reference and a value
  date; a write-off needs a reason, an open order and a balance owed; a deposit return names its
  product and never exceeds that product's deposit still held — `Service.RecordAdminPaymentAsync`.
- Processor refunds are read back, never issued, and move only forward — `Service.RecordStripeRefundsAsync`.
- Issuance is idempotent locally and remotely: the open-only guard runs before any Holded call,
  Holded is searched by tag before creating, and a recovered document is adopted only if its totals
  and lines match — `InvoiceService.IssueInvoiceCoreAsync`, `InvoiceService.GetRecoveredLinesRefusal`.
- A new document is issued only at an exactly zero balance with no refund pending —
  `StoreInvoicePlan.GateRefusal`; it is approved and numbered before anything is written locally —
  `InvoiceService.CommitInvoiceAsync`; every line's revenue account must exist in the chart —
  `InvoiceService.BuildInvoiceLinesAsync`.
- A counterparty-less order above the simplified-invoice ceiling, or one that had a refund, is
  refused — `InvoiceService.IssueInvoiceCoreAsync`.
- Returned deposits never become invoice lines; kept deposits are income at 21% —
  `StoreInvoicePlan.Build`.
- Booking posts nothing unless every payment's feed line is found first, never reruns once it has
  posted and stopped, and is audited whenever it changes state or posts — `InvoiceService.RunAsync`,
  `InvoiceService.BookAsync`, `InvoiceService.FinishAsync`.
- Transfer booking plans from the ledger as it is in Holded after a re-pull, refuses to plan over a
  malformed key, and runs one at a time — `StoreTransferBooking.BookAsync`.
- The accounting export selects orders by persisted year, never through the counterparty —
  `Service.LoadYearOrdersForAccountingAsync`; reading order histories is itself audited —
  `Service.GetOrderHistoryAsync`.
- A legacy order's year is only ever written from its own camp season, and each write is audited
  — `Service.ResolveLegacyOrderYearAsync`.

## 5. Seams — specified but not built

- **Cash entry.** `PaymentMethod.Manual` exists and booking stops on it; nothing writes it.
- **Treasury sync** (matching bank movements to orders automatically). Bank transfers are entered
  by hand with their movement id; the Holded bank feed is Finance's.
- **A finance order ledger** at `/Store/Admin/Orders`. No route, no view.
- **Order state read from its string column.** `Order.StateName` is written on every state
  change, but orders from before 2026-12-04 still have it empty, so every read goes through the
  int `State`. Payments already read `MethodName`. The int columns' removal is a later schema
  change (peterdrier/Humans#1925).
- **Scheduled transfer booking.** Nothing runs it; it is the button.

## 6. Deliberately not done

- **No caching decorator.** Admin and camp-lead traffic only.
- **No second table for team orders.** One polymorphic `Order` row; "exactly one counterparty" is
  service code, not a DB constraint.
- **No FK or navigation to `CampSeason` / `Team` / `User`.** Bare ids, resolved through the owning
  sections' contracts.
- **No Holded ids stored for transfers.** The booked key lives in the ledger line's description.
- **No architecture test project.** Analyzers and the assembly boundary carry it.
- **No B2B reverse-charge path.** Goods change hands in Spain; the country code is recorded, never
  consulted for tax.
- **No `nameof`-derived audit subject types.** They are persisted strings matched by equality.
- **No read-time year repair.** `Service.GetOrderAsync` runs before its caller authorizes access.
- **No localization of admin-only pages and messages** (`memory/code/localization-admin-exempt.md`).
- **No money issued from Humans.** Refunds and payouts are made on the processor's dashboard
  (`memory/architecture/stripe-money-out.md`).

## Load-bearing weirdness

- **`PaymentStatus.Paid` is deliberately the enum's zero member.** It is what every pre-async row
  and every sync insert means; the column carries no store default.
- **The year-wide views and the event views select differently, on purpose.** The summary walks an
  event's camp seasons and departments: a picture of who is ordering. The accounting export walks
  the persisted year: the books, which must not lose a row whose counterparty has gone. Per order
  their prices agree.
- **Unstamped rows belong to the earliest event of their year**, and a `Year = 0` order to the
  active event, until stamped — `StoreEvents.ForRowAsync`.
- **Holded and processor writes never take the request's cancellation token.** A torn write there
  has no local compensation.
- **The Holded document tag, not the note, is the recovery key** — Holded's list endpoints return
  tags, not notes.
- **Recovery runs before the balance gate.** A document Holded approved for an attempt whose local
  save failed is adopted even if payments moved since; only a draft still needs a zero balance.
- **A processor refund is recognised by its `re_` reference.** Booking routes it to the processor
  feed and anything else to the bank.
- **`Payment` carries the method twice and `Order` the state twice** during the int-to-string move.
- **`IStoreRepository` keeps its section prefix**: it derives from `IRepository` and cannot be
  called that.

## Run history

| Run | Date | Headline | PR |
|---|---|---|---|
| 1 | 2026-08-25 | first doctor run | peterdrier/Humans#1520 |
| 2 | 2026-09-27 | admin pages take the catalog year from the service; docs stop describing unbuilt payment paths as live | peterdrier/Humans#1829 |
| 3 | 2026-10-21 | docs and comments tell the true authorization story; the order page decides its money grants in one place | peterdrier/Humans#2057 |
| 4 | 2026-12-07 | the target, contracts README, guide and design record match today's Store; write-off guards get a test | peterdrier/Humans#2959 |
