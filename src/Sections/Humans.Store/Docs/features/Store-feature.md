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
  Store catalog editing, order lifecycle, OrderableUntil gate, Stripe Checkout flow, webhook ingestion, invoice issuance idempotency, and resource-based authorization — review when Store services/entities/controllers/auth handlers change.
-->

# 30 — Store

## Business Context

The Store section lets Camp Leads order infrastructure-as-a-service items from the collective for the year (containers, electrical hookups, generator hours, etc.) and pay against those orders incrementally as the camp budget firms up. It provides: a section-owned product catalog (priced once per year by `StoreAdmin`), a per-camp running tab of order lines snapshotted at add-time, payments (Stripe Checkout for cards; bank transfers booked by a FinanceAdmin; cash entry is not yet built) accumulating against the order, and a single Holded-issued factura emitted by a Store admin once the camp finishes and all reconciliation is done.

This is fundamentally **camp data** with provenance recording (per `memory/architecture/provenance-fks-not-user-scoped.md`): order lines, payments, and invoices belong to the `CampSeason`, not to the lead who clicked the button. The `AddedByUserId` / `RecordedByUserId` / `IssuedByUserId` columns are audit/provenance only — deleting a user does not delete the order data.

Refunds, payouts and chargebacks remain Stripe-dashboard-manual (`memory/architecture/stripe-money-out.md`, nobodies-collective/Humans#1254). Humans only does the bookkeeping side: a returned deposit is credited to the order as a `DepositReturn` payment by a Store admin, and a refund issued in Stripe is read back and recorded as a negative `Refund` payment when a FinanceAdmin presses "Check Stripe for refunds" on the order (each paid Stripe payment row has a "Refund in Stripe" button to its dashboard page).

The section invariant doc is [`Store.md`](../Store.md).

## User Stories

### US-30.1: Manage the Store Catalog (StoreAdmin)

**As** a `StoreAdmin` (or `FinanceAdmin` / `Admin`), **I want** to publish, edit, and deactivate Store products for the active year, **so that** Camp Leads can order against an authoritative price list.

**Acceptance Criteria:**
- `/Store/Admin/Catalog` lists every product for the current event year (active and inactive) with name, description, unit price, VAT rate, optional deposit, OrderableUntil deadline, and IsActive state.
- Create/edit share a single action at `/Store/Admin/Catalog/Edit` (no id = create, `/Store/Admin/Catalog/Edit/{id}` = edit). Submit posts to `/Store/Admin/Catalog/Save`. Trim+validate name (≤200), description (≤2000), non-negative numerics, VAT rate 0–100. `OrderableUntil` accepts any date — past, present, or future. The authorization guard in `OrderAuthorizationHandler` denies non-admin line edits once today's event-zone date has passed it, so a date in the past simply makes the product no longer orderable by Camp Leads; admins can extend or shorten it freely and are not blocked past the deadline.
- "Deactivate" button performs a soft-deactivate (sets `IsActive = false`); never a hard delete. Deactivated products are hidden from the Camp Lead catalog view immediately, and `Service.AddLineAsync` rejects new lines against them with a clear error.
- The active year is derived via `ISettingsService.GetActiveEventSettings()`, preserving read cancellation through live-price lookups (see Cross-Section Dependencies in `Store.md`).
- Audit-logged: `StoreProductCreated`, `StoreProductUpdated`, `StoreProductDeactivated` with the actor user id. A unit-price change additionally emits a dedicated `StoreProductPriceChanged` entry (nobodies-collective/Humans#816); the catalog edit page shows that product's price history.

### US-30.2: Build a Camp's Running Tab (Camp Lead)

**As** a Camp Lead, **I want** to add lines to my camp's Store order over the season as needs firm up, **so that** the camp's accumulating purchases are tracked in one ledger that maps directly to a single year-end factura.

**Acceptance Criteria:**
- The index and editable order catalogs display products alphabetically; controllers own their display order.
- `/Store` shows the lead's camp seasons for the active year (resolved via `ICampService.GetCampsForYearAsync`, including every season in that year the viewer leads) with a list of orders for each.
- "Create order" creates a new `Order` in `Open` state attached to the camp season; `CreateOrderAsync` rejects a second order for a season that already has one — any one, including a legacy row still at `Year = 0` — so a camp season carries at most one.
- Order detail at `/Store/Order/{id}` shows the line list, payment list, running balance, and counterparty fields.
- Add-line form posts to `/Store/Order/{id}/AddLine` with a product id and quantity. The line snapshots `UnitPriceSnapshot`, `VatRateSnapshot`, and `DepositAmountSnapshot` from the product at add-time. **An `Open` order is a live running tab (nobodies-collective/Humans#816):** it reprices its lines to the current catalog price, so catalog edits DO propagate to Open orders; the snapshot is only frozen into the effective price once the order is `InvoiceIssued` (`Store.md`).
- Editable order pages use the catalog for `Order.Year`. `AddLineAsync` resolves a legacy zero year through the existing audited camp-season repair before the line write, and refuses an unresolved year or a product whose year differs from the order, using localized feedback.
- `AddLineAsync` rejects with a clear message if (a) the order is not `Open` or (b) the product is deactivated. The `OrderableUntil` deadline is **not** enforced by the service — it is enforced at the **authorization layer**: `OrderAuthorizationHandler` denies non-admin line edits once today's event-zone date has passed the product's deadline (using the `OrderLineContext` resource). Store admins are exempt and may add/remove lines on any Open order regardless of deadline. The service only annotates the audit entry with `(past order deadline …)` when a line is written past the deadline.
- Remove-line form posts to `/Store/Order/{id}/RemoveLine` and is gated identically to AddLine on order state and product deadline.
- Counterparty fields (name, VAT id, address, country code, email) are editable while the order is `Open`; Store admins (StoreAdmin, FinanceAdmin, Admin) can edit them in any state.
- Audit-logged: `StoreOrderCreated`, `StoreOrderYearBackfilled`, `StoreLineAdded`, `StoreLineRemoved`, `StoreCounterpartyEdited`.

### US-30.3: Pay Online via Stripe Checkout (Camp Lead)

**As** a Camp Lead, **I want** to pay against my order with a card through Stripe Checkout, **so that** I don't have to wait for a bank transfer to clear and the Treasurer doesn't have to manually reconcile the payment.

**Acceptance Criteria:**
- Pay form is rendered when the order has `Balance > 0`, the lead has `Pay` authorization, and Stripe is configured (`STRIPE_STORE_KEY` set). The amount input defaults to and is capped at the lesser of the balance owed and Stripe's EUR 999,999.99 per-checkout limit. The service rejects amounts above that limit with localized feedback before reading or changing a checkout attempt.
- POST to `/Store/Order/{id}/Pay` calls `IStripeService.CreateCheckoutSessionAsync` with `humans_store_order_id` metadata, EUR-cents amount (rounded `MidpointRounding.AwayFromZero`), success and cancel URLs (absolute, scheme + host from request), and the lead's email if available; redirects the browser to Stripe's hosted checkout. The order holds one open checkout attempt: the same amount again reuses its session, a changed amount expires it before a new one is opened, and a session that already completed opens nothing (the lead sees the pending-payment refusal).
- Stripe's POST to `/Store/StripeWebhook` is verified via `EventUtility.ConstructEvent(body, signature, signingSecret, throwOnApiVersionMismatch: false)`. The endpoint is subscribed to all four `checkout.session.*` events, all handled by `HandleStripeCheckoutWebhookEventAsync` (nobodies-collective/Humans#638): `completed` records a payment, `async_payment_succeeded`/`async_payment_failed` transition the matching Pending row, `expired` cleans up an orphan Pending row. Malformed JSON, unsupported payload shapes, missing event identity/type/data, or checkout events without a session object return 400 before dispatch, even with a valid signature. Unrelated well-formed event types log at Debug + return 200.
- For `completed`, the handler extracts `humans_store_order_id` metadata, the `PaymentIntentId`, `AmountTotal / 100m`, and `payment_status`, then calls the private payment-ingestion path under the shared ingestion lock with status `Paid` when `payment_status == "paid"` (sync card/wallet) or `Pending` when `"unpaid"` (async mandate captured, e.g. SEPA). The service is idempotent on `paymentIntentId` — duplicate webhook deliveries record nothing.
- `async_payment_succeeded` flips the matching Pending payment to `Paid`; `async_payment_failed` flips it to `Failed` (the order returns to unpaid, never paid-then-reversed). Both are idempotent and tolerate out-of-order delivery. `Paid` rows count toward the order balance, plus `Pending` refunds (negative).
- Stripe payments insert a `Payment` row with `Method = Stripe`, `RecordedByUserId = null`, the appropriate `Status`, audit-logged with job actor `"StripeWebhook"`.
- Pay is allowed regardless of order state (payments continue after invoice issuance — see `OrderOperationRequirement.Pay`).
- The controller returns 503 when `STRIPE_STORE_WEBHOOK_SECRET` is unset and 400 for an unparseable or badly signed body. Exceptions thrown by the handler propagate (non-2xx), so Stripe retries; recording is idempotent on the payment intent.

### US-30.4: Record Deposit Returns and Refunds (Store admin)

**As** a Store admin, **I want** to credit returned deposits to a camp's order and book the refunds I send from the Stripe dashboard, **so that** every camp's balance shows what we owe them before any money goes out.

**Acceptance Criteria:**
- POST to `/Store/Order/{id}/RecordPayment` with a positive amount, method (`DepositReturn` | `Refund`, or for FinanceAdmin/Admin also `BankTransfer` | `WriteOff`), an external reference (e.g. Stripe refund id; required for `Refund` and `BankTransfer`, optional for `DepositReturn`), and optional notes. The full rules for bank transfers and write-offs are in `Store.md`.
- Step 1, `DepositReturn`: stored positive, so a paid-up order goes negative — the overage owed to the camp. Partial returns are just smaller amounts.
- Step 2, `Refund`: stored negative after the money is sent from the Stripe dashboard, bringing the order back to zero.
- Inserts a `Paid` `Payment` row with `RecordedByUserId = actorUserId`. Any other method is rejected. A deposit return is capped at the deposit still held (deposit total minus returns already recorded); a refund has no cap — a camp may have overpaid.
- Store admins only; never on a team order. Allowed in any order state (deposits come back after issuance).
- Audit-logged (`StorePaymentRecorded`) with the actor.
- *Cash entry (`Manual`) is not built.*

### US-30.5: Issue the Consolidated Factura (Treasurer)

**As** a Store admin (`StoreAdmin`, `FinanceAdmin` or `Admin`), **I want** to emit one Holded factura per order once the camp's purchases are finalized, **so that** the camp gets a single consolidated invoice rather than line-item-by-line-item paperwork.

**Acceptance Criteria:**
- POST to `/Store/Order/{id}/IssueInvoice` validates: order must be `Open`, must have at least one line, `IssuedInvoiceId` must be null, and Holded must be configured. New issuance and draft approval also require a zero balance and no pending refund; recovery of an already approved document is checked first and may proceed at a nonzero balance.
- Before issuing, each line's `UnitPriceSnapshot` / `VatRateSnapshot` / `DepositAmountSnapshot` is rewritten from the live catalog (nobodies-collective/Humans#816), so the document and the order agree forever after.
- Issues a full Holded `invoice` (with an upserted `client` contact) when the counterparty has name, address, and a tax id; otherwise a contact-less `sales-receipt`, allowed only at or below the simplified invoice limit on `/Settings#store` (default €400) — above it issuance is refused rather than downgraded. Each line resolves its Holded revenue account from the product's `HoldedRevenueAccountNum`; each product's kept deposit (charged minus returned) is one 21% line on the product's revenue account; returned deposits are listed in the notes only. After approval the order's Stripe and bank money is booked onto the invoice and reconciled in one go, then Holded emails the invoice (see Store.md, One-shot booking).
- The document is approved (a Holded draft books no revenue) and read back for its `document_number`, then written to an `Invoice` row (`OrderId`, `HoldedDocId`, `HoldedDocNumber`, `IssuedAt`, `IssuedByUserId`, full request/response payloads) in the same save that sets the order's `State = InvoiceIssued` and `IssuedInvoiceId`. A read-back that still reports a draft or lacks a document number leaves the order open without an invoice row; retries recover that same tagged document.
- Idempotent: re-issuing an already-issued order is refused without calling Holded. If an earlier attempt created a Holded document but failed before the local save, the retry recovers that same document by tag instead of creating a second one — and refuses if the order changed since. Every approved read-back, including first issuance, must match the calculated order subtotal (including deposits), VAT and total before the local save and issuance audit. A recovered draft must also match before approval; a mismatch leaves the order open and retries recover the same document rather than issuing another.
- Implemented per nobodies-collective/Humans#1029.

### US-30.6: Treasury Sync (Background)

**As** the system, **I want** to poll Holded for treasury entries that match outstanding `BankTransfer` payments, **so that** the order ledger stays in sync with what actually cleared the bank without Treasurer manual reconciliation.

**Acceptance Criteria:**
- The sync job would poll Holded for new treasury entries, attempt to match them to outstanding `BankTransfer` `Payment` rows by amount + counterparty, and store match results.
- Unmatched entries would be flagged for Treasurer attention.
- *Note: US-30.6 is not built. Store keeps no sync cursor; Finance owns the Holded bank-movement feed, so an implementation reads through it rather than a Store-side cursor.*

### US-30.7: Admin Aggregate Summary (StoreAdmin / FinanceAdmin / Admin)

**As** a `StoreAdmin`, `FinanceAdmin`, or `Admin`, **I want** a single page that aggregates a year's store activity across all camps, **so that** I can read top-line totals, spot under-paid camps, and audit per-product demand without opening order pages one by one.

**Acceptance Criteria:**
- `/Store/Admin/Summary` is gated by `StorePolicies.Read` (the same policy as the `/Store/Admin/Catalog` list); volunteers receive 403/redirect.
- Year selector at the top defaults to the active event year via `ISettingsService.GetActiveEventSettings()`, falling back to the clock's current year if there is no active event. `?year=N` overrides the default.
- Three projections render in this order, each as its own card:
  - **By-camp** — one row per order with Camp / State / Total due / Paid / Balance. Camp name links to `/Store/Order/{id}`. Columns are client-side sortable. A paid-status dropdown (All / Paid / Partial / Unpaid) filters rows in-place; classification rule: `Balance ≤ 0` → paid, else `Paid > 0` → partial, else unpaid. A footer summary row totals Total due / Paid / Balance across **camp counterparties only** (team orders are excluded so the totals reconcile: teams never pay, so their due would break `Total due = Paid + Balance`). **Totals use effective pricing** — Open orders use the live catalog price (same as the order page); InvoiceIssued orders use frozen snapshots.
  - **By-item** — one row per product (qty, revenue €), including deactivated products that still have lines in the year. Amounts use effective pricing (live catalog for Open orders).
  - **Cross-tab** — camps × products matrix with qty cells (blank for 0) and a per-product column-totals footer row. Both axes alphabetical. Column totals are consistent with by-item totals.
- Service surface: `Service.GetStoreSummaryAsync(int year, CancellationToken)` returns a `SummaryDto` composing the three projections.
- Single repository round-trip via `Repository.GetOrdersForCampSeasonsAsync` (orders with `Lines + Payments` eager-loaded), plus one camp-name batch via `ICampService.GetCampsForYearAsync` (projecting each camp's seasons for the year) and one product fetch via `GetAllProductsForYearAsync`. All aggregation is in-memory per the §Scale-and-Deployment rule in `CLAUDE.md`.
- Reachable from the admin nav under Store → "Summary" (gated by the same policy so it stays hidden for non-admins).

### US-30.8: Repair Legacy Rows (Store admin)

**Acceptance Criteria:**
- `/Store/Admin/OrderYears` lists orders whose stored `Year` is 0; the confirmed POST resolves each one's year from its camp season and audits it (`StoreOrderYearBackfilled`).
- `/Store/Admin/PaymentMethods` lists payments whose string `MethodName` is null; the confirmed POST copies `Method` into it and audits it (`StorePaymentMethodBackfilled`).

## Data Model

See [`Store.md`](../Store.md) for the full table schema. Summary:

| Entity | Table | Aggregate root | Cross-section linkage |
|---|---|---|---|
| `Product` | `store_products` | yes | none |
| `Order` | `store_orders` | yes | `CampSeasonId` (bare Guid → Camps) xor `TeamId` (bare Guid → Teams) |
| `OrderLine` | `store_order_lines` | child of `Order` | `ProductId` (intra), `AddedByUserId` (provenance) |
| `Payment` | `store_payments` | child of `Order` | `RecordedByUserId` (provenance, nullable for Stripe) |
| `Invoice` | `store_invoices` | yes (one per order) | `OrderId` (intra), `IssuedByUserId` (provenance) |

All cross-section linkage is bare `Guid` columns — no FK constraints, no nav properties (per `memory/architecture/no-cross-section-ef-joins.md`).

## Workflow / State Machines

### Order lifecycle

```
                  AddLine / RemoveLine / EditCounterparty (Lead, Open only)
                  RecordPayment (Store admin, any state)
                  Pay (Lead, any state — Stripe Checkout)
                  ▲
                  │
            ┌─────┴──────┐
   create   │            │   IssueInvoice
──────────► │   Open     │ ────────────────► InvoiceIssued
            │            │                          │
            └────────────┘                          │
                                                    │
                  RecordPayment / Pay continue ─────┘
```

- **Open**: lines/counterparty editable by the Camp Lead; Store admins can edit counterparty regardless of state. Payments accumulate.
- **InvoiceIssued**: the consolidated factura has been emitted to Holded. Lines and counterparty are frozen at the auth layer for Camp Leads. Payments continue (refunds, late bank transfers, post-issuance Stripe captures all hit the same row).

## Authorization

Resource-based via `OrderAuthorizationHandler` keyed on `OrderOperationRequirement` ({`View`, `Create`, `AddLine`, `RemoveLine`, `EditCounterparty`, `Pay`, `Delete`, `IssueInvoice`, `RecordPayment`, `RecordFinancePayment`, `DeletePayment`}). Logic for the camp-order operations (`Delete`, `IssueInvoice`, `RecordPayment`, `RecordFinancePayment` and `DeletePayment` are never granted to camp leads or coordinators; `RecordFinancePayment` needs FinanceAdmin/Admin, `DeletePayment` needs Admin, and a TeamsAdmin also gets `Delete` on team orders — see `Store.md`):

| Role | View | AddLine / RemoveLine / EditCounterparty | Pay |
|---|---|---|---|
| `Admin` / `StoreAdmin` / `FinanceAdmin` | any state | any state | any state |
| `TeamsAdmin` | any order (camp or team) | team orders only, `Open` only (no EditCounterparty) | denied |
| Camp lead/co-lead of the camp owning the order's `CampSeason` | any state | `Open` only | any state |
| Anyone else | denied | denied | denied |

`StoreAdmin` is the Store-domain superset (per `memory/code/admin-role-superset.md`): full access to catalog, orders, payments, and invoices. `FinanceAdmin` retains parallel access for accounting workflows. The shared check is `StoreRoles.CanAdministerStore`. A `TeamsAdmin` (`TeamsRoles.IsTeamsAdmin`) is a read-all-orders viewer that can manage team orders but only view camp orders, and is never granted `EditCounterparty`/`Pay` (team orders are non-billable).

## Cross-Section Dependencies

| Dependency | Used for |
|---|---|
| `ICampService` | resolve current user's lead camp season for the active year, fetch season name |
| `ITeamService` | department (team order) lookups: team name, top-level check |
| `IPermissionService` | coordinator check: `Store.TeamOrders` holdings on a department |
| `ISettingsService` | derive the active event year + time zone for OrderableUntil deadline gate |
| `IAuditLogService` | audit every write |
| `IStripeService` | Checkout Session creation; webhook signature verification; listing Store Checkout Sessions (`ListStoreCheckoutSessionsAsync`) for reconciliation |
| `IHoldedService` / `IHoldedWrite` | factura issuance, booking the order's money, team transfers and the chart check (treasury sync is not built) |
| `IBudgetService` / `IFinanceService` | team transfers' department accounts; the bank treasury for booking |
| `IUserService` | current-user resolution in the Store controllers |
| Backdoor (consumer) | `/api/backdoor/store/*` reads the accounting export through `IStoreAccountingRead` |

## Configuration

The Store section reads several environment variables — see `Store.md` *Stripe Connector* for the canonical contract. Summary:

- `STRIPE_STORE_KEY` — production-narrow Restricted API Key (`rk_*`) with `checkout_session:write` scope only.
- `STRIPE_STORE_WEBHOOK_SECRET` — webhook signing secret. Set manually in QA/prod; auto-stamped in PR-preview by the registrar.
- `STRIPE_STORE_WEBHOOK_REGISTRAR_KEY` — broader-scope key used by `StoreWebhookRegistrationService` to auto-register PR-preview webhooks. **Only set in PR-preview environments.**
- `Stripe:WebhookCleanupOwner` / `Stripe:WebhookCleanupRepository` — GitHub fork to query for currently-open PRs during cross-PR webhook sweep.

## Related Features / Sections

- [`Store.md`](../Store.md) — section invariants (canonical reference)
- [`memory/architecture/stripe-money-out.md`](../../../../../memory/architecture/stripe-money-out.md) — money-out rules: refunds, payouts and chargebacks dashboard-manual; refunds read back
- [`memory/code/stripe-restricted-keys.md`](../../../../../memory/code/stripe-restricted-keys.md) — production keys must be RAKs
- [`memory/architecture/provenance-fks-not-user-scoped.md`](../../../../../memory/architecture/provenance-fks-not-user-scoped.md) — Store FKs are provenance, not user-scoped data
- [`Camps.md`](../../../Humans.Camps/Docs/Camps.md) — `CampSeason` is the order's owning aggregate
- [`ticket-vendor-integration.md`](../../../Humans.Tickets/Docs/features/ticket-vendor-integration.md) — sibling Stripe integration; same RAK + dashboard-only-refunds discipline

- Line and billing-details refusals are returned as resource keys and localized by the member controller. Dependency failures are not interpreted as refusals or exposed as exception-message feedback.

- Checkout business refusals use localized resource keys and amounts. Actual Stripe faults retain Error diagnostics and show only generic localized checkout failure feedback.

- Duplicate or ineligible camp/department order creation returns localized feedback instead of throwing; successful creation still redirects to the created order.

- Invoice issuance distinguishes typed operator refusals from dependency faults; an external InvalidOperationException cannot be surfaced as an expected refusal.

- Manual payment and deletion feedback distinguishes typed operator refusals from persistence faults; expected refusals do not write money records or audits.
- An unresolved Stripe checkout prevents order deletion even when the order has become zero-balance. The service and delete affordance enforce this; deletion shares checkout/webhook coordination so an in-flight session cannot lose its order. Existing completion/expiry handling resolves the attempt, and recorded payment rows continue to prevent deletion.

Catalog validation and missing-product refusals are typed operator outcomes. Actual deactivation persistence/audit faults propagate; the catalog save form keeps generic failure feedback and private Error diagnostics.
