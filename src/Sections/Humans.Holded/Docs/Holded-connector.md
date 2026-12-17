<!-- freshness:triggers
  src/Sections/Humans.Holded/Services/IHoldedClient.cs
  src/Sections/Humans.Holded/Contracts/Holded*.cs
  src/Sections/Humans.Holded/Services/HoldedClient.cs
  src/Sections/Humans.Holded/Services/Holded*Dto*.cs
  src/Sections/Humans.Holded/Services/HoldedClientOptions.cs
  src/Sections/Humans.Holded/Services/HoldedTransport.cs
  src/Sections/Humans.Holded/Services/HoldedJson.cs
  src/Sections/Humans.Holded/Services/HoldedCallLog.cs
  src/Humans.Base/Http/ApiClientBase.cs
-->

# Holded — Connector Invariants

Thin typed-`HttpClient` surface to the **Holded API v2** (`https://api.holded.com/api/v2`,
Bearer auth, cursor pagination). This doc covers the *connector*. The **Holded vertical
section** it belongs to (ledger mirror, sync, `/Holded` admin screen) has its own doc:
[`Holded.md`](Holded.md).

## Concepts

- A **Purchase Document** in Holded is the org's incoming invoice/expense record. Expenses
  creates one per approved expense report, **booked to its 629 expense account at creation**
  (`items[].account`); tags are never written (dead v1 workaround). Only the single GET
  (`GetPurchaseDocumentAsync`) returns `notes` (null when absent or blank) — the v2 list never
  does (verified live 2026-10-21) — which is how Finance confirms a document the push wrote
  twice before deleting it. `DeletePurchaseDocumentAsync` and `DeleteContactAsync` are the
  deletes, reached through `IHoldedWrite` by Finance only: both by its duplicate removal, and
  the contact delete also to retract a creditor contact minted by a run that lost the member's
  binding race.
- A **Sales Document** is the org's outgoing revenue record, in two kinds behind one
  `HoldedSalesDocumentKind`: a full `invoice` (identified contact required) and a
  `sales-receipt` (*factura simplificada*, no contact). They share one payload shape and one
  pipeline — create → **approve** → read back — because a Holded draft books no revenue and
  carries no document number. Store creates them per camp order, with `items[].account` per
  line. `items[].account` is the chart account's **id**, not its 8-digit number.
- The **API key** is bound from the `HOLDED_API_KEY_V2` env var only — never `appsettings.json`,
  never logged. Jobs and pages no-op cleanly when it is unset (PR-preview / local dev).
- Errors are classified at the client boundary: `HoldedTransientException` (5xx, network,
  timeout, persistent 429) is retry-eligible; `HoldedPermanentException` (other 4xx, unreadable
  page bodies and malformed creation responses) is not. One carve-out: `ApprovePurchaseDocumentAsync` treats Holded's 400 "Document
  already approved" as success (logged at Warning), so a retried push does not write itself off.
- Every call is metered into the singleton `IHoldedCallLog` (in-memory queue) with its
  `X-RateLimit-*` headers; the Holded section drains it to `holded_api_calls`. The plan-tier
  budget (~2,000 calls/month) is the real allowance — `GET /usage`'s `limit` is Holded's
  billable-overage ceiling, not the plan budget; the usage read exposes only its period and call count.

## Invariants

- Contact creation accepts no custom user id: Holded v2 cannot write it. Finance keeps the user-to-contact binding locally.
- Purchase detail reads parse only approval time, notes and payment details. Identity, document number, totals, balances and tags come from the list mirror where needed; unused detail metadata cannot fail approval, note sync or payment-reference reads. Other connector reads omit unused sales status, bank origin, per-line purchase amounts and secondary usage metadata.
- Every HTTP send goes through `HoldedTransport`, which owns Bearer authorization, retry, the
  call-meter record and the timed-operation log. It derives from Base's `ApiClientBase`, which
  supplies lazy base-address setup, send-failure classification and the cursor page walk. The metered endpoint name is
  the operation's method name.
- An error message never carries an IBAN: 4xx bodies and the preview of a page without `items`
  are masked (JSON strings decoded first, plain text through the same IBAN formatter) before
  truncation. `HoldedPermanentException.ResponseBody` keeps the raw body for business checks.
- 429 with `Retry-After` is honored (wait capped at 60 s) and retried once for content-free
  GETs. HTTP-date waits retain their fractional remaining seconds and round up to the delay's millisecond
  precision, so a future retry date is never rounded down to an immediate retry; past dates still retry immediately. Every write, including a bodyless sales-approval POST,
  surfaces it as transient immediately.
- Cursor pagination (`{items, cursor, has_more}`, `limit` ≤ 200) runs to completion or
  **throws** — a truncated list is never returned, because list results feed replace-semantics
  reconciliation where a short fetch would delete live rows.
  Repeated cursors fail immediately instead of refetching pages until the endpoint's cap.
  A page with no `items` array, or with a null item, fails the read too: dropping either would
  hand reconciliation an incomplete or empty list.
- An accepted create (purchase, contact, sales document, expense account) must answer with a
  nonblank id. A null body, a missing or blank id, or an unreadable success body fails as
  `HoldedPermanentException`, so a caller records failure instead of repeating an accepted
  create or persisting an unusable reference.
- An accepted payment or ledger posting never throws on an unreadable id: it returns an
  `unconfirmed:` reference instead, because the money already moved. A payment's id is the one
  new `payments_detail` entry matching amount, date and treasury on a re-read of the document
  (the POST answers `{"status":"paid"}` alone); an entry's id comes from its own response body.
  Callers must not repeat a posting because its reference is unconfirmed.
- Expense-account reads need only `account_num` and `id`; the unused name is not parsed. Both fields, and chart account `id`, are required. Missing numbers or missing/null/blank IDs fail the complete read with `HoldedPermanentException` before callers can provision or invoice from an incomplete account map.
- Account numbers, supplier account numbers, ledger entry numbers and ledger line numbers must be integral. Numeric forms such as `40000001.0` are accepted; fractions are rejected instead of truncated. An unreadable contact fails the complete list with `HoldedPermanentException`; valid contacts are never returned as a shortened replacement dataset.
- Purchase-document IDs must be nonblank; a missing/blank ID fails the complete read with `HoldedPermanentException`, so Finance never syncs an empty document identity. Approved (`draft: false`) purchase documents require a non-null `payments_pending`; a missing balance fails the complete read with `HoldedPermanentException`. Otherwise Finance could omit an unpaid invoice and post a journal remainder instead. Drafts and unknown approval states may omit the balance and read as 0; neither is bookable.
- Sales-document totals are required: a missing or null `total` fails as a permanent connector error before Store can finish issuance or compare a recovered invoice. Explicit zero remains valid.
- A sales-document read returns its `lines` (v2's name for v1's `products`) as name, units, unit price and the line's `tax`, which the v2 spec defines as the primary tax percent (the document-level `tax` is an amount); not yet confirmed against a live read. The read follows an approval, so a line without a readable `units`, `price` or `tax` never fails it: the document reads as having no lines, with a warning.
- Sales-document detail IDs must be nonblank when returned; an absent/null ID retains the requested-ID fallback. Contact lists reject unidentified rows rather than omitting them from mirror replacement or live contact matching. Tagged sales-document searches reject unidentified matches, including whitespace IDs, rather than returning an incomplete recovery result.
- Accounting-account debit, credit and balance are required decimal strings. Missing or null totals reject the complete page with `HoldedPermanentException`; they never become fabricated zero balances.
- A `ledger-entries` item is exactly `id, entry_number, line, date, type, description,
  doc_description, account, debit, credit, tags[], checked`. `id` is the journal entry's id
  (shared by all its lines) and is read as `EntryId`; `checked` (Holded's manual ledger tick)
  as `Checked`, false when absent. `doc_description` and `tags` are not read.
- `ledger-entries` dates arrive as `DD/MM/YYYY` (parsed via `HoldedLedgerDatePattern` in
  `DateFormattingExtensions`); purchases/contacts dates are ISO. Decimals arrive as strings.
- A purchase document's `approved_at` is ISO with or without a UTC offset: with one it is that
  instant; without one it is Europe/Madrid local time. Null or empty reads as not approved; any
  other unparsable value fails the read with `HoldedPermanentException`.
- The live `ledger-entries` API's `end_date` is **exclusive** — an entry dated `end_date` itself
  is never returned. `ListLedgerEntriesAsync` requests `end_date = to + 1 day` so its own `to`
  parameter stays inclusive for callers; without this, same-day entries never reach the ledger
  mirror even though account balances already include them.
- Bank movements (`GET /treasury/accounts/{id}/bank-movements`, read only by the bank-feed mirror sync) carry
  no `date` key: a line's date is `booking_date` (what Holded stamps on the payment leg and ledger
  entry at reconciliation), falling back to `value_date`. Both are ISO 8601 with an offset and the
  date part is taken as given, never shifted to Europe/Madrid. A line with neither date is skipped
  and logged, except a **pending outgoing** one: it could be a SEPA rival, so it fails the read with
  a `HoldedPermanentException` whose `BankMovementId` names it, unless the caller passes that id in
  `skipUnreadableDateIds` (Finance does so after three stuck sweep runs, peterdrier/Humans#1946).
- Currency is EUR-only. Multi-currency is out of scope: a purchase or sales document read with a currency set to anything but EUR logs a warning (document id and currency) and is read unchanged, amounts as euros; an absent currency is EUR (peterdrier/Humans#2040).
- Line taxes are Holded **tax keys**, scoped by direction: `s_iva_21` / `s_iva_0` on sales
  documents, `p_iva_21` on purchases. The decimal separator is dropped, not rounded —
  7.5% is `s_iva_75`.
- Post-issuance corrections are a *factura rectificativa* in Holded, never a mutation of the
  issued document — the same reason there is no doc-update endpoint below.
- `CreateContactAsync` POSTs and never PUTs. v2's contact PUT is a full replacement (every omitted
  field, `supplier_record` included, resets), so a partial update mints the contact a second creditor
  account ([`holded-contact-put-is-full-replacement`](../../../../memory/code/holded-contact-put-is-full-replacement.md)).
  The one PUT is `UpdateContactIdentityAsync`'s read-merge-write: `GET /api/v2/contacts/{id}`, refuse
  (nothing written) when the body is not a JSON object or its `supplier_record.num` is not the caller's
  expected account, set `name` / `iban`, and `PUT` the object back with every other field verbatim,
  unknown ones included, except where the GET and PUT shapes differ: `supplier_record` and
  `client_record` come back as `{num, name}` but the PUT takes only the number (it answers 400
  otherwise), and `extra_emails` exists only in the GET, so they ride in the PUT's comma-separated
  `email`.
- There is **no tag/doc-update endpoint in v2**; recategorizing a pushed doc is done inside
  Holded (reclassify the line) and the ledger mirror picks the correction up.
- The deletes are `DELETE /api/v2/purchases/{id}` and `DELETE /api/v2/contacts/{id}`. A 404
  on the contact delete (already gone) is success, logged at Error; a 404 on the purchase delete
  throws like any other 4xx. Holded refuses to delete a purchase document that carries a payment.
  The routes are not documented in this repo; unverified against Holded's published reference.

## Cross-Section Dependencies

Inbound: this section only: its mirror syncs (ledger, accounts, documents, contacts, bank movements,
usage) and `HoldedWrite`. Outbound: none — the connector owns no tables and no UI.

## Architecture

**Owning surface:** `IHoldedClient`, its impl `HoldedClient` and the `IHoldedCallLog` singleton are
`internal` in `Humans.Holded/Services/`, so the compiler stops any other section from calling Holded. Connector-only DTOs and `HoldedClientOptions` are internal beside the client in `Services/`.
The DTOs carried by `IHoldedService` and `IHoldedWrite` and typed exceptions remain public in
`Contracts/`. Finance uses the purchase mirror directly, never a connector list shape. All of it is registered by this
section's `Section.cs`.

`HoldedClient` holds the purchases, sales, contacts, accounting and treasury calls over one
`HoldedTransport`: their wire payloads, parsing and endpoint-specific failure rules; `HoldedJson` holds the shared wire-value readers and null-omitting serializer
options.

**Consumers outside the section:** none, and none can compile: every other section calls only
`IHoldedService` and `IHoldedWrite`.

**The jobs live with their sections.** `HoldedSyncJob` is in `Humans.Holded/Jobs/`, a shim over
this section's own `IHoldedNightlySync`; `HoldedExpenseOutboxJob` is in `Humans.Expenses/Jobs/`,
a shim over `IExpenseReportBackgroundProcessor`. A job is free to sit in its own section because
`AddOrUpdate<T>(id, …)` is keyed on the job id, not on the declaring type. Neither job references
this section's connector types directly — each section names its own concrete job class in its
`ISectionJobs` and registers that job's DI, and Shell schedules whatever the sections yield.

**GDPR** — the connector owns no per-user data. Finance's own `Service` (exposed as
`IFinanceService` / `IFinanceWrite`) is the `IUserDataContributor` that exports the member's
`finance_holded_creditor_contacts` binding.
