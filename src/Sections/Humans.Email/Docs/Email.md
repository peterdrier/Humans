<!-- freshness:triggers
  src/Sections/Humans.Email/**
-->
<!-- freshness:flag-on-change
  Outbox queue/retry semantics, pause flag ownership, SDK-free composer/processor split, communication-preference rules (cleared rows, merge fold) and unsubscribe token rules — review when Email service/repository/entity change.
-->

# Email — Section Invariants

**Purpose.** Email is Humans' gateway between members' inboxes and the rest of the system. Mail is full of complications — relay rate limits, retries, deduplication, branding that survives mail clients, unsubscribe law, per-category consent, bounces, GDPR — and no other section should have to handle them.

**Intention.** Sections hand Email finished content and a category (the member-to-member relay is the one message Email writes itself); Email owns everything after: queue, wrap, deliver, retry, pause, and what comes back from the recipient's mail server. Member choices are honoured before anything is sent, and every send is visible to admins.

**Vision.** A reliable, resilient, low-effort module that just works: mail goes out when and where it's needed, only to people who want or must get it, without tripping spam or "promotional" classification.

**Known gap: bounces.** Bounce handling is in scope — no other section can do it — but not built. `Sent` means only that the SMTP server accepted the message. A disconnect/QUIT failure after acceptance is logged as cleanup failure and cannot make the accepted message retryable. Redacted sends keep cleanup warnings limited to template name and failure type. How to receive and record delivery outcomes is an open design question (nobodies-collective/Humans#110).

## Concepts

- The communication-preferences gallery localizes its explanatory copy and labels in every supported culture. API identifiers and example values remain code; formatted arguments are HTML-encoded.

- An **Outbox Message** is a single queued email record with recipient, subject, rendered HTML body, status, retry metadata, and an optional link to `User`.
- The **Outbox Pause Flag** is a `settings_system_values` row keyed `IsEmailSendingPaused` (owned by the Settings section) that, when `"true"`, causes `ProcessEmailOutboxJob` to skip all delivery attempts on its next tick. Resuming flips it back to `"false"`.
- **Email Body Composition** is the sending section's job: each section builds its own `EmailMessage` (content plus routing policy) through its internal `<Section>Emails` builder, from its own resx set, and hands it to `IEmailService` (peterdrier/Humans#1651, `memory/architecture/email-templates-live-in-sender.md`). Email renders exactly one template itself — the facilitated volunteer-to-volunteer relay, built by `IEmailMessageFactory.FacilitatedMessage` for its three callers, Email's own personal send, Camps' contact form and Teams' send-as-team (which passes the team's group as `replyTo`) — and owns the shared wrap: `IEmailBodyComposer` / `BrandedEmailBodyComposer` and the two transports are internal. Authorized UI previews can pass a System or uncategorized message to the read-only `IEmailPreviewService`; it returns the exact canonical branded wrapper without enqueueing it. The section-internal `IEmailPreviewManagement.RenderMarkdown` is the second, generic preview seam behind the shared `_EmailComposer` component (Base), consumed only by this section's own `EmailPreviewController`: it renders arbitrary human-typed subject/Markdown through `SanitizedMarkdownRenderer` and the same branded wrapper, adding a placeholder (`#`) unsubscribe footer when the caller-supplied `MessageCategory` is opt-outable — no outbox row is created either way. The composer's **"Send to me"** button is an ordinary sender, not a preview: `ComposerSelfSendService` (section-internal, behind `EmailPreviewController.SendMarkdownToSelf`) builds an `EmailMessage` and hands it to `IEmailService.SendAsync` like any other section, so the same sanitized body is branded and logged by the outbox like any send, addressed to the signed-in human's own notification address as template `composer_self_test`, `MessageCategory.System`, with a localized `[Test]` subject prefix (peterdrier/Humans#1793). The composer also shows a read-only **"To:" line** from the caller-supplied `RecipientCount` / `RecipientSummary` / `RecipientUserId`; at or above `WarnRecipientCount` (default 25) it turns into a warning and the host form's submit asks for confirmation naming the count.
- **Every human-composed send renders through `SanitizedMarkdownRenderer`** (Base) — Markdig → `Ganss.Xss.HtmlSanitizer`, one pipeline, no bespoke HTML-encode/`<br>` path. Authored input controls are removed except disabled task-list checkboxes. Images (`<img src>`) are restricted to `https://` — `data:`, `http:`, and `javascript:` sources are stripped via the sanitizer's `FilterUrl` hook; `<a href>` keeps the sanitizer's broader allowance. `style` attributes are stripped outright (`AllowedAttributes.Remove("style")`) so a CSS `url(...)` (e.g. `background-image`) can't smuggle a non-`https://` fetch the `<img>` rule doesn't cover. `EmailInlineStyler` (section-internal) then walks the rendered HTML with AngleSharp and stamps inline `style` attributes matching `BrandedEmailTemplate`'s palette onto h1–h3/p/a/ul/ol/li/blockquote/table/th/td/hr/code/pre, since many clients strip `<style>` blocks; it runs once, inside `BrandedEmailTemplate.Wrap`, so every branded send and preview gets it for free.
- `IEmailService.SendAsync` and `IEmailOutboxProcessor.ProcessQueuedAsync` are marked `[ExternalWrite]`: the former can send a `DoNotPersist` message directly, and the latter reaches SMTP while draining. State-changing callers must detach request cancellation at their entry point.
- Recipient log properties use Base’s email redaction policy (at most two UTF-16 units plus masked local part and domain), including queue, suppression, SMTP and stub logs.
- **Delivery** is performed by `EmailOutboxProcessor` (section) via `IEmailTransport` (`SmtpEmailTransport` when `Email:SmtpHost` is set, `StubEmailTransport` when it is empty outside production). `ProcessEmailOutboxJob` (`Humans.Email/Jobs/`) is the Cron job that calls it through `IEmailOutboxProcessor`. The job records one `process_email_outbox` run outcome: success when the drain returns (including empty or paused runs), failure when it throws, preserving the exception for Cron. Individual message failures retain their persisted retry handling and do not fail a completed drain. The section-internal `IImmediateOutboxProcessor` (`CronImmediateOutboxProcessor`, `Humans.Email/Services/`, registered in `Section.cs`) is the trigger for an `EmailMessage.Urgent` message: it starts a Cron run of `email-outbox-process` now through `ICronRunNow` rather than waiting for the recurring tick, and runs after the current run when one is already going.
<!-- wheat: docs/plans/2026-09-16-production-readiness.md §Promotion rehearsal and recovery record -->
- Transport selection keys on the raw `Email:SmtpHost` setting (`Section.Register`), and `appsettings.json` defaults it to `smtp-relay.gmail.com`, so any host binds the real `SmtpEmailTransport` unless `Email:SmtpHost` is explicitly cleared. Removing SMTP credentials alone does not select `StubEmailTransport`.
- A persisted `EmailMessage.DeliveryId` reuses that logical delivery's outbox primary key: retries are no-ops while the row exists, even if their payload changes. Only the first enqueue records queue metrics or triggers immediate processing. Ordinary sends without a delivery id receive a new id each time. Retention/erasure removes this deduplication history; `DoNotPersist` bypasses it, and SMTP delivery retains its existing retry semantics.
- Personal facilitated-message GET and POST refuse tombstoned senders or recipients as not found before composing or queueing. POST validates both participants from its bulk lookup before passing them to the request builder. Merged aliases still resolve to available survivors under the existing self-message and opt-out rules.
- The personal message composer (`/Email/SendMessage/{id}`) links back to the recipient’s profile in its breadcrumb and Cancel action.
- **Communication Preferences** are a human's per-category email opt-out and in-app inbox switch (`MessageCategory`; [feature spec](features/communication-preferences.md)). System and CampaignCodes are always on. `ICommunicationPreferenceService` is the cross-section read; `ICommunicationPreferenceWrite` carries the two writes MailerLite's import makes; everything else (the recorded-row list used by Email’s own preference screens and panel, channel-aware updates, tokens, the copy) is the internal `ICommunicationPreferenceManagement`. The panel is internal and Email’s views invoke it by type; other sections use the enclosing user-part card.
- **Unsubscribe** is the no-login opt-out surface: `/Email/Unsubscribe/{token}` and the RFC 8058 `/Email/Unsubscribe/OneClick` POST. Category-aware tokens (Data Protection purpose `CommunicationPreference`, payload `{userId}|{Category}`, 90-day lifetime) redirect to `/Email/Guest/CommunicationPreferences`; legacy campaign tokens (`CampaignUnsubscribe` purpose) show the confirmation page and act on `Marketing`. Purposes and payload are unchanged from when Users served them, so tokens minted before the move still validate. Guest preferences and unsubscribe actions share `IUnsubscribeService.ValidateTokenAsync` for token validation, merge resolution and erased-account refusal. Guest preferences accept only category-aware tokens; legacy campaign tokens remain limited to Marketing unsubscribe.
- **One `IEmailService` implementation exists:** `OutboxEmailService` (Application, default — writes to the outbox). DI binds `IEmailService` to `OutboxEmailService`.

## Data Model

### EmailOutboxMessage

**Table:** `email_outbox_messages`

| Property | Type | Purpose |
|----------|------|---------|
| Id | Guid | PK |
| RecipientEmail | string | Delivery address |
| RecipientName | string? | Display name, max 256 characters to preserve accepted member names |
| Subject | string | Email subject line |
| HtmlBody | string | Rendered HTML body |
| PlainTextBody | string? | Optional plain-text alternative; composed bodies retain action URLs, paragraph/heading/list/line-break separation, block-container and quote boundaries without duplicating paragraph spacing, preformatted line breaks and indentation, and table captions with tab-separated cells and one line per row; when an unsubscribe URL is supplied, both HTML and plain text include the same localized label and URL, using the message culture rather than the ambient processing culture |
| TemplateName | string | Template identifier used to render this message |
| UserId | Guid? | Bare cross-section id — no FK constraint, no nav. The recipient the sender named on `EmailMessage.UserId`, never resolved from the address; null only for the three addresses no human owns (signup magic link, the ticket team's mailbox, a camp's contact address) |
| CampaignGrantId | Guid? | EF shadow property; retained, unwritten since nobodies-collective/Humans#1243: set only on rows queued before; nothing reads it. Kept until a drop is approved |
| ReplyTo | string? | Reply-To header value |
| ExtraHeaders | string? | JSON-encoded additional headers (e.g., `List-Unsubscribe`, `Feedback-ID`) |
| Urgent | bool? | `EmailMessage.Urgent` as sent; null on rows queued before the column existed (nobodies-collective/Humans#1247). Null and false both mean not urgent |
| Status | EmailOutboxStatus | Queued / Sent / Failed |
| CreatedAt | Instant | When queued |
| PickedUpAt | Instant? | When first picked up by the job |
| SentAt | Instant? | When successfully delivered |
| RetryCount | int | Number of delivery attempts |
| LastError | string? | Last delivery error message |
| NextRetryAt | Instant? | Earliest time for next retry attempt |

**Indexes:**
- `(SentAt, RetryCount, NextRetryAt, PickedUpAt)` — composite index for the processor's scan (`SentAt IS NULL AND RetryCount < max AND (NextRetryAt IS NULL OR NextRetryAt <= now) AND (PickedUpAt IS NULL OR PickedUpAt < staleThreshold)`).
- `UserId` — per-human outbox views.
- `CampaignGrantId` — kept with its unwritten column until a drop is approved.

### EmailDailySendCount

**Table:** `email_daily_send_counts` — never purged; the durable denominator for spam-rate
spikes seen in Google Postmaster, since `email_outbox_messages` is pruned after
`OutboxRetentionDays` (nobodies-collective/Humans#1195).

| Property | Type | Purpose |
|----------|------|---------|
| Date | LocalDate | UTC calendar day (part of the composite PK) |
| TemplateName | string | Template identifier (part of the composite PK) |
| SentCount | int | Sends that succeeded on this UTC day for this template |
| FailedCount | int | Send attempts that failed on this UTC day for this template |

**Composite PK:** `(Date, TemplateName)`. **Index:** `Date` — the dashboard's rolling-window scan.

### CommunicationPreference

**Table:** `email_communication_preferences` (Users decomposition commit 14; replaces Users' dropped `communication_preferences`)

| Property | Type | Purpose |
|----------|------|---------|
| Id | Guid | PK |
| UserId | Guid | Bare column, no FK or nav |
| Category | MessageCategory | Stored as string (max 50) |
| OptedOut | bool? | true = no email for this category; **null = historical cleared row**; reads treat it as the category default (resets and merges now delete the row) |
| InboxEnabled | bool | true = informational in-app notifications for this category show (actionable ones always do) |
| UpdatedAt | Instant | Last change |
| UpdateSource | string (100) | Who changed it — see [`update-source-attribution`](../../../../memory/code/update-source-attribution.md) |
| SubscribedAt | Instant? | First opt-in; never overwritten while non-null |

**Unique index:** `(UserId, Category)`.

**Preference ownership:** reads, writes, resets, merges and GDPR paths use only `email_communication_preferences`. Production `GET https://humans.nobodies.team/api/data-migrations` reported `{"key":"email.communication-preferences","pending":0,"done":true}` on 2026-11-03. The copy, fallback and Users projections/export are retired; Users' legacy table is dropped. Historical null `OptedOut` rows read as category defaults. New resets delete the row. Single-user reads and upserts resolve merged-away ids forward; explicit resets keep their raw key. Upserts refuse missing or tombstoned accounts before locks, persistence or audit. Member/guest updates check survivor locks (400 when locked, 401 when unavailable). Channel-only unsubscribe and MailerLite writes remain ungated and preserve inbox state and subscription time.

### MessageCategory

| Value | Int | Description |
|-------|-----|-------------|
| System | 0 | Critical account/consent/security notifications. Always on. |
| ~~EventOperations~~ | 1 | **Deprecated** — split into VolunteerUpdates + TeamUpdates. Kept for DB string compatibility. |
| ~~CommunityUpdates~~ | 2 | **Deprecated** — replaced by FacilitatedMessages. Kept for DB string compatibility. |
| Marketing | 3 | Mailing list, promotions. Default: off. |
| Governance | 4 | Board voting, tier applications, role assignments, onboarding reviews. Default: on. |
| CampaignCodes | 5 | Discount codes, grants, campaign redemption codes. Always on. |
| FacilitatedMessages | 6 | User-to-user emails relayed via Humans. Default: on. |
| Ticketing | 7 | Purchase confirmations, event info. Default: on. Locked on when user has a matched ticket order — Tickets says so through the `ICommunicationPreferenceLock` fan-out (nobodies-collective/Humans#1244): `CommunicationPreferenceService`'s member/guest toggle write refuses any locked category (`UpdatePreferenceAsync` returns `PreferenceUpdateOutcome.Locked`, controllers answer 400), and both preference pages render the row read-only from the same `GetLockedCategoriesAsync` union. Unsubscribe links and MailerLite writes are not gated. |
| VolunteerUpdates | 8 | Shift changes, schedule updates, volunteer notifications. Default: on. |
| TeamUpdates | 9 | Drive permissions, team member adds/removes. Default: on. |

`Humans.Email.Contracts`. Stored as string. The section-internal `MessageCategoryExtensions` (`Humans.Email.Services`) holds the rules: `IsAlwaysOn()` covers System and CampaignCodes, `DefaultOptedOut()` is Marketing only, and `ActiveCategories` is the display-order list (deprecated values omitted). Member names are persisted and carried in unsubscribe tokens, so they never change.

### EmailOutboxStatus

| Value | Description |
|-------|-------------|
| Queued | Awaiting delivery |
| Sent | Successfully delivered |
| Failed | Last attempt failed; may still retry until `RetryCount` reaches `OutboxMaxRetries` |

Stored as **string** (`HasConversion<string>()`, `HasMaxLength(20)`). The `Failed` status is a single bucket — there is no separate "permanently failed" status; whether a `Failed` row will be retried is determined by `RetryCount < OutboxMaxRetries` and `NextRetryAt`. There is also no `Sending` status — in-flight rows are tracked by `PickedUpAt` rather than a status transition.

### Settings key this section reads and writes

| Key | Purpose |
|-----|---------|
| `IsEmailSendingPaused` | When `"true"`, `ProcessEmailOutboxJob` skips processing. Read / written through `IEmailOutboxManagement.IsEmailPausedAsync` / `SetEmailPausedAsync`, which delegate to `ISettingsService` (the Settings section owns the `settings_system_values` table). The processor job also reads it through `IEmailOutboxManagement.IsEmailPausedAsync`. |

Per the Settings section's contract (`Settings.md`), each `settings_system_values` key is owned by its consuming section. Email owns this key (its semantics and the only reads/writes); persistence routes through `ISettingsService`. Do not touch this key from any other section.

Outbox configuration lives under `Email`: `OutboxBatchSize` and `OutboxMaxRetries` default to 10, and `OutboxRetentionDays` defaults to 120. The processor updates the `humans.email_outbox_pending` meter from the pending count after each completed batch.

## Routing

| Route | Auth | Controller action |
|-------|------|-------------------|
| `GET /Email/EmailOutbox` | `AdminOnly` | `EmailController.EmailOutbox` — outbox dashboard |
| `POST /Email/EmailOutbox/Pause` | `AdminOnly` | `EmailController.PauseEmailSending` — posted from the `/Settings#email` tab (peterdrier/Humans#1634) |
| `POST /Email/EmailOutbox/Resume` | `AdminOnly` | `EmailController.ResumeEmailSending` — posted from the `/Settings#email` tab |
| `POST /Email/EmailOutbox/Retry/{id}` | `AdminOnly` | `EmailController.RetryEmailOutboxMessage` |
| `POST /Email/EmailOutbox/Discard/{id}` | `AdminOnly` | `EmailController.DiscardEmailOutboxMessage` |
| `GET /Email/EmailPreview` | `AdminOnly` | `EmailController.EmailPreview` — rendered template gallery |
| `POST /Email/PreviewMarkdown` | Any authenticated human | `EmailPreviewController.PreviewMarkdown` — renders the caller's own typed subject/Markdown through the section-internal `IEmailPreviewManagement.RenderMarkdown`, for the `_EmailComposer` "Preview" button. Separate controller from `EmailController` because that one is `AdminOnly` at the class level and every compose form (not just admin ones) needs this. |
| `POST /Email/SendMarkdownToSelf` | Any authenticated human, rate-limited 5/min per human (`EmailComposerSelfSend` policy, registered in `Section.cs`) | `EmailPreviewController.SendMarkdownToSelf` — the `_EmailComposer` "Send to me" button. Queues one email to canonical `UserInfo.Email` from the same snapshot as the caller's name and surviving account ID. That resolved ID owns the outbox row and identifies both the audit subject and actor; takes no recipient. A post-send audit failure retains the successful response and logs Critical with the user ID; queue failures still propagate. 401 when signed out, 422 for missing/tombstoned accounts or the existing missing-address refusal. Unavailable accounts create no message or success audit. |
| `GET /Email/EmailOutbox/BackfillDailyCounts` | `AdminOnly` | `EmailController.BackfillDailyCountsPreview` — backfill review step (never-overwrite preview) |
| `POST /Email/EmailOutbox/BackfillDailyCounts` | `AdminOnly` | `EmailController.BackfillDailyCounts` — backfill confirm step |
| `GET /Email/Outbox` | authenticated | `MemberOutboxController.MyOutbox` — own outbox history; takes no user id. A body is shown only for mail that went to an address the account has confirmed: mail to any other address is an address-confirmation mail, and its link must stay readable only in that mailbox (the same rule applies to the admin view and the Article 15 export). Carries `[AllowBeforeActiveMembership]`, like the rest of own-profile maintenance. |
| `GET /Email/SendMessage/{id}` | authenticated | `FacilitatedMessageController.SendMessage` — the composer for a one-off message to another member; redirects to the profile for self or an opted-out recipient. Personal only: sending as a team is Teams' `/Teams/{teamId}/SendMessage/{id}`. |
| `POST /Email/SendMessage/{id}` | authenticated, anti-forgery | `FacilitatedMessageController.SendMessage` — relays the message through `IEmailMessageFactory.FacilitatedMessage` and `IEmailService`, then audits `FacilitatedMessageSent`. Same guards as the GET, re-checked. |
| `GET /Email/Admin/{id}/Outbox` | `UsersPolicies.Read` | `MemberOutboxController.AdminOutbox` — another user's outbox history. |
| `GET /Email/CommunicationPreferences` | authenticated | `CommunicationPreferencesController.Index` — the member's own preferences; takes no user id. Carries `[AllowBeforeActiveMembership]`. |
| `POST /Email/CommunicationPreferences/Update` | authenticated, anti-forgery | `CommunicationPreferencesController.UpdatePreference` — one category's email flag, carrying the stored inbox flag through (`[BindRequired]`; 400 on malformed binding or an always-on category); source `Profile`, through `UpdateOwnPreferenceAsync`, which reads the member from the caller and audits them. |
| `GET /Email/Guest/CommunicationPreferences` | `[AllowAnonymous]` | `GuestAccountController.CommunicationPreferences` — the profileless and unsubscribe-link variant; a valid `utoken` stands in for a session. |
| `POST /Email/Guest/CommunicationPreferences/Update` | `[AllowAnonymous]`, anti-forgery | `GuestAccountController.UpdatePreference` — source `Guest` when signed in, `MagicLink` via token. |
| `GET /Email/Unsubscribe/{token}`, `POST /Email/Unsubscribe/{token}` | anonymous | `UnsubscribeController` — confirm page (legacy campaign tokens) or redirect to the guest page (category tokens). |
| `POST /Email/Unsubscribe/OneClick` | anonymous, no anti-forgery by design | `UnsubscribeController.OneClick` — RFC 8058 one-click. |

The communication-preference routes moved from Users in decomposition commit 14 and took Email's URLs (the old `/Profile/Me/Notifications` redirect was dropped, no aliases); `/Gdpr/Guest/RequestDeletion` and `/Gdpr/Guest/CancelDeletion` went to Gdpr's `GuestDataController`.

## Actors & Roles

| Actor | Capabilities |
|-------|--------------|
| Any service / job | Build a fully-rendered `EmailMessage`, naming the recipient's `UserId`, through the sending section's own builder (e.g. `GovernanceEmails`, `UsersEmails`) — or, for the facilitated relay alone, `IEmailMessageFactory.FacilitatedMessage` — and hand it to the single `IEmailService.SendAsync(message, ct)`. The default `IEmailService` is `OutboxEmailService`, which writes the row to `email_outbox_messages`. |
| Admin (`AdminOnly` policy) | Pause / resume outbox at `/Settings#email` (peterdrier/Humans#1634). Retry a failed message (re-queue). Discard a failed message (delete). View the outbox dashboard at `/Email/EmailOutbox`, including the configured per-run batch limit, 90-day daily send/failure volume and top templates. Preview rendered templates at `/Email/EmailPreview`. Review then confirm a one-shot backfill of daily counts from retained outbox history. |
| Any authenticated human | View own outbox (`GET /Email/Outbox`, linked from the Profile page) — emails where `UserId` matches the signed-in user. Preview a composer draft (`POST /Email/PreviewMarkdown`) and send it to themselves (`POST /Email/SendMarkdownToSelf`). |
| Anyone with an unsubscribe link | Opt out at `/Email/Unsubscribe/{token}` or `/Email/Unsubscribe/OneClick`, or manage every category at `/Email/Guest/CommunicationPreferences?utoken=…` — no login. |
| UsersAdmin, Board, Admin (`UsersPolicies.Read` policy) | See a human's preferences read-only on `/Users/Admin/{id}` (`CommunicationPreferencesCardViewComponent`, an `AdminDetail` user part at weight 210, admin mode only). View another human's outbox (`GET /Email/Admin/{id}/Outbox`), reached from the "Email Outbox" card on `/Users/Admin/{id}` that Email contributes there as an `AdminDetail` user part (`OutboxCardViewComponent`, shown only to a `UsersPolicies.Read` viewer in admin mode). Everyone else gets the 403 from the controller and no card. |

## Invariants

- Only Admin sees the Community dashboard's email activity. It uses the outbox's daily send counts for the last 28 complete UTC days and shows the latest UTC day with recorded successful sends in the outbox dashboard's 90-day window.
- A queued personal facilitated message retains its success redirect if auditing fails afterward. The failure logs Critical with sender, recipient and contact-sharing details for reconciliation; queueing failures still propagate.

- Missing or empty unsubscribe tokens are invalid before Data Protection or user reads, including the new-category validator. The anonymous one-click path refuses a missing token rather than surfacing a token-decoding exception. Both token formats and the guest page's signed-in path reject an erased account, which the Users read returns as null. A merged ID that resolves to a living survivor remains valid.

- An absent, empty or whitespace-only `Email:SmtpHost` selects the logging stub outside production. Production always selects SMTP and still boots: a missing host fails at send time with an `Email:SmtpHost` diagnostic, so persisted messages follow normal outbox failure/retry handling rather than being marked sent by the stub. The health check reports SMTP as unconfigured. A nonblank host selects SMTP in every environment.
- SMTP transport owns and disposes each MIME message and its body after the attempt, including send and disconnect failures; cleanup does not change delivery acceptance or retry decisions.

- Communication preferences expose unsubscribe headers, browser links and token validation; raw token generation stays in the token provider used by those live paths.

- Preference labels and descriptions come from the localized Email resources; `ActiveCategories` is the UI roster. Retired enum names remain for stored preference and token compatibility, without separate unused display or deprecation helpers.

- Guest and shared-panel preference rows use one section-internal projection for category defaults, channel values and editability. The panel adds update attribution; guest token highlighting and authorization remain controller-owned.
- Member preference panels expose only the email toggle and preserve the stored inbox channel. Save requests reject redirects: an expired session restores the previous checkbox value and displays failure feedback.
- Guest saves disable both editable channels in that row and its matching one-click unsubscribe button until completion; failures restore the edited value. Other rows remain independent.
- Preference labels, descriptions, the clock-derived Ticketing year heading and lock note are localized on member and guest pages. Legacy Marketing pages and guest banners reuse translated category names; every checkbox, including locked/read-only ones, has an accessible channel-and-category name.
- Guest preference toggles and the highlighted unsubscribe button share one request encoder and HTTP-status check. Both include antiforgery and, when present, the unsubscribe token; each retains its own success and failure feedback.
- Preference reads and merges do not sort effective rows. The shared UI projection chooses active-category display order; the GDPR export projection retains ascending category order.

- The template gallery requests samples for `CultureCatalog.SupportedCultureCodes`; it owns sample personas, not a second supported-language roster.

- The unsubscribe footer uses `EmailMessage.Culture`, captured by opt-outable senders before their template scope ends, with English fallback for missing/unsupported culture. Regional codes use their supported base language. Shared composer previews use the viewer’s UI culture. The scalar is not stored: the outbox retains the already-rendered body; suppression, unsubscribe URLs/headers, and no-persistence system delivery keep their existing paths.

- Email links use the shared `Email:BaseUrl`, normalized by Shell to omit trailing slashes before a route is appended.

- Configured SMTP health probes propagate requested timeout/abort cancellation without logging or returning a connection failure; canceled probes start no connection.

- The shared composer preview renders only its latest request per modal. Earlier successes or failures cannot overwrite the current draft’s preview, and separate modals remain independent.
- Queued subjects fit the existing 1,000-character storage limit, counting Unicode scalars. If prefixes or substitutions exceed it, the header ends with an ellipsis and the complete subject is HTML-encoded at the start of the body before HTML/plain-text composition. Subjects already within the limit and direct non-persisted messages retain their content.

- Every outgoing email queued through `OutboxEmailService` writes a row to `email_outbox_messages` before any transport attempt — the audit trail for delivery. The single exception is `EmailMessage.DoNotPersist`, which hands the message straight to `IEmailTransport` and writes no row; it is set by `account_deleted`, because its recipient is a human the Article 17 cascade has just erased and a row would re-create their address, name and body. Its SMTP/stub transport logs contain only the template name and failure type, never erased identity, subject or exception contents. Such a message is never retried: retrying would mean keeping the address in order to retry with it.
- `ProcessEmailOutboxJob` (Cron, every minute — `*/1 * * * *`) selects rows with `SentAt IS NULL`, `RetryCount < OutboxMaxRetries`, `NextRetryAt <= now` (or null), and `PickedUpAt < now − 5 min` (or null). The batch is bounded by `OutboxBatchSize` and ordered **urgent rows first, then FIFO by `CreatedAt` within each class** — see the priority invariant below. Selected rows are stamped `PickedUpAt = now` to block concurrent runs from picking the same rows, then sent one at a time through `IEmailTransport.SendAsync` with a 1-second throttle delay between successful sends. A faulted run records a `failure` job-run metric and rethrows. Cancellation of the job shutdown token propagates without recording a success or failure metric; unrelated cancellation remains a failure.
- Outbox processing checks job cancellation before each message. Once an attempt starts, transport, its Sent/Failed record and the daily-count increment finish independently of shutdown. Pause/batch reads, pickup, throttle delay and the pending-count read retain the caller token. After cancellation is requested, the processor starts no further messages. The cancelled job token cannot interrupt recording an accepted send and leave it eligible for retry. Cancellation exceptions from detached Sent/Failed saves (including skipped test addresses) remain dependency failures even during shutdown, preserving the original cause and recording a failed job run. SMTP failures are logged before saving Failed state, so an outcome-save failure cannot hide the transport error.
- While `IsEmailSendingPaused = "true"`, the job returns immediately — no rows are picked up.
- **Urgent mail jumps the queue.** `GetProcessingBatchAsync` orders rows whose `Urgent` column is true ahead of every other row, then by `CreatedAt` within each of the two classes. Without this, a magic-link login lands behind whatever bulk mail is already queued and drains at the 1 send/second throttle — the user is locked out until the backlog clears (nobodies-collective/Humans#1122). The sender sets `EmailMessage.Urgent`: email verification (Users), magic-link login and signup (Auth), workspace credentials (Google). The immediate drain reads the same flag, so the two cannot disagree (nobodies-collective/Humans#1247).
- On success the row becomes `Status = Sent`, `SentAt = now`, `PickedUpAt = null`. On failure the row becomes `Status = Failed`, `RetryCount += 1`, `LastError = ex.Message` (bounded to 4000 UTF-16 code units without splitting a Unicode surrogate pair), `NextRetryAt = now + 2^(RetryCount+1) minutes`, `PickedUpAt = null`. Failed rows with `RetryCount >= OutboxMaxRetries` stop being picked up by future scans (they remain `Status = Failed` forever unless an admin retries or discards them). The job does not distinguish hard vs soft transport failures — preparation/transport exceptions increment the retry counter. Sent-state persistence and throttle failures propagate out of the batch without recording a failed delivery; a committed Sent row stays Sent even if its save acknowledgement fails.
- `Status = Sent` / `SentAt` records SMTP-server acceptance, **not** inbox delivery. Bounce processing is not built yet (the known gap above) — a message marked `Sent` may still bounce silently at the recipient's mail server. Admins watching the outbox dashboard see SMTP outcomes, not inbox outcomes.
- The Admin-only Operations row uses the same outbox statistics. It shows sends in the trailing 24 hours and either the queued count or the paused state. The Outbox link keeps its Admin-only policy.
- Admin retry resets a row to `Status = Queued`, `RetryCount = 0`, `LastError = null`, `NextRetryAt = null`, `PickedUpAt = null`.
- Recipient addresses ending in `@localhost` or `@ticketstub.local` are short-circuit-marked `Sent` without contacting the transport (test addresses; sending real mail to them would damage sender reputation). `EmailTestAddress` is the single definition used by the processor, daily-count backfill and direct `DoNotPersist` sends. Direct sends to these addresses skip the transport without a row or delivery metric; their skip log contains only the template name.
- `IEmailBodyComposer` is a section-internal abstraction so `OutboxEmailService` stays free of `IHostEnvironment`/configuration dependencies; the implementation (`BrandedEmailBodyComposer`) is section-internal too. `IImmediateOutboxProcessor` (`CronImmediateOutboxProcessor`) is section-internal the same way and registered in `Section.cs`.
- `IEmailPreviewService` is the cross-section seam for side-effect-free final-body rendering: `RenderSystemMessage(EmailMessage)` accepts only System or uncategorized messages (any other category, opt-outable or always-on, is rejected) for previewing a fully-built factory message. `IEmailPreviewManagement` (section-internal, extends it) adds `RenderMarkdown(subject, markdownBody, category)`, which renders arbitrary human-typed Markdown for the shared composer's "Preview" button and accepts any category, substituting a placeholder unsubscribe footer when it is opt-outable — its only consumer is `EmailPreviewController`, in this section. Both delegate to the same internal `IEmailBodyComposer`.
- **Daily send counts (nobodies-collective/Humans#1195):** `EmailOutboxProcessor` increments `email_daily_send_counts` at `(now.InUtc().Date, TemplateName)` once per send attempt — `SentCount` on success, `FailedCount` on failure — right after the matching `MarkSentAsync`/`MarkFailedAsync` call, so it inherits the same test-address exclusion (the `continue` for `@localhost`/`@ticketstub.local` fires before either). That increment is wrapped in its own try/catch (`EmailOutboxProcessor.TryIncrementDailySendCountAsync`): a tally write failure is logged and swallowed without interrupting the batch or changing its delivery outcome. The increment runs in its own `DbContext`/`SaveChangesAsync`, separate from `MarkSentAsync`/`MarkFailedAsync` — a crash between the two calls can silently drop one message's contribution to that day's count. Accepted as a documented, narrow-window risk rather than folded into one transaction, consistent with the same swallow-on-failure trade-off. The table is never purged; `CleanupEmailOutboxJob` only ever deletes from `email_outbox_messages`.
- **Daily send-count display:** the outbox controller orders UTC day totals newest-first. The service aggregates days without display ordering and still selects the ten highest-volume templates.
- **Daily send counts backfill:** the admin-triggered backfill (`EmailOutboxService.BackfillDailySendCountsAsync`, behind a review step per `memory/process/no-data-backfills.md`, audited via `EmailAuditActions.EmailDailySendCountsBackfilled`) aggregates retained `Sent` outbox rows by `SentAt`'s UTC date into `SentCount`. Per the issue nobodies-collective/Humans#1195 spec, **failures are never backfilled** — the outbox keeps only a message's final state, not the day (or count) of each attempt, so a failed row's actual failure day can't be reconstructed; `FailedCount` stays `0` for every backfilled row, and a template that only ever failed produces no row at all. It also drops today's UTC date entirely — not just existing (Date, TemplateName) keys for it — so a day the live processor has already started counting is never merged with a historical partial count (which would otherwise permanently undercount that day). Past that, it inserts only (Date, TemplateName) combinations that have no row yet — it never overwrites processor-written or previously-backfilled data, so re-running it is a no-op past the first pass.
- Once sending starts, the send and its success audit finish independently of the browser request.

- Legacy unsubscribe confirmation renders the token-resolved user through Human with no profile link or popover. The internal token result carries identity and category, without a copied display name; invalid, expired, category-aware and erased-account handling remain token-validator-owned.

- Personal facilitated-message forms require an explicit contact-sharing choice, including false. Missing or malformed choices redisplay a localized field error before queueing or auditing, rather than falling back to the checked default and disclosing the sender’s address.
- The facilitated-message composer renders its recipient breadcrumb and localized heading through Human using the recipient ID. Its model carries only a plain-text page title, and the form does not post a copied recipient name; delivery still resolves names and addresses from Users.

- **Communication preferences.** New and existing preference writes share one field mapping, preserving the first known subscription timestamp; merge categories share one mapping after winner selection. An unchanged write is a no-op (no row, no audit). Every change audits `CommunicationPreferenceChanged` on the user, with the signed-in actor where there is one. Erasure deletes every row and invalidates current and legacy unsubscribe tokens even inside their lifetime; the guest page refuses an erased account. Tokens for a merged-away account resolve to the survivor.
- `CommunicationPreferenceService` is also an `IUserDataContributor` (`CommunicationPreferences` slice: the recorded rows, ordered by category) and an `IUserMerge`: per category the later `UpdatedAt` wins (target keeps a known `SubscribedAt`, else takes the source's), a source-only category moves over, and the source's rows are deleted.
- `EmailOutboxService` is the section's `IUserDataContributor`. Article 15 exports the human's own outbox history under the `EmailOutbox` key — the same rows `/Email/Outbox` already shows them. Rows still keyed to an archived account merged into them (merges before peterdrier/Humans#1999 left them behind; newer merges move them) export under `EmailOutboxMergedAccounts`, read from the identity chain Gdpr passes to `ContributeForIdentityChainAsync` — Email never calls Users for it. Article 17 deletes **every** row with a matching `UserId`, whatever its status: the retention sweep only reaches `Sent` rows past the cutoff, so failed and queued rows would otherwise outlive the erasure. The deletion-confirmation mail that follows the cascade leaves no row to delete (`DoNotPersist`): it names the erased user, but writes nothing.
- On account merge, `EmailOutboxService` participates in Users' `IUserMerge` fan-out and its repository reassigns every outbox row's `UserId` from archived source to survivor in one save, regardless of delivery status. It changes no delivery/content fields and is safe to retry; the source account is tombstoned only after the fan-out completes.

## Negative Access Rules

- Regular humans **cannot** view another human's outbox or communication preferences; `/Email/CommunicationPreferences` takes no user id.
- Unsubscribe endpoints **cannot** enumerate accounts: a tampered or malformed token is `NotFound`.
- The composer's "Send to me" **cannot** reach anyone but the signed-in human: `SendMarkdownToSelf` takes no recipient parameter, resolves the address from the caller's own id, and is capped at 5 sends a minute per human.
- Services **cannot** send email by calling MailKit / `SmtpClient` / `IEmailTransport` directly — build an `EmailMessage` in the section's own `<Section>Emails` builder and route through `IEmailService.SendAsync`, which owns the outbox-versus-direct decision.
- The pause flag **cannot** be read or written by any non-Email code — other sections must not touch `settings_system_values` with key `IsEmailSendingPaused`. The processor job is the only Infrastructure-side reader and it goes through `IEmailOutboxManagement.IsEmailPausedAsync`.
- Outbox rows **cannot** be deleted except by `CleanupEmailOutboxJob` (retention-based), admin discard, or `EmailOutboxService.EraseForUserAsync` (GDPR Article 17). No service clears rows as a side-effect.

## Triggers

- Admin outbox backfill confirmation, pause, resume, retry and discard read their caller in `EmailOutboxService` and resolve it through Users before mutation. Merged sessions use the surviving account ID; anonymous, system and missing callers are denied without a write. Email sits below Auth and cannot read roles, so the Admin check is the route's `AdminOnly` policy.

- **On enqueue (`OutboxEmailService`):** row inserted with `Status = Queued`, `CreatedAt = now`, `RetryCount = 0`, `NextRetryAt = null`, `PickedUpAt = null`. Every message gets a `Feedback-ID` header (`<templateName>:<campaignId-or-none>:<category-or-none>:humans-nobodies`) serialised into `ExtraHeaders`, so Google Postmaster's spam-rate feedback loop can be attributed per template/category/campaign. For categories that are opt-outable and a message that names its user, the row is suppressed entirely if the recipient has opted out; otherwise unsubscribe headers (`List-Unsubscribe`, `List-Unsubscribe-Post`) join `Feedback-ID` in `ExtraHeaders` and a footer link is wrapped into the body. `DoNotPersist` messages get the same `Feedback-ID` on the direct-to-transport path (no outbox row).
- **On enqueue of an `EmailMessage.Urgent` message:** after the row is added (with `Urgent = true`), `IImmediateOutboxProcessor.TriggerImmediate()` is called to run the processor without waiting for the next minute tick. A trigger failure is logged without failing the successfully queued send; the recurring drain still delivers that row, and callers retain their send cooldowns. The one flag drives both the immediate run and the batch-priority ordering, so the two cannot drift. See the batch-ordering bullet above.
- **On batch pick-up:** rows in the batch are stamped `PickedUpAt = now` (block window 5 minutes).
- **On successful delivery:** `Status = Sent`, `SentAt = now`, `PickedUpAt = null`. The job then sleeps 1 second before processing the next message.
- **On delivery failure (any thrown exception):** `Status = Failed`, `RetryCount += 1`, `LastError = ex.Message` (bounded to 4000 UTF-16 code units without splitting a Unicode surrogate pair), `NextRetryAt = now + 2^(RetryCount+1) minutes`, `PickedUpAt = null`. Once `RetryCount >= OutboxMaxRetries`, the processor query stops returning the row.
- **On admin pause:** `IsEmailSendingPaused = "true"`. The service records the acting admin after the setting save.
- **On admin resume:** `IsEmailSendingPaused = "false"`. The service records the acting admin after the setting save.
- **On admin retry of failed message:** row reset to `Status = Queued`, `RetryCount = 0`, `LastError = null`, `NextRetryAt = null`, `PickedUpAt = null`. After the save, `EmailOutboxService` records `EmailOutboxRetried` with the acting admin and message ID.
- **On admin discard:** row is deleted from `email_outbox_messages`, then audited as `EmailOutboxDiscarded`.
- **`CleanupEmailOutboxJob` (Cron, weekly Sunday 02:15 UTC — `15 2 * * 0`):** deletes `Status = Sent` rows whose `SentAt` is older than `OutboxRetentionDays` (120 by default). Failures show on its Cron run history.

- Admin retry, discard, pause and resume require a signed-in caller before mutation. The service audits successful writes as `EmailOutboxRetried`, `EmailOutboxDiscarded`, `EmailSendingPaused` or `EmailSendingResumed`; missing messages and failed saves emit no success entry. Audit descriptions contain no recipient address or message content.

## Cross-Section Dependencies

- **Audit actions:** declared on `EmailAuditActions` (`src/Sections/Humans.Email/Contracts/EmailAuditActions.cs`), one `AuditActionDefinition` each, written through `IAuditLogService`: `FacilitatedMessageSent`, `CommunicationPreferenceChanged`, `EmailDailySendCountsBackfilled`, `EmailComposerSelfTestSent`, `EmailOutboxRetried`, `EmailOutboxDiscarded`, `EmailSendingPaused`, `EmailSendingResumed`. The class is public in `Humans.Email.Contracts` because Camps and Teams audit the facilitated messages they send with `FacilitatedMessageSent`.
- **Users:** no address lookup — every sender names the recipient's `UserId` on `EmailMessage` (nobodies-collective/Humans#1245). `IUserService.GetUserInfoAsync` resolves a merged-away preference read to its survivor. Users' merge orchestrator fans out to Email's two `IUserMerge` implementations; Email only mutates its own rows.
- **Tickets:** implements `ICommunicationPreferenceLock` (`TicketingPreferenceLock`), locking Ticketing for a matched ticket holder; the preference pages and `CommunicationPreferenceService`'s toggle write read every registered lock. Email names no Tickets type.
- **Consumers of `ICommunicationPreferenceService`:** Notifications (inbox switch), MailerLite (audience opt-outs and the import's `ICommunicationPreferenceWrite`), Debug (marketing set), Users (profile card's facilitated-message button), Teams (send as team: its profile buttons and composer refuse an opted-out recipient), and the views that name `MessageCategory`.
- **Campaigns:** queues campaign wave messages via this section, passing `CampaignId` for the Feedback-ID header. Email calls nothing back: delivery status is not mirrored onto grants (nobodies-collective/Humans#1243), and Email has no project reference to Campaigns.
- **Shifts:** `IShiftSignupService` sends approve/refuse/voluntell emails through this section.
- **Onboarding:** `IOnboardingService` sends welcome emails through this section on Volunteer activation.
- **Audit:** `IAuditLogService` records persisted admin outbox controls with the acting admin, without recipient or message content.
- **Settings:** `ISettingsService` — `EmailOutboxService` reads / writes the `IsEmailSendingPaused` key in `settings_system_values` through this service (the Settings section owns the table).

## Architecture

**Owning services:** `OutboxEmailService` (`IEmailService`), `EmailOutboxService` (`IEmailOutboxManagement`), `CommunicationPreferenceService` (`ICommunicationPreferenceManagement`), `UnsubscribeService` (`IUnsubscribeService`, internal)
**Owned tables:** `email_outbox_messages`, `email_daily_send_counts`, `email_communication_preferences`
**Owned SystemSetting keys:** `IsEmailSendingPaused`
**Status:** (A) Migrated.

- The section lives at `src/Sections/Humans.Email` with its cross-section surface in `Contracts/` (namespace `Humans.Email.Contracts`). Everything else — the entity, the repository, the body composer, the SMTP transport, the outbox admin surface — is `internal`.
- `IEmailOutboxRepository` (impl `src/Sections/Humans.Email/Data/EmailOutboxRepository.cs`) is the only file that touches `DbContext.EmailOutboxMessages`. The repository orders its batch off the row's `Urgent` column, and `OutboxEmailService` keys its immediate drain off the same message flag. The `IsEmailSendingPaused` row in `settings_system_values` is no longer read or written here — `EmailOutboxService` reaches it through `ISettingsService` (Settings section owns the table). Registered Singleton via `IDbContextFactory<EmailDbContext>` so it can be injected into services and the recurring job alike.
- **Decorator decision — no caching decorator.** Outbox is a sequential queue drain, not a hot-path read shape.
- **Cross-domain navs stripped:** `EmailOutboxMessage` carries no navigation properties at all — `UserId` and the retained shadow property `CampaignGrantId` are bare Guid columns in `EmailOutboxMessageConfiguration` with no FK constraint and no nav. A stale id is an accepted orphan on this append-only send log, pruned on age by `DeleteSentOlderThanAsync`. User display data resolves via `IUserService`.
- **`Humans.Email.Contracts` — everything consumed from outside the section:**
  - `IEmailService` + `EmailMessage` — the one transport entry point, consumed from the other section projects that send mail (Auth, Camps, Campaigns, Consent, Events, Google, Governance, Issues, Onboarding, Shifts, Surveys, Teams, Tickets, Users) plus the `Humans.Web` shell.
  - `IEmailMessageFactory` — one method, `FacilitatedMessage`: the volunteer-to-volunteer relay, the
    single template with no section vocabulary in it, consumed by Email itself, Camps and Teams (send
    as team, with the team's group address as the optional `replyTo`). Nothing else is
    added here; every other template belongs to the section that sends it.
  - `IEmailPreviewContributor` + `EmailPreviewPersona` + `EmailPreviewSample` — the fan-out a sending
    section implements to put its own templates in the `/Email/EmailPreview` gallery, so the gallery
    no longer names other sections' templates (peterdrier/Humans#1651). The gallery is built from the
    registered contributors alone, ordered ordinally by sample id, by the section-internal
    `IEmailPreviewManagement.RenderGallery` (the page never calls the fan-out itself); Email contributes the two
    facilitated-message samples through `FacilitatedMessagePreviews`, like any other section.
  - `IEmailPreviewService` + `RenderedEmailPreview` — read-only final-body rendering for
    authorized cross-section preview pages. It applies the same internal branded composer as the
    outbox, creates no outbox row, and deliberately rejects every category but System (or none),
    since another category's footer can depend on recipient-specific send policy.
  - `ICommunicationPreferenceService` + `CommunicationPreferenceSnapshot` (reads, including the bulk `GetPreferencesForCategoryAsync`), `ICommunicationPreferenceWrite` (MailerLite's update and reset), `MessageCategory`.
  - `ICommunicationPreferenceLock` — the fan-out a section implements to lock a category for a human
    (Tickets locks Ticketing for a matched ticket holder). The member and guest toggles refuse a
    locked category and render it read-only; unsubscribe links and MailerLite are not gated. The contracts leaf references only Base.
- **Section-internal abstractions** (`Humans.Email.Services`): `IEmailOutboxManagement` + `EmailOutboxMessageDto` (per-human history/count, cleanup, admin controls and dashboard stats; one scoped face of `EmailOutboxService`, consumed by `MemberOutboxController`, `OutboxCardViewComponent`, `CleanupEmailOutboxJob`, `EmailController` and the admin tile), `IEmailOutboxProcessor` (the distinct processor driven by `ProcessEmailOutboxJob`), `IImmediateOutboxProcessor` / `CronImmediateOutboxProcessor` (the urgent-mail trigger; in `Services/`, not `Jobs/`, because it is neither an `IRecurringJob` nor a `*Job`), `MessageCategoryExtensions` (static: always-on, default, display order), `EmailMessageFactory` (`IEmailMessageFactory`), `FacilitatedMessagePreviews` (`IEmailPreviewContributor`), `IEmailBodyComposer` / `BrandedEmailBodyComposer`, `IEmailTransport` / `SmtpEmailTransport` / `StubEmailTransport`, `EmailInlineStyler` (static, AngleSharp-based inline-style pass called from `BrandedEmailTemplate.Wrap`), `EmailPreviewService` (`IEmailPreviewService`), `EmailPreviewController` (`[Authorize]`, not `AdminOnly` — hosts `POST /Email/PreviewMarkdown`).
- **`EmailSettings` stays in `Humans.Base.Configuration` and is bound in Shell**, not in `Section.Register`: Auth's `SignInLinkUrlBuilder`, Email's own `UnsubscribeTokenProvider`, `SendReConsentReminderJob` and Email's own `SmtpHealthCheck` all read it. It is Base configuration the section is merely named after.
- **`EmailOutboxStatus` stays in `Humans.Base.Enums`.** Campaigns' retained `CampaignGrant.LatestEmailStatus` and Surveys' `SurveyInvitation` persist it on their own tables, so it is shared Base vocabulary rather than section-internal; its `Enum_EmailOutboxStatus_*` resource keys stay in `SharedResource` with it.
- **Resource set:** `Humans.Email/EmailResource.{resx,es,ca,de,fr,it,nl}` holds the `Email_CommPrefs_*` and `Email_Unsubscribe_*` keys of the preferences and unsubscribe pages (moved from Users in decomposition commit 14), and the `Email_FacilitatedMessage_*` keys (`Subject`, `Body`, `NoContactInfo` — the copy of the template this section still renders), the composer-self-test keys and the footer key, and the `Email_Outbox_*` keys of the member-facing outbox page (`/Email/Outbox`). The admin dashboard views carry no localized string; the "Email Outbox" admin card is localization-exempt. Every other section's transactional copy moved into that section's own resx set with its `<Section>Emails` builder, keeping the `<Section>_Email_*` prefix (peterdrier/Humans#1651).
- **Architecture test:** `tests/Humans.Email.Tests/EmailArchitectureTests.cs` pins the `OutboxEmailService` constructor shape and which side of the boundary each connector abstraction sits on. `tests/Humans.Integration.Tests/Controllers/EmailPageRenderTests.cs` is the step-12 render guard.

### Touch-and-clean guidance

- Do **not** call MailKit / `SmtpClient` / `IEmailTransport` directly from business code. Build an `EmailMessage` in your section's own `<Section>Emails` builder and route through `IEmailService.SendAsync`.
- Do **not** read or write the `IsEmailSendingPaused` `SystemSetting` key from outside this section.
- New message types add a method on the *sending section's* own `<Section>Emails` builder plus a sample on its `IEmailPreviewContributor` — never a method on `IEmailMessageFactory` or `IEmailService`. The single `IEmailService.SendAsync` (impl `OutboxEmailService`, which calls `IEmailBodyComposer` + `IEmailOutboxRepository.AddAsync`) is the one shared transport path.
- New headers (e.g., `List-Unsubscribe`, `Feedback-ID`) go in `ExtraHeaders` as JSON — do not add new columns per-header. The outbox schema is stable.
