<!-- freshness:triggers
  src/Sections/Humans.MailerLite/**
  tests/Humans.MailerLite.Tests/**
  tests/Humans.Integration.Tests/Controllers/MailerLitePageRenderTests.cs
-->
<!-- freshness:flag-on-change
  Import classification/reset rules, "Humans - " group write guard, audience framework and universal Marketing opt-out exclusion, idempotency invariants, and admin routes. Review when MailerLite services, audiences, client, or architecture-test pins change.
-->

# MailerLite — Section Invariants

Orchestrates Humans ↔ MailerLite synchronisation. Inbound import + outbound audience management.

## Concepts

- **MailerLite subscriber** — a row in ML's `subscribers` collection. Has `status ∈ {active, unsubscribed, unconfirmed, bounced, junk}` and `subscribed_at` / `unsubscribed_at` / `opted_in_at` timestamps. Tracks the `groups` the subscriber belongs to. Humans reads subscription and unsubscription timestamps for preference reconciliation; the connector omits unused vendor names, source and opt-in timestamp.
- **Consumed vendor timestamps** parse strictly as UTC with Base’s `MailerLiteTimestampPattern`; missing, null or empty values stay null, and invalid values fail parsing.
- **Import plan** — the classified result of pulling the MailerLite `Website` group's subscribers and matching against Humans's user/email/preference state, plus a Humans-side pass that flags Marketing opt-ins the prior whole-account import wrongly set (see **Reset**). Built fresh on every preview/commit; never persisted between runs.
- **Apply** — executes an import plan: creates contacts, attaches verified users, deletes unverified UserEmail rows that block contact creation, updates Marketing preferences per the conflict rule, resets (deletes → null) Marketing flags caught by the reset pass, writes one summary audit.
- **Reset (marketing flag)** — a Humans-side cleanup decision: a Marketing opt-in written by the erroneous whole-account import (`UpdateSource = "MailerLiteSync"`, opted-in, no prior consent) on someone **not** in the `Website` group is deleted, reverting the category to "no preference" (null) — never to opt-out. GDPR remediation; cutoff for "prior consent" is hardcoded in `MailerLiteImportService.BadImportCutoff`.
- **Audience** — a code-defined `IMailerLiteAudience` implementation whose `MailerLiteGroupName` starts with `"Humans - "`. Membership is computed from Humans state and synced into the ML group by `MailerLiteAudienceSyncService` (opt-in Cron job, no default schedule — enabled by setting `MailerLite:AudienceSyncCron` — + on-demand admin button). All audiences derive from `MailerLiteAudienceBase`, which applies universal Marketing opt-out and pending-deletion exclusions (see Invariants).

## Data Model

MailerLite (the vendor) stays the system of record for subscriber state; Humans reads it via the API, and classifier writes route through other sections' services (`UserEmailService`, `AccountProvisioningService`, `CommunicationPreferenceService`).

The section owns `mailerlite_sync_states` (`MailerLiteDbContext`, nobodies-collective/Humans#1082): **current** sync state, one row per key, overwritten on every run — never history.

| Column | Meaning |
|--------|---------|
| `Id` | Row identity; the `entityId` the run's audit entry points at, stable across runs. |
| `Key` | The `IMailerLiteAudience.Key`, or `import-reconciliation` for the import run. |
| `LastSyncAt`, `Summary` | When it last ran and the prose the dashboard renders. |
| `GroupId`, `GroupName`, and the count fields | The audience push's outcome. Left at their defaults on the reconciliation row, which carries its numbers in `Summary`. |

## Routing

- `/MailerLite/Admin` — dashboard
- `/MailerLite/Admin/Import` — preview (GET)
- `/MailerLite/Admin/Import/Commit` — apply (POST)
- `/MailerLite/Admin/Audiences/{key}/Sync` — on-demand audience push (POST)
- `/MailerLite/Admin/SyncAll` — "Push All": push every audience in one action (POST)
- Single-audience and Push All summaries share the result’s counter formatting; batch summaries sum completed results and separately report audiences that failed.
- `/MailerLite/Admin/Refresh` — manual MailerLite cache refresh (POST)
- `/MailerLite/Admin/Audiences/{key}/Debug` — per-audience debug (GET) — paged/sortable sections (expected, currently-in-ML, to-add, to-remove, non-primary diagnostic); Apply button posts to the existing `/Sync` action

All routes are `AdminOnly`.

The services check too, through `MailerLiteCaller`: import apply needs a signed-in Admin, and audience sync needs a signed-in Admin or the system (the scheduled job, audited under its job name). Each reads the caller itself; no actor is passed in.

`MailerLite:BaseUrl` is applied when an API call creates its HTTP client. URI and HTTP failures use the framework behavior; registration adds no URL validation or tolerance. Failed reads publish no cache snapshot; writes report failure.

Malformed `MailerLite:ApiKey` or `MailerLite:ApiVersion` headers also fail at the API-call boundary with `HttpRequestException`, before any request. The diagnostic names the settings and omits the raw parsing exception and header values, so a failed dashboard read reports unavailable without exposing credentials.

## Actors & Roles

| Actor | Capabilities |
|-------|--------------|
| Any authenticated human | none — section is admin-only |
| Admin | view dashboard, run import preview, commit import, push one audience, Push All, refresh the MailerLite cache, view the per-audience debug screen |

## Invariants

- Subscriber subscription, unsubscription and opt-in timestamps reject supplied non-string values before cache replacement. Missing, null and empty-string timestamps remain absent; malformed date strings still fail the read. A failed snapshot refresh discards cached subscribers, groups, status totals and the fetch timestamp; subsequent reads must refresh successfully before import or audience decisions can use account data.

- Account status totals compare subscriber statuses case-insensitively, matching import classification. Unknown statuses remain in the subscriber snapshot, are excluded from named counters, and log Warning with their value. Refresh and deletion use the same summary calculation.

- Expected audience-preview HTTP failures and timeouts remain visible at Warning without exception stacks. Dashboard summary/group/drift timeouts render the existing unavailable-state error while preserving local counts; requested cancellation propagates. Dashboard audience-statistics HTTP warnings retain status and reason without an exception stack. Unexpected subscriber assignment/removal exceptions log at Error with exception details; the sync still counts the failed operation and continues.

- Import commits reject binding errors with HTTP 400 and a Warning before rebuilding or applying a plan, so a malformed numeric limit cannot become an unlimited import. A valid blank limit still applies the whole plan; positive limits retain their existing per-outcome throttle.

- Shared table currency and number cells use the selected UI culture; numeric sort values stay invariant.

- Audience debug expected/to-add rows use canonical `UserInfo.Email`, including verified-secondary fallback when no verified primary exists, and exclude missing or whitespace-only addresses like the actual sync.

- Audience debug tables normalize the requested page and allowed page size once before slicing. Rows and pager state use the same available page, including the last page for oversized requests and page one for empty tables.

- Audience debug shows expected members, current group members, proposed additions, proposed removals and a non-primary-address diagnostic. Current members include suppressed subscribers; additions exclude suppressed addresses, while removals include suppressed members even when expected, matching Apply. The diagnostic matches verified Users addresses and compares the subscribed address with `UserInfo.PrimaryEmail`; it is separate from the canonical `UserInfo.Email` used for expected membership and has no independent apply path.
- Debug tables have independent page, size, sort and direction state. Allowed sizes are 20/50/100/200, default 20; name is the default sort, email is available everywhere, and subscription time only for the current-member list. Apply confirms add/remove counts and posts to the existing audience Sync action; dashboard Refresh updates the remote snapshot.


- `IMailerLiteService` exposes reads + narrow outbound writes: `CreateGroupAsync`, `AssignSubscriberToGroupAsync`, `UnassignSubscriberFromGroupAsync`, `BulkImportSubscribersToGroupAsync`, and `DeleteSubscriberAsync` (GDPR Article 17 erasure, nobodies-collective/Humans#853).
- Audience-management writes target an ML group whose `Name` starts with `"Humans - "`; `MailerLiteClient` runtime-rejects those against non-`"Humans - "` groups with `InvalidOperationException` (pinned by `MailerLiteClientWriteGuardTests`). `DeleteSubscriberAsync` takes no group — erasure targets a subscriber, not a group, so the group guard does not apply.
- All `IMailerLiteAudience` implementations target group names starting with `"Humans - "`. Pinned by `MailerLiteArchitectureTests.AllAudiences_UseHumansPrefix`. Audience keys and group names are unique across registrations (pinned by `Audiences_GroupNames_AreUnique`).
- Every audience excludes humans who have **explicitly opted out** of Marketing (a Marketing `CommunicationPreferenceSnapshot` with `OptedOut` true, read once per sync through Email's `ICommunicationPreferenceService.GetPreferencesForCategoryAsync`) — applied centrally in `MailerLiteAudienceBase.ComputeMemberUserIdsAsync` after the subclass computes its raw set, because MailerLite rejects opted-out addresses regardless of audience. Humans with no Marketing preference (null) or who opted in (false) are kept. For Marketing audiences this is subsumed by their stricter opted-in filter. Pinned by `MailerLiteAudienceBaseTests`.
- Every audience also excludes humans waiting out their deletion grace period (`UserInfo.IsDeletionPending`, read once per sync through `IUserService.GetUserInfosAsync` for the raw set), applied in the same place, so the next push removes them from every `"Humans - "` group. MailerLite still holds them as subscribers until erasure forgets them at the end of the grace period; cancelling the deletion puts them back on the next push. Pinned by `MailerLiteAudienceBaseTests`.
- `MailerLiteImportService` and `MailerLiteAudienceSyncService` reach `mailerlite_sync_states` only through `IMailerLiteRepository`; nothing outside `Data/` holds a `MailerLiteDbContext`.
- Neither service reads `audit_log_entries`. Sync state is read from the section's own table; audit descriptions are prose, never serialized JSON.
- No `IMailerLiteAudience` may claim the reserved `import-reconciliation` key (pinned by `MailerLiteArchitectureTests.Audiences_GroupNames_AreUnique`).
- `mailerlite_sync_states` holds exactly one row per key. The repository's check-and-insert runs under a striped `TrackedLock` keyed on the sync key (the daily job and an admin's "Sync Audience" click can land together); there is no DB unique index. `ComputeAllStatsAsync` reads that state once and maps each unique key directly to its row.
- Import matching prefers a single verified owner. Multiple verified owners or multiple unverified matching email rows (including aliases on one owner) are skipped without deleting emails, provisioning a contact, or changing marketing preferences. Only a single unverified match is eligible for replacement. Apply delegates deletion and provisioning to Users' atomic replacement operation; failed provisioning leaves the original address intact and counts an error. An address on Users' erased list provisions nothing: the row is counted as erased-skipped in the summary and the original address stays.
- The import (`MailerLiteImportService`) ingests **only** the MailerLite group named `Website` (resolved by name; throws if the group is absent) — never the whole account. The reset pass excludes anyone in that group of any status, since the import already owns their pref (active → opt-in, unsubscribed/bounced → opt-out). Both preview and apply fold case and `gmail.com`/`googlemail.com` aliases when checking Website membership, matching the verified-address lookup, so an alias cannot produce a conflicting reset. Pinned by `MailerLiteImportServiceWebsiteScopeTests`.
- Every write to `CommunicationPreference[Marketing]` goes through Email's `ICommunicationPreferenceWrite` — `UpdatePreferenceAsync` for opt state, `ResetPreferenceAsync` to clear it (→ null) — and produces a `CommunicationPreferenceChanged` audit entry on real state changes (not idempotent confirms).
- `ApplyAsync` is idempotent: a second run against unchanged ML+Humans state writes zero per-row entries and exactly one `MailerLiteReconciliationCompleted` summary entry.
- The drift report counts distinct verified humans opted out in Humans who have at least one active Website subscriber address; multiple active addresses for one human count once.
- One human, one Marketing decision: when several of a human's verified addresses sit in the `Website` group, the import resolves them to one governing subscriber before classifying or applying — any opt-out status (`unsubscribed`, `bounced`, `junk`) beats `active`, bounce/junk beat `unsubscribed`, then the most recent ML action, then email. An active address never overrides an opt-out, and the result does not depend on enumeration order. The preview lists each address under its human's resolved outcome; apply writes once per human, resolving across the human's addresses in the whole plan (throttled ones included). Pinned by `MailerLiteImportServiceSameHumanTests`.
- New-contact and unverified-replacement decisions also apply once per equivalent address (trim/case and `gmail.com`/`googlemail.com`, matching Users). Their governing subscriber uses the same whole-plan opt-out precedence, including throttled aliases; unconfirmed decisions remain excluded. This prevents a duplicate replacement or an active alias overriding an opt-out. Preview rows/counts and per-outcome throttle accounting remain per subscriber. Import apply isolates each decision failure, including dependency cancellation while its caller token is live: it counts the error, attempts later decisions and persists the sync summary and completion audit. Requested caller cancellation still propagates.
- The scheduled audience sync attempts every audience unless requested cancellation stops the run, then fails the job if any registered audience has no result or any result contains subscriber-operation errors. The failed run shows on `/Cron`; the admin Push All action keeps its partial-result banner and counts.
- Audience membership, address and MailerLite snapshot reads retain caller cancellation. After preflight, one audience's remote writes, sync-state summary and completion audit finish independently of shutdown; cancellation stops the next audience. Requested preflight cancellation propagates. Cancellation from detached group creation or summary persistence remains a genuine failure when shutdown is also active; with a live token, dependency timeouts retain the existing admin feedback. Interrupted all-audience sweeps retain earlier audience exceptions and subscriber-operation error counts instead of reporting shutdown alone. Completed audience summaries and audits remain intact. Preview and statistics reads stay cancellable.
- GDPR erasure keeps the exact raw-account lookup cancellable and checks cancellation before each address. A started subscriber erasure request finishes independently of shutdown; cancellation stops the next address. Address selection, Gmail aliases, tombstone isolation and idempotent 404 handling are unchanged.
- Audience sync queues one import per address under the existing trim/case normalization and one group assignment per subscriber ID, even when several candidate IDs resolve to the same destination. Successful-operation and failure counts reflect those unique writes; candidate, suppression and already-assigned accounting retain their per-candidate meaning.
- `SyncAsync` is idempotent: a second run against unchanged audience+ML state writes zero ML mutations and exactly one `MailerLiteAudienceSyncCompleted` summary entry whose counts are all zero.
- Bounced/junk subscribers always set `OptedOut = true` regardless of any Humans-side timestamp. Delivery facts override preferences.
- For non-bounce subscribers, Humans state wins only when the prior write's `UpdateSource ∈ {Profile, Guest, MagicLink, OneClick}` AND `UpdatedAt > mlActionAt`.
- `CommunicationPreference.SubscribedAt` is stamped on first known opt-in and never overwritten while non-null.
- Audience sync excludes ML subscribers with `status ∈ {unsubscribed, bounced, junk}` from group assignment — delivery/consent state overrides audience membership.
- Audience candidates without a notification-target email are omitted before the diff. Their count and audience key are logged at Warning so the production log viewer shows the omission; no address or member identity is logged.
- `MailerLiteClient` retries a `429` response up to twice more (3 attempts total), honouring the response's `Retry-After` header (clamped to 0–90s; defaults to 60s when the header is absent or unparsable) before giving up (nobodies-collective/Humans#1103).
- Subscriber erasure resolves the exact email through MailerLite's subscriber lookup, verifies the returned address, then calls `POST /api/subscribers/{id}/forget`. MailerLite schedules permanent removal within 30 days; ordinary `DELETE` retains history and is not used. A lookup or forget 404 is idempotent success. Successful requests remove the address from the cached subscriber list and recompute status totals; malformed/mismatched lookups and failed requests retain both.
- Group reads require nonblank IDs and names. Group creation also requires the returned name to match the requested name exactly before appending to the cached snapshot; incomplete or mismatched response data fails without poisoning the existing group list or selecting another audience for writes.
- Subscriber IDs, emails and statuses must be nonblank strings. Omitted group lists remain valid; a supplied group list must be an array of nonblank string IDs or objects with nonblank string IDs. Malformed identity or membership metadata fails decoding rather than publishing an incomplete snapshot.
- Cache refresh replaces the subscriber/group snapshot only after both page walks succeed. Reads forward cancellation to HTTP operations; a completed snapshot may enter the cache even when the caller has stopped waiting. Missing page data or metadata, null subscriber/group items, repeated subscriber or group IDs within or across pages, repeated subscriber cursors, and inconsistent group page numbers throw and discard the cached snapshot. Group reads follow pagination metadata even across empty intermediate pages. Subscriber and group walks stop at 500 pages; exceeding that limit fails the refresh and discards the snapshot instead of publishing a partial list. Subscriber metadata must explicitly include `next_cursor`, including a terminal null; an omitted cursor cannot complete a refresh. Subscriber/group page decoding reports `HttpRequestException` with the original parse failure retained, so admin API-error handling applies while discarding the cached snapshot.

## Negative Access Rules

- Non-admins **cannot** access any `/MailerLite/Admin/*` route.
- `IMailerLiteService` **cannot** be extended with write methods without removing the architecture-test pin in the same PR.
- `MailerLiteImportService` **cannot** inject `HumansDbContext` or any non-MailerLite repository (it goes through service interfaces).
- Code outside Email's `CommunicationPreferenceService` **cannot** write to `email_communication_preferences` directly.

## Triggers

- Manual audience sync uses `CancellationToken.None`; an HTTP timeout produces the timeout banner.
- Import Commit resolves the actor through Users before building the plan. A merged session uses the surviving account ID; a missing account returns 401.
- When an admin commits an import → one `MailerLiteReconciliationCompleted` audit entry attributed to that resolved admin, with counts (no PII), after the section’s sync state is saved.
- When `ApplyAsync` flips `Marketing.OptedOut` → existing `CommunicationPreferenceChanged` audit fires through `CommunicationPreferenceService`.
- When `ApplyAsync` creates a contact → existing `ContactCreated` audit through `AccountProvisioningService`.
- When `MailerLiteAudienceSyncService.SyncAsync` runs (via the opt-in Cron job — `MailerLite:AudienceSyncCron`, unset by default — or the on-demand admin button) → one `MailerLiteAudienceSyncCompleted` audit entry with counts (no PII). Per-row ML mutations are not separately audited.

## Cross-Section Dependencies

The section references `Humans.Email` and the contracts leaves `Humans.Users.Contracts`,
`Humans.Tickets.Contracts` and the `Humans.Shifts` section (its public `Contracts/` types), plus `Humans.Base` (which carries the
audit append path and the GDPR contributor seam). The
communication-preference interfaces live in `Humans.Email.Contracts` (Users decomposition commit 14).

- **Audit actions:** declared on `MailerLiteAuditActions` (`src/Sections/Humans.MailerLite/MailerLiteAuditActions.cs`), one `AuditActionDefinition` each, written through `IAuditLogService`: `MailerLiteReconciliationCompleted`, `MailerLiteAudienceSyncCompleted`.
- **Users — people**: `IUserService.GetAllUserInfosAsync` and `GetUserInfoAsync` over the
  cached `UserInfo` set. GDPR erasure reads `GetRawUserInfoAsync` for the exact account id. `MarketingAudience` / `MarketingNoTicketAudience` enumerate it
  and keep the explicit opt-ins; the debug screen reads it for names and addresses.
- **Users — email**: `IUserEmailService.GetNotificationTargetEmailsAsync` (the sync's
  user-id → address resolution), `FindByAddressAsync` (import matching: the verified-only pass counts
  distinct owners, the unverified pass picks the row to replace).
- **Email — preferences**: `ICommunicationPreferenceService.IsOptedOutAsync`,
  `GetPreferenceOrNullAsync`, `GetPreferencesForCategoryAsync` (the bulk Marketing map every
  audience and the reset pass read), `GetCountAsync` (reads) and
  `ICommunicationPreferenceWrite.UpdatePreferenceAsync` / `ResetPreferenceAsync` (writes, from
  the import apply).
- **Users — provisioning**: `IAccountProvisioningService.FindOrCreateUserByEmailAsync` for creation and
  `ReplaceUnverifiedEmailAsync` for atomic replacement.
- **Tickets**: `ITicketService.GetTicketOrdersAsync`, called once from
  `CurrentEventTicketHolders.ForCurrentEventAsync` — the single definition of the
  current-event ticket-holder set that `HasTicketAudience`, `MarketingNoTicketAudience` and
  `TicketNoShiftsAudience` all read.
- **Shifts**: `IShiftView.GetUsersAsync` — cached per-user shift signups. `HasShiftAudience`
  is registered four times: all shifts, Setup (Build), Event and Strike. Each instance keeps
  its audience key, label and MailerLite group; membership uses `ShiftUserSummary.HasShift`
  or `HasShiftInPeriod`. `TicketNoShiftsAudience` reads the same view directly.
- **Audit**: writes via `IAuditLogService.LogAsync` (job overload).
- **GDPR**: `MailerLiteGdprContributor` implements `IUserDataContributor` — Article 15 export contributes nothing (the subscriber list mirrors state already exported by the sections that generate it); Article 17 erasure reads the exact raw account and requests permanent forgetting of subscribers under its owned verified addresses plus a live account’s canonical/legacy email fallback, including both Gmail/Googlemail domain spellings recognized by import matching, via `IMailerLiteService.DeleteSubscriberAsync`. An archived id never resolves forward to the survivor; tombstone identity-column fallbacks are excluded because that address may now belong to the living survivor. Verified rows still owned by the archived id remain erasable.

## Architecture

**Owning services:** `MailerLiteImportService`, `MailerLiteAudienceSyncService`, `MailerLiteClient`, `MailerLiteGdprContributor`
**Owned tables:** `mailerlite_sync_states` (`MailerLiteDbContext` / `IMailerLiteRepository`)
**Status:** Own project — `src/Sections/Humans.MailerLite` (nobodies-collective/Humans#866).

- Everything lives in `src/Sections/Humans.MailerLite/`: `Services/` (the orchestrators, the service interfaces, `MailerLiteOptions` and the internal DTOs), `Services/Audiences/`, `Services/MailerLite/` (the client and its JSON converter), `Domain/`, `Data/` (context, design-time factory, configuration, repository, migrations), `Controllers/`, `Models/` and `Views/`. The section still takes **no `Humans.Infrastructure` reference** — the context registers through Base's `AddSectionDbContext` seam, and the client needs only `IHttpClientFactory` from the ASP.NET shared framework.
- **Cross-section surface** — none. The section is a leaf: `MailerLiteAudienceSyncJob` (`Jobs/`) is internal and calls `IMailerLiteAudienceSyncService.SyncAllAsync` as the actor-less scheduled run, contributed through `ISectionJobs` like every other section's jobs. The dashboard stats, the import plan/apply pair and the whole `IMailerLiteService` surface are internal too.
- **No resource set** — the admin pages are English operator copy with no `Localizer[…]` call; admin-only pages are exempt from localization ([`localization-admin-exempt`](../../../../memory/code/localization-admin-exempt.md)).
- **Decorator decision** — no caching decorator. Rationale: admin-only, sequential, runs by hand; one DB count per dashboard load is fine at our scale. `MailerLiteClient` is a Singleton holding its own subscriber/group snapshot, refreshed only on demand.
- **Cross-section calls** — `IUserEmailService`, `IAccountProvisioningService`, `ICommunicationPreferenceService` + `ICommunicationPreferenceWrite` (Email), `IUserService`, `ITicketService`, `IShiftView`, `IAuditLogService`.
- **Architecture test** — `tests/Humans.MailerLite.Tests/Architecture/MailerLiteArchitectureTests.cs` checks audience group-name prefixes, uniqueness and the reserved reconciliation key. `MailerLiteClientWriteGuardTests` pins the runtime "Humans - " prefix guard; `MailerLitePageRenderTests` (in `Humans.Integration.Tests`, a PR check) checks that the section's own `_ViewImports` binds and that `/MailerLite/Admin/*` stays admin-only.
