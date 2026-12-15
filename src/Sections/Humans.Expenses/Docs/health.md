# Expenses — target shape

Derived fresh each section-doctor run, before any scan. The invariant doc is
`Expenses.md`; this file is what the section *should* look like, plus its health history.

## 1. What the section does

A member claims money back. They build a claim out of line items (a receipt they paid for, or
an invoice a contractor sent the association), attach the paperwork to each one, and send it in.
A claim books either to a budget account or to a pre-approval the member was granted; a
pre-approval brings its own account and is held by the claim from the moment it is sent. If the
budget the claim books to has a coordinator, or the pre-approval's program has a manager, that
person is meant to vouch for it first. Finance then reads the claim with the paperwork in front of
them and approves it, caps it at a lower figure, declines single lines, or sends it back with a
reason.

Approving it tells the member by email and books the claim into the association's accounting
system: one bill per line item, carrying only that line's own attachment, owed to that member,
trimmed so the bills add up to what was authorized. That is where this section's authority ends:
nobody here marks anything paid. Whether the member has been paid is read back out of the
accounting ledger and shown to them; the treasurer's bank, not this system, moves the money.

A finance admin may file, fix and send a claim for a member who cannot. Everything a person does
on someone else's behalf leaves a trail naming both of them, and the member's bank account number
is masked everywhere it is written out, except the accounting system's own API call and the audit
row that records who typed it.

## 2. The shapes

| Question shape | Asked by | Answered by |
|---|---|---|
| What claims are mine, what pre-approvals can I claim, and where do I stand with the association? | member | `/Expenses` |
| Start a claim, for me or (finance) for a member | member, finance | `/Expenses/New` |
| What is on this claim, and what may I do to it? | anyone who may see it | `/Expenses/{id}` |
| Change the claim's header, lines and files | submitter in Draft; finance until approval | `/Expenses/{id}/Edit` and the `/Expenses/{id}/Lines/...` pages |
| What is behind this invoice? | submitter, editors | `/Expenses/{id}/Lines/{lineId}/Proofs` |
| Which account gets paid for this claim? | submitter, finance | `/Expenses/{id}/Iban` |
| Show me that receipt | anyone who may see the claim | `/Expenses/Attachment/{attachmentId}` and its `View` twin |
| What is waiting on me? | member, coordinator, finance: one queue, scoped by who asks | `/Expenses/Review` |
| Move the claim along | submitter, first reviewer, finance | Submit, Withdraw, Endorse, CoordinatorReject, Decline line, Approve, Reject |
| Was my claim approved, and for how much? | member | the `expense_approved` email (`ExpensesEmails`) |
| Did this claim reach the accounting system? | anyone who may see it; finance re-queues | the Holded card and `HoldedRetry` |
| Push approved claims into accounting | nobody: the clock | `HoldedExpenseOutboxJob` and the outbox drain |
| How many claims wait on me? | the header badge | `INotificationMeterContributor` |
| Everything this member's claims hold; move them when accounts merge | GDPR export, account merge | `IUserDataContributor`, `IUserMerge` |
| A claim, its files, its push state; the review queue; bookings for reconciliation | Finance pages, Backdoor's finance API | `IExpenseReportService`, `IExpenseHoldedBookingService` |

Structural facts follow from the table. **Every decision is taken from the claim's own page**,
never from a queue row: the queue lists and links. **The outbox is the only writer that is not a
person**, which is why it is the only path with retries, a backoff and a write-off. **Other
sections read claims and never write one**: Finance and Backdoor ask the same read questions the
section's own pages ask and get the same answers, under the same view rule.

## 3. Structure

- **One page per question.** A controller action per row above: resolve the actor, load the
  claim, ask the authorization handler, hand off to a service, redirect. A controller branch the
  rules could have answered is a second copy of the rules.
- **One copy of who may do what.** `ExpenseCaller` holds the actor by operation by status rules
  (finance admin, submitter, first reviewer), the services enforce them and the authorization
  handler asks them. Every per-claim permission a page renders or an action checks is an operation
  there; nothing hand-rolls an ownership check beside it.
- **Two services, one state machine.** `ExpenseReportService` owns the member's side (drafts,
  lines, files, IBAN, submit, withdraw, finance corrections) and the reads; `ExpenseReviewService`
  owns the decisions (endorse, reject, line decline, approve, finance reject, push re-queue) and the
  coordinator queue. They share one transition lock, so a submit, withdraw or header change never
  interleaves with an approval. A transition validates, makes one repository write (plus the grant
  write it pairs with, in one transaction), and audits what it did.
- **One repository** owning the section's tables, each write atomic and status-gated, returning
  DTOs only.
- **The background processor owns the Holded conversation and the queue semantics**; the job is
  a shim. **One cap allocation** (`PayableAllocation`) is read by the push, the detail page and the
  audit text.
- **The public surface is what another section consumes**: `Section`, `IExpenseReportService`
  and `IExpenseHoldedBookingService`. A read with no outside caller stays on the internal
  `IExpenseReportManagement`.
- **One answer to "who reviews this claim first?"**: the category's coordinator (the Endorse
  permission on the category's team, asked of Permissions) or, for a pre-approved claim, a manager
  of the grant's program (asked of Preapprovals). The handler, the services and the queue all ask
  the same question.

## 4. Invariants

The authoritative list is `Expenses.md`; these are the ones a change is most likely to break
silently.

- **The payee is the submitter, snapshotted.** Submit copies the submitter's profile IBAN and legal
  name into the claim, never the actor's (`Services/ExpenseReportService.cs#SubmitCoreAsync`); the
  Holded push pays from that snapshot. The claim's own IBAN page refreshes it only while the claim
  is pending approval (`Services/ExpenseReportService.cs#RefreshPayeeIbanSnapshotAsync`), and
  refuses to clear it then (`Services/ExpenseReportService.cs#SaveSubmitterIbanAsync`).
- **Approved closes the claim.** Approve and finance-reject accept only Submitted or
  CoordinatorEndorsed (`Data/ExpenseRepository.cs#ApproveAsync`,
  `Data/ExpenseRepository.cs#FinanceRejectAsync`); endorse and coordinator-reject only Submitted
  (`Data/ExpenseRepository.cs#CoordinatorEndorseAsync`,
  `Data/ExpenseRepository.cs#CoordinatorRejectAsync`); withdrawal only Submitted or
  CoordinatorEndorsed (`Data/ExpenseRepository.cs#WithdrawAsync`). No payment state is stamped on
  a claim.
- **Payable is the only figure payment math uses**: the smaller of total and cap
  (`Contracts/ExpenseReportDto.cs#Payable`).
- **Proof rows never reach the total or Holded** (`Data/ExpenseRepository.cs#AddLineAsync`,
  `Services/PayableAllocation.cs#Allocate`).
- **The cap allocates greedily in line order**, and a line past the cap gets no Holded doc and no
  upload (`Services/ExpenseReportBackgroundProcessor.cs#PushPerLineDocsAsync`).
- **A retried push resumes from what it recorded.** A line's doc id is written the moment Holded
  issues it (`Data/ExpenseRepository.cs#SetLineHoldedDocIdAsync`), an upload is stamped
  (`Services/ExpenseReportBackgroundProcessor.cs#UploadLineAttachmentAsync`), and a legacy
  single-doc claim resumes onto its one doc
  (`Services/ExpenseReportBackgroundProcessor.cs#ResumeLegacySingleDocPushAsync`).
- **A grant and its claim move together.** Submitting a pre-approved claim claims the grant,
  changing or withdrawing releases it, approving consumes it, each in the same transaction as the
  claim's own write (`Services/ExpenseReportService.cs#SubmitCoreAsync`,
  `Services/ExpenseReportService.cs#UpdateHeaderCoreAsync`,
  `Services/ExpenseReportService.cs#WithdrawCoreAsync`,
  `Services/ExpenseReviewService.cs#ApproveCoreAsync`).
- **Transitions never interleave** (`Services/ExpenseReportService.cs#TransitionLock`).
- **A viewer sees the whole claim or nothing**; a refused read answers like a missing one
  (`Services/ExpenseReportService.cs#ViewAsync`, `Controllers/ExpensesController.cs#RequireReportAsync`).
- **Masking is a rule about output, not storage.** The approval email and the GDPR export carry the
  masked form (`Services/ExpenseReviewService.cs#SendApprovedEmailAsync`,
  `Services/ExpenseReportService.cs#ContributeForUserAsync`); the one unmasked write is an IBAN
  audit row whose actor is not its subject (`Services/ExpenseReportService.cs#DescribeIbanChangeAsync`).
- **The drain does nothing without a Holded key and runs one at a time**
  (`Services/ExpenseReportBackgroundProcessor.cs#DrainHoldedOutboxAsync`), and a written-off push
  is listed on the review queue (`Data/ExpenseRepository.cs#GetFailedOutboxReportIdsAsync`).

## 5. Seams — specified but unbuilt

- **Travel lines (Mileage and PerDiem) cannot be created.** The forms and endpoints are gone; the
  service methods, enum members, `PerDiemKind` and `TravelReimbursementConfig` remain so existing
  lines still render, total and submit. Turning it back on is restoring the controller actions and
  their forms. Retained deliberately, not dead code.
- **Deleting a Draft.** A draft is abandoned, not removed.
- **Recategorise after push.** `UpdateIncomingDocTag` outbox events drain to a log line: Holded v2
  has no tag endpoint, so the correction is made inside Holded. The enum member survives so old
  rows drain instead of poisoning the queue.
- **"Waiting on the coordinator" in the queue.** The queue does not tell claims waiting for a
  coordinator from those waiting for Finance; coordinator presence never gates Finance approval.

## 6. Deliberately not done

- **No caching decorator.** Claim data is mutable, per-user and low-traffic.
- **No pagination.** Every claim loads and sums in memory, by design.
- **No proof-coverage check against the invoice amount.** VAT and fees mean the figures
  legitimately differ; the page shows both.
- **No SEPA generation, no paid flag.** Payment left this section on purpose
  (nobodies-collective/Humans#1134).
- **No history page of its own.** The section emits the audit-log view component and lets Audit
  own the read and the render.
- **No concurrency token on a claim.** Repo-wide rule.
- **No per-line category.** The whole claim books to one account.
- **No demo story yet** (`Section.cs`, the `NoDemoStory` attribute).

## Load-bearing weirdness

Settled decisions that read as accidents. Do not re-litigate these.

- **`Approved` is terminal, and paid or unpaid is derived from the Holded creditor balance.**
  Blending local claim rows into that ledger nets a local claim against a Holded debit whose
  matching credit is never shown.
- **A trimmed line books its receipt at face value plus a negative adjustment line**, so each doc
  matches its receipt and the cap is visible inside Holded.
- **Two places a claim's Holded documents live.** Claims pushed before per-line docs keep their one
  doc id on the report; newer ones carry an id per line. `ExpenseReportDto.HoldedDocIds` folds the
  two.
- **A finance admin's edit does not send a claim back a step**, and the edit window closes at
  approval because the Holded push is queued in that same transaction.
- **`IbanSet` audit rows written by somebody else carry the IBAN unmasked**, so a wrongly typed
  account traces to who typed it.
- **A rejection leaves the cap standing**, until a decider changes it on their next form. Peter
  confirmed this 2026-08-27.
- **Coordinator endorsement is a route, not a gate.** Finance may approve straight from Submitted;
  the audit entry is the control. Peter confirmed this 2026-08-27.
- **Historical SEPA and paid audit actions stay in the GDPR export** although nothing writes them:
  the audit log is immutable.
- **The approval email is sent after the approval commits**; a missing address or a failed send is
  logged, never turned into a failed approval. Peter confirmed this 2026-09-26.
- **Finance admins hold every coordinator capability**, named as finance admin in the audit entry.
  Peter confirmed this 2026-09-26.
- **Expenses has no member nav entry.** `/Expenses` is reached from the Budget pages, the
  pre-approval pages and the approval email. Peter confirmed this 2026-10-16.
- **Withdrawal is never done on a member's behalf**, though a finance admin may do everything else
  for them.
- **`Humans.Expenses` references `Humans.Budget` and `Humans.Audit` themselves**, not only their
  contracts leaves, because a view component and a resource key live in the section projects.

## Health history

| Run | Date | Headline | PR |
|---|---|---|---|
| 1 | 2026-08-26 | Gates nothing asked for, removed or queued; docs trued to the code | peterdrier/Humans#1537 |
| 2 | 2026-09-26 | Finance admins endorse; approval email failure no longer fails the approval; read interface folded; Edit page, submit error and docs trued to the code | peterdrier/Humans#1827 |
| 3 | 2026-10-13 | Docs and guide trued to the code; dead attachment link and resx keys gone; coordinator check asked of Teams; the queue shows every claim its viewer can sign off; GDPR export and merged-member timeline completed | peterdrier/Humans#1973 |
| 4 | 2026-12-15 | IBAN and line-page rules and the reviewer's audit label moved behind `ExpenseCaller` and the review service; endorse and approve gates pinned; docs trued; self-review question to Peter | peterdrier/Humans#3197 |
