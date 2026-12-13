<!-- freshness:triggers
  src/Sections/Humans.Finance/**
  src/Sections/Humans.Expenses/Services/ExpenseReportService.cs
  src/Sections/Humans.Holded/Services/HoldedClient.cs
  src/Sections/Humans.Holded/Jobs/HoldedSyncJob.cs
-->
<!-- freshness:flag-on-change
  Business-process narrative — review when the approval flow (coordinator endorsement), the SEPA payout/booking surface (/Finance/Creditors, /Finance/Sepa), or the Holded sync loops change shape. The Status section dates fast by design.
-->

# Expense reimbursement — the end-to-end business process

**This is a business-process doc, not a code spec.** It describes how money actually moves from
"a member paid for something" to "the books add up to zero", including the manual steps, the
external parties, and who wears which hat. Code invariants live in [`Finance.md`](Finance.md); the
[payout use cases](features/sepa-payout.md) describe treasurer tasks. When this doc and the code disagree about
behavior, the code docs win — when it's about *process*, this doc wins.

Finance is the section where the outside world shows up: **Holded** (accounting system, shared
with the accountant), **Banco Sabadell** (the bank), **Pleo** (cards), the **accountant**, and
behind them the **Spanish state** (an asociación's books are legal records). The treasurer —
currently Peter — is the human in the loop for everything that touches real money.

## The process

Happy path. When something needs fixing it gets more complicated.

1. **A member enters an expense report** (`/Expenses`).
2. **The department coordinator approves it**, setting a max if the report goes over what's
   allocated — the coordinator knows their department better than the treasurer does. Only when
   the category has a budget coordinator; with none assigned the report goes straight to step 3.
   A report filed against a pre-approval has no category, so the program's named managers do this
   first review in the coordinator's place.
   This step is the expected route, not an enforced gate: the treasurer can approve straight from
   Submitted when there is a rush, and the approval's audit entry records that they did.
3. **The treasurer (finance admin) also approves it.**
4. **The report is uploaded to Holded** for the accountant, and because math. **One purchase
   document per bookable line** (proof rows don't get their own doc): each line becomes its own
   Holded purchase doc carrying that line's attachment, so what the accountant registers matches
   the underlying legal documents. The report's subject/note stays in Humans — each doc's
   description is its line's description plus a reference back to the report. When the approvers
   capped the payout below the receipts total, the lines book in order until the cap runs out: the
   line the cap lands inside books at face value with a negative "authorized maximum" adjustment on
   the same account, and any line entirely past the cap is **not booked at all** — nothing is
   reimbursed for it, so Holded holds no record of it (the report's own audit trail and detail view
   say so). A report pushed before per-line docs existed keeps its single report-level doc.
   The member gets a Holded contact with a creditor account. A member without a contact yet is
   created as an
   *acreedor* (contact type `creditor`), which Holded mints in the **410 series** (e.g. `41000004`)
   — deliberately apart from the **400-series** *proveedores*, the ordinary vendors paid by direct
   invoice. Members onboarded before this carry a 400-series account and keep it; the binding, not
   the range, is what ties an account to a member either way (`/Finance/Creditors` reads the whole
   `40000000`–`41999999` block). A push leaves an already-linked contact untouched (Holded's PUT is a
   full replacement that would reset the account); the nightly creditor link check carries a later
   name or IBAN change to Holded by rewriting the whole contact, and flags a contact whose account
   moved instead of following it.
5. **Holded tells Humans** that the member with that account is now owed, say, €132.45. Visible
   at the top of `/Expenses` and on `/Finance/Creditors`.
6. **On pay day the treasurer selects who gets paid** on `/Finance/Creditors`, confirms the batch
   on a review page, and generates a **SEPA file** (pain.001.001.09) — a bank file saying pay Sally 123, Joe 243, Fred 321, to the
   right IBANs.
7. **The file is uploaded to the bank** by the treasurer plus a second verifier, checking the
   totals (3 payments, totaling ####). Then the money goes bye-bye.
   - **7-A.** The member receives the money in their account. This can take a day or two —
     Spain isn't fast.
8. **The bank movements sync back to Holded** as individual transfers — visible in Holded's
   Treasury on the Sabadell account as soon as the bank posts them, waiting to be reconciled.
9. **Humans reads the bank line through Holded, not from the bank.** It never mirrors bank
   movements; `/Finance/Sepa` asks Holded's treasury feed for the outgoing Sabadell line that paid
   each transfer, and pairs them on amount and date (Sabadell debits one line per transfer but
   drops the remittance text; a line whose text does name the creditor account is matched on that
   too). Booking is driven by that line, never by a click alone. Humans mirrors only Holded's
   *journal*, where the money doesn't appear until booked.
10. **Humans tells Holded which creditor account each transfer settles.** Booking posts payments
    against the member's open purchase docs and one journal entry for anything else the balance was
    built from (a loan the member made, say), so the €123 lands on account `40000004` and the math
    adds up to zero; the bank line is then reconciled in Holded against those payments. A sweep
    every two hours books unattended only the lines whose text names the account. A line matched on
    amount and date alone waits for the treasurer: **Book** on one transfer, or **Book file**
    on `/Finance/Sepa` when every transfer in the file has exactly one line. A line that debits
    a whole file at once is a **Process** click. The next ledger sync after booking is what updates
    the cached balance.
11. **When it all adds up to zero, we're done.** After that post-booking sync, the balance
    disappears from `/Expenses` and `/Finance/Creditors` — until then the pages still show the
    pre-booking balance.

## Why it's built this way

It's not exactly cake, but the shape is deliberate: **appropriate controls where we could get
robbed, automation everywhere else.**

- Human approval before anything reaches the books (steps 2–3): the treasurer always, plus the
  coordinator (or, for a pre-approved report, the program's manager) wherever there is one.
- The bank upload (step 7) — the one step that irreversibly moves money — stays manual, with the
  treasurer and a second verifier checking the totals.
- Settlement booking (step 10) posts unattended only when the bank line's own text names the
  creditor account; anything matched on amount and date alone needs a finance admin's click, so a
  guess never posts payments into the books.
- Everything around those control points is automated: the Holded push, the balance reads, the
  SEPA file generation, the sync loops.
- Holded is the source of truth for what's owed (the balance is derived from its daybook, never
  tracked in Humans), and Humans posts nothing outside a booking — settlement goes through
  Holded's own payment API, plus one journal entry for whatever no open document covers, so the
  accountant sees a normal ledger.

## Status

Steps 1–11 are in production, plus:

- **Booking runs itself.** The two-hourly sweep (`sepa-bank-booking`) books each transfer once
  its Sabadell line appears; `/Finance/Sepa` keeps the manual Book, Book file and Process
  buttons for what the sweep leaves to a human, and Withdraw for a transfer the bank cancelled.
- **The 17–18 Oct outbox race** pushed the same expense lines into Holded two or three times
  (430 extra purchase documents, €25,325.24, 20 members) before a payout file was generated
  from the inflated balances. `/Finance/HoldedDuplicates` removes the extras; a member with
  duplicates cannot be paid out until they are gone, and the nightly expense reconciliation
  logs a warning while any remain.
- **The reconciliation report** (`/Finance/ExpenseRecon`, peterdrier/Humans#2207) compares what
  Humans approved with what Holded's ledger holds: every line by account, description and amount, and
  every member's account split into expense purchases, SEPA payments and other movements. It runs nightly at 03:30 and logs "Expense recon: 0 problems" or a warning with the
  counts, and `/Finance/Creditors` shows a red banner while it has problems. The race went
  unnoticed until a payee's amount looked wrong; this makes the next one visible the next morning.
