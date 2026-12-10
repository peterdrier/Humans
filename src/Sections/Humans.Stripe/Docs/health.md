<!-- freshness:triggers
  src/Sections/Humans.Stripe/**
  tests/Humans.Stripe.Tests/**
-->

# Stripe — Target Shape

The shape this section is converging on, regenerated every section-doctor run and diffed
against the previous run's copy. Not a history: what the section *should* be today.

## 1. What the section does

It is the one place the organisation talks to Stripe, and it has two halves.

The live half translates. Someone buying from the Store gets a Stripe-hosted payment page;
when they pay, Stripe calls back and this section proves the callback came from Stripe and
says which checkout event it is. The Store also asks for the sessions, refunds and charges
Stripe holds so it can reconcile and book them. Tickets asks what a payment cost after Stripe's
cut. The ticketing platforms that charge into the Tickets account ask for that account's
movements and payouts over a period, a payment's fee, and whether their key can read what
they need. The section decides nothing about what a payment *means*.

The mirror half remembers. Every night, and when a finance admin presses Sync now, it copies
each configured Stripe account's ledger, payouts and balance into its own tables, replacing
that account's copy whole. Finance admins and the Board read it on `/Stripe`: does each
account's balance add up, who paid what, which rows a payout paid out, how much Stripe is
holding back. Finance reads each account's balance from it for cash on hand.

At boot a smoke probe checks the Tickets and Store keys still work; in throwaway preview
environments only, a registrar points Stripe's Store callbacks at this host and removes the
callbacks of previews that are gone.

## 2. The shapes

| Shape | Members | What the caller is asking |
|---|---|---|
| **Can I?** | `IsConfigured`, `IsStoreCheckoutConfigured`, `IsStoreWebhookConfigured` | "Is this capability wired up?" |
| **Take a payment** | `CreateCheckoutSessionAsync` | "Give me a URL that charges this order this amount." The only call that writes to Stripe. |
| **What did Stripe say?** | `ParseStoreCheckoutEvent` | "Is this callback genuine, and which checkout event is it?" |
| **What does the Store account hold?** | `ListStoreCheckoutSessionsAsync`, `ListStoreRefundsAsync`, `GetStoreChargeAsync`, `StorePaymentDashboardUrl` | Sessions for reconciliation; refunds and the settled charge to book; where a person issues a refund. |
| **What did a ticket payment cost?** | `GetPaymentDetailsAsync` | Fee buckets of one Tickets-account payment. |
| **Read a named account live** | `GetAccountLedgerAsync`, `GetAccountPaymentFeeAsync`, `FindAccountPaymentFeeAsync`, `CheckAccountAsync` | A ticketing platform's period ledger, one fee, a key check. |
| **What did the last sweep see?** | `IStripeMirrorService.GetEurBalancesAsync` and the `/Stripe` pages | Mirror reads; never call Stripe. |
| **Refresh the mirror** | `StripeMirrorSyncJob`, Sync now | One sweep at a time. |
| **Boot-time plumbing** | `StripeStartupSmokeService`, `StoreWebhookRegistrationService` | Jobs, not caller shapes. |

The live reads share one rule (§4): `null` says the section has nothing to hand back for a case
it checked, never that the call failed. The fee reads on a named account are the deliberate
exception: they never throw but on cancellation, so a fee never holds up a paid order.

## 3. Structure

```
Contracts/IStripeService.cs        the live seam and its DTOs
Contracts/IStripeMirrorService.cs  the mirror's one public read
Services/StripeService.cs          the live seam's implementation + StripeSettings
Services/StripeMirrorClient.cs     the sweep's Stripe reads + mirror account config
Services/StripeMirrorService.cs    sweep, page reads, GDPR contributor; internal IStripeMirrorAdminService
Services/StripeStartupSmokeService.cs, StoreWebhookRegistrationService.cs   boot jobs
Data/                              StripeDbContext, the one repository, migrations
Domain/                            mirror rows; StripeLedger (pure reserve maths)
Controllers/, Views/, Models/      /Stripe, English-only finance-admin pages
Jobs/StripeMirrorSyncJob.cs        the nightly sweep
Section.cs                         env-var binding, DI, admin nav, job, settings inventory
```

- The live seam and the mirror share only `StripeMirrorAccount` config: a named account's
  live reads and its sweep use the same key and `Stripe-Context`.
- `StripeSettings` stays in `StripeService.cs`: internal and one screen long.

## 4. Invariants

- No Stripe.NET SDK type appears on `IStripeService`, at any generic depth —
  `StripeConnectorArchitectureTests.IStripeService_PublicSurface_HasNoSdkTypes`.
- **Live reads return `null` only for the cases the section checks** (key or account unset,
  `permission_error`, no charge or balance transaction yet); every other `StripeException`
  propagates — `StripeServiceContractTests.Calls_OtherStripeFailure_Throw`,
  `StripeServiceContractTests.Reads_KeyLacksScope_ReturnNull`.
- **The checkout write throws** on a non-positive amount or unset Store key before any call,
  and rethrows a permission error —
  `StripeServiceContractTests.CreateCheckoutSession_NonPositiveAmount_IsRejected`,
  `StripeServiceContractTests.CreateCheckoutSession_StoreKeyUnset_IsRejected`,
  `StripeServiceContractTests.CreateCheckoutSession_PermissionError_Rethrows`.
- A superseded session that already completed gets no replacement —
  `StripeServiceContractTests.CreateCheckoutSession_SupersededCompleted_OpensNoReplacement`.
- `ParseStoreCheckoutEvent` never throws: an unset secret, a bad signature, a malformed payload
  or a non-EUR session is `null` —
  `StripeServiceContractTests.ParseStoreCheckoutEvent_SecretUnset_ReturnsNull`,
  `StripeServiceContractTests.ParseStoreCheckoutEvent_InvalidSignature_ReturnsNull`,
  `StripeServiceContractTests.ParseStoreCheckoutEvent_MalformedPayload_ReturnsNull`,
  `StripeServiceContractTests.ParseStoreCheckoutEvent_NonEuroCurrency_IsRejected`.
- **Amounts are EUR or nothing** on the live reads: a non-EUR balance transaction, fee entry,
  refund or charge throws; a non-EUR session rejects the whole list —
  `StripeServiceContractTests.ListStoreCheckoutSessions_NonEuroSession_RejectsList`,
  `StripeServiceContractTests.PaymentDetails_NonEuroFee_IsRejected`,
  `StripeServiceContractTests.StoreRefunds_NonEuroRefund_IsRejected`.
- A missing balance transaction is never an explicit zero —
  `StripeServiceContractTests.PaymentDetails_FeesPending_RecordsNoZero`.
- Fee reads on a named account never throw but on cancellation —
  `StripeAccountReadTests.ReadFee_StripeFails_LeavesFeeUnknown`.
- **A sweep fetches everything before it writes**, then replaces only that account's rows in
  one save; a failed fetch leaves that account's mirror and the others still sweep —
  `StripeMirrorSyncTests.Sweep_AccountFails_ContinuesOtherAccounts`,
  `StripeMirrorSyncTests.Sweep_OneAccount_LeavesOthers`.
- **A fetch never publishes a prefix or an SDK default**: a missing `has_more`, a repeated id,
  an incomplete record or wallet bucket, or the page cap throws —
  `StripeMirrorClientTests.Fetch_RepeatedItemIds_IsNotPublished`,
  `StripeMirrorClientTests.Fetch_IncompleteRecords_AreNotDefaulted`,
  `StripeMirrorClientTests.Fetch_IncompleteWalletBalance_IsNotPublished`,
  `StripeMirrorClientTests.Fetch_EndlessPager_Throws`.
- One sweep at a time across the job and Sync now — `StripeMirrorService.SyncAsync`.
- The mirror client makes list and retrieve calls only — `StripeMirrorClient.FetchAsync`.
- A member's export holds only rows whose buyer email is one of their verified addresses —
  `StripeMirrorSyncTests.Export_UnverifiedEmail_IsExcluded`.
- Board reads `/Stripe`; only Finance admins and Admins sync — `StripeController.SyncNow`.
- Neither boot job can block startup: each starts on `Task.Run` and ends its catch ladder on
  `Exception` — `StripeStartupSmokeService.StartAsync`, `StoreWebhookRegistrationService.StartAsync`.
- The registrar cannot act without `STRIPE_STORE_WEBHOOK_REGISTRAR_KEY`, and touches only
  `*.n.burn.camp` endpoints on `/Store/StripeWebhook` —
  `StripeBootJobTests.Registrar_NoOwnKey_StaysSilent`, `StripeBootJobTests.Registrar_UnownedHost_IsRefused`.

## 5. Seams

- **Booking the mirror into Holded.** Named as a later step in `features/stripe-mirror.md`,
  after Peter has reviewed the mirror. Not built.

## 6. Deliberately not done

- **No `I<Section>Write`.** The live write is an HTTP call; the mirror tables are written only
  by the sweep.
- **No retry, backoff or circuit breaker** on the live seam. The mirror alone makes bounded retries on 429s, as defined in [Stripe.md](Stripe.md#invariants).
- **No caching decorator.** The live seam exists to see Stripe's current state; the mirror is
  already a copy.
- **No refunds, payouts or chargebacks.** Dashboard-manual by standing decision
  (`memory/architecture/stripe-money-out.md`).
- **No bulk export of the mirror.** Buyer names and emails show on screen for a search only.
- **No localization.** `/Stripe` is an English-only finance-admin screen.
- **No demo story.** The mirror's data only arrives from Stripe.

## Load-bearing weirdness

- **`using Stripe;` stays at compilation-unit level, and no SDK type is qualified inline.**
  Inside `Humans.Stripe.*` the bare name `Stripe` binds to the section.
- **The registrar mutates `IOptions<StripeSettings>.Value` in place** to publish the signing
  secret Stripe just minted. It works because the scoped service holds the same cached
  instance, which is why `StripeService` may cache `settings.Value` in a field.
- **The registrar logs its success path at Warning.** It is the only on-host confirmation
  that the secret was stamped, and deployed environments filter Information.
- **The fetch reads the raw JSON beside the SDK objects.** The SDK turns a missing field into
  `false` or zero, and a sweep deletes what a fetch leaves out, so completeness is checked on
  the response body.
- **The sweep's success outcome is saved with `CancellationToken.None`.** Once an account's
  rows committed, shutdown must not leave its sync row saying Running.
- **`Humans.Stripe.Tests` is the one test project allowed to reference `Stripe.net`.**
- **The hosted services start unordered.** The smoke probe may log "webhook secret not set"
  moments before the registrar stamps one.

## History

| Run | Date | Headline | PR |
|---|---|---|---|
| 1 | 2026-09-04 | First doctor pass — one real bug (the only read that threw where its siblings return `null`, unreachable today because its one caller guards), the registrar's duplicate endpoint listing collapsed, and the prose trimmed of a shipped-work TODO, a type that does not exist and the G5 migration's provenance | peterdrier/Humans#1588 |
| 2 | 2026-10-26 | The null-versus-propagate rule pinned on every network call, the two smoke probes folded into one pipeline, the registrar on the SDK's event names, and Stripe.md's false rounding claim corrected | peterdrier/Humans#2160 |
| 3 | 2026-12-08 | The target rewritten to cover the mirror and the account reads, three dead defences dropped, the Store reads on the shared account reader, and Stripe.md's inbound and outbound lists matched to the code | peterdrier/Humans#2975 |
