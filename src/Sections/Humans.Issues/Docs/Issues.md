<!-- freshness:triggers
  src/Sections/Humans.Issues/**
  src/Sections/Humans.Backdoor/Controllers/BackdoorIssuesController.cs
  src/Sections/*/Section.cs
  src/Humans.Base/Caching/CacheKeys.cs
-->
<!-- freshness:flag-on-change
  Issue lifecycle, auto-reopen, role-based section routing, screenshot validation, and reporter-vs-handler authorization — review when Issues service/entities/controllers change.
-->

# Issues — Section Invariants

In-app issue tracker (bugs, features, questions) with screenshots, role-routed triage, and a reporter↔handler conversation thread.

## Concepts

- An **Issue** is an in-app submission from a human — a bug report, feature request, or question. It is routed to the section's role-holders based on `Issue.Section` and stays in their queue until terminal.
- An **IssueComment** is one entry in an issue's conversation thread, posted by either the reporter or a handler. There is no admin/reporter flag on the row — sender role is derived by comparing `SenderUserId` to `Issue.ReporterUserId`.
- **Section** is a string drawn from whatever `IIssueQueueOwner` implementations DI discovers, or `null`, enforced on both write paths. The declared set is not hand-listed here — it's whatever sections register, pinned by `tests/Humans.Web.Tests/Sections/IssueQueueOwnerTests.cs`. Stored as a string so the set of queues can change without migrations. A key with no registered owner is coerced to `null`; null-section issues fall to the Admin queue only.
- A **Handler** is a user who can triage, assign, change status of, or comment as a non-reporter on an issue: `Admin`, or any role the owning section listed on its `IIssueQueueOwner` declaration (`IssueSectionRouting.RolesFor(issue.Section)`).
- **Ball-in-court** is **derived**, not stored: compare the latest comment's `SenderUserId` to `Issue.ReporterUserId`. There is no boolean column for "needs reply" — it is computed at read time.
- Browser queue and detail GETs honor request cancellation through current-user, issue, thread, reporter and assignee display reads. Abandoning a page propagates cancellation rather than finishing its queries.
- The Detail view's **activity thread has no event table**: creation and status/assignee/section/GitHub-link events are reconstructed at read time from the audit log (the `IssuesAuditActions.Issue*` values, fetched via `IAuditViewerService.GetFilteredAsync`) and merged chronologically with `IssueComment` rows in `IssuesService`. The audit log is the source of truth for inline events — do not add an issue-events schema.
- **Issue status** tracks the lifecycle: Triage, Open, InProgress, Resolved, WontFix, Duplicate. Resolved/WontFix/Duplicate are terminal.

## Data Model

### Issue

**Table:** `issues`

| Property | Type | Notes |
|----------|------|-------|
| Id | Guid | PK |
| ReporterUserId | Guid | No FK, no nav property — bare column (`memory/architecture/no-cross-section-ef-joins.md`). |
| Section | string? | A declared queue key (`IssueSectionRouting.AllKnownSections`) or null. Max 64. Indexed. |
| Category | IssueCategory | Bug, Feature, Question. Stored as string (max 32). |
| Title | string | Issue title (max 200) |
| Description | string | Issue body (max 5000) |
| PageUrl | string? | URL captured by the floating widget (max 2000); null for `/Issues/New` and API submissions |
| UserAgent | string? | Browser user agent (max 1000) |
| AdditionalContext | string? | Extra context captured at submission (e.g., reporter's roles) (max 2000 UTF-16 units; truncation preserves surrogate pairs) |
| ScreenshotFileName | string? | Original filename (max 256) |
| ScreenshotStoragePath | string? | `IFileStorage` key `uploads/issues/{issueId}/{guid}.{ext}` (max 512); bytes are read only through `GET /Issues/{id}/Screenshot`, never as a static URL |
| ScreenshotContentType | string? | MIME type (`image/jpeg`, `image/png`, `image/webp`) (max 64) |
| Status | IssueStatus | Triage (default), Open, InProgress, Resolved, WontFix, Duplicate. Stored as string (max 32). |
| GitHubIssueNumber | int? | Positive linked GitHub issue number (org-scoped), or null to clear. Nonpositive numbers are refused before writes or link-change audit entries, preserving the current link. |
| DueDate | LocalDate? | Optional handler-set deadline |
| AssigneeUserId | Guid? | No FK, no nav property — bare column. |
| CreatedAt | Instant | Submission timestamp |
| UpdatedAt | Instant | Last modification |
| ResolvedAt | Instant? | When resolved/won't-fix/duplicate |
| ResolvedByUserId | Guid? | No FK, no nav property — bare column. |

**Indexes:** `Status`, `CreatedAt`, `ReporterUserId`, `AssigneeUserId`, `Section`, `(Section, Status)`.

**Cross-section FKs:** none. `ReporterUserId`, `AssigneeUserId`, `ResolvedByUserId` are bare `Guid`/`Guid?` columns — no `HasOne<User>()`, no delete behavior, nothing for EF to join across (`memory/architecture/no-cross-section-ef-joins.md`). Application code stitches display names via `IUserService.GetUserInfosAsync`.

### IssueComment

**Table:** `issue_comments`

Conversation thread between reporter and handlers. Aggregate-local (same section as Issue). `Issue.Comments ↔ IssueComment.Issue` is a legal `.Include` inside the repository.

| Property | Type | Notes |
|----------|------|-------|
| Id | Guid | PK |
| IssueId | Guid | FK → Issue, Cascade on delete |
| SenderUserId | Guid? | No FK, no nav property — bare column. Null on comments the author left on someone else's issue after their own account was purged. |
| Content | string | Comment body, authored as Markdown and rendered sanitized (max 5000) |
| CreatedAt | Instant | When the comment was posted |

There is no per-comment reporter/handler flag — reporter-vs-handler is derived by comparing `SenderUserId` to `Issue.ReporterUserId`. Ball-in-court is derived from the latest comment's sender.

**Indexes:** `IssueId`, `CreatedAt`.

**Cross-section FKs:** none. `SenderUserId` is a bare `Guid?` column, no navigation property.

### IssueStatus

| Value | Description |
|-------|-------------|
| Triage | Default for new submissions; not yet picked up by a handler |
| Open | Acknowledged by a handler, not yet started |
| InProgress | Being worked on |
| Resolved | Fixed or addressed (terminal) |
| WontFix | Will not be addressed (terminal) |
| Duplicate | Closed as a duplicate of another issue (terminal) |

`IssueStatus.IsTerminal()` returns true for Resolved, WontFix, Duplicate.

### IssueCategory

| Value | Description |
|-------|-------------|
| Bug | Bug report |
| Feature | Feature request |
| Question | General question |

## Routing

Two controllers and two MCP tools serve this section:

- `IssuesController` (`/Issues`, `/Issues/New`, `/Issues/{id}`, `/Issues/{id}/Screenshot`, `/Issues/{id}/Comments`, `/Issues/{id}/Status`, `/Issues/{id}/Assignee`, `/Issues/{id}/Section`, `/Issues/{id}/GitHubIssue`) — cookie-authenticated humans.
- `BackdoorIssuesController` (`/api/backdoor/issues/*`, including `GET /api/backdoor/issues/{id}/screenshot`, the target of the payload's `ScreenshotUrl`) — API-key authenticated; the key resolves to its owner, who becomes the request principal. Used by Claude Code agents and external integrations.
- MCP tools `issues` and `issue` (`Mcp/IssuesTool.cs`, any signed-in member, read-only) call `IIssueTriage` with the caller's own id and roles, so they reach exactly what the caller's Issues pages reach. Burner names only, no emails.

Member submission required-field and length errors use shared translations in all supported cultures, for both the form and widget validation response. Existing input limits are unchanged.

Known area labels in the member submission form, issue list and detail view use the viewer’s UI culture. Dropdowns sort the localized labels; stored `Issue.Section` routing keys stay unchanged. The index controller also orders the admin reporter dropdown alphabetically; the service returns names and counts without display ordering.

`Issue.Section` selects which roles see the issue in their queue (see `IssueSectionRouting.RolesFor`); a null section is Admin-only. Section is editable by handlers as long as the issue is non-terminal — re-routing an issue is just changing its `Section` string.

## Actors & Roles

| Actor | Capabilities |
|-------|--------------|
| Any authenticated human | Submit an issue (with optional screenshot). View, comment on, and reopen by commenting on issues they reported. Cannot triage or change status. |
| Section role-holder (e.g., `TicketsAdmin`, `CampsAdmin`, `TeamsAdmin`, `Board`, …) | All reporter capabilities. Additionally: list, view, comment on, change status, assign, change section, link GitHub issue **on issues whose `Section` maps to their role** (per `IssueSectionRouting.RolesFor`). |
| Admin | All section-role-holder capabilities, on every section including null-section issues. |
| API (key auth) | List, get, create, post comments, update status, update assignee, set GitHub issue, change section via `/api/backdoor/issues/*`. The controller lives in `Humans.Backdoor` and calls this section through `IIssueTriage`; the key resolves to a human, who is recorded as the actor on every write **and whose capabilities the key inherits exactly** — a key held by a `TicketsAdmin` is a `TicketsAdmin`, not an admin. |

## Invariants

- An authorized screenshot read returns no image for an absent file; storage I/O or access failures propagate rather than becoming a missing screenshot.

- Submission, comment and triage actions forward request cancellation through account and issue-visibility reads before mutation. The shared triage guard applies this to status, assignee, section and GitHub-link actions. Mutation calls keep their existing non-cancellable boundaries.

- The queue detail panel accepts only the latest selection request’s response; earlier successes and unavailable responses cannot replace the selected item’s content or wire stale forms.

- Browser mutation result wrappers distinguish known missing/inaccessible issues and section-rule rejections from unexpected failures. Known rejections log Warning without exception stacks; unexpected failures retain Error logs and their exceptions and return generic failure text, never persistence diagnostics or false missing results. Every browser triage action returns 404 if the issue disappears after preflight.
- Only an active member (`UserInfo.IsActive`: has a profile, not rejected, not a tombstone) can be assigned. `IssuesService.UpdateAssigneeAsync` refuses anyone else (`IssueMutationResult.Refused`, nothing written or audited) for the browser and the backdoor API alike; the assignee picker offers the same set. Issues have no team assignee.
- Browser status, assignee, section and GitHub-link updates reject invalid model binding/validation with HTTP 400 and a Warning before calling the mutation service. Existing issue lookup and handler authorization run first; malformed values never become default status or cleared optional fields.

- Submission categories and status updates must be defined enum values; invalid service inputs fail before persistence or notifications. Browser submissions (page and floating widget) require an explicit category after resolving the reporter; omission cannot create a Bug by default. Explicit Bug remains valid.
- Browser triage requires the status field to be posted explicitly; omission cannot reset an issue to Triage or clear resolution metadata. Explicit Triage remains valid after handler authorization.
- Every issue is linked to the human who submitted it (`ReporterUserId` is required). Backdoor creation requires an explicit, non-empty reporter ID and resolves it through Users before filing; unknown reporters return HTTP 400 without a mutation.
- The GDPR export includes stored browser user agent and submission context alongside the reporter’s issues and comments across `UserInfo.AllUserIds`. Source-account reports remain exportable after a merge, and comments from any account in that identity chain are marked as the reporter’s. Issues reported by other people stay excluded.
- Status flows Triage → Open → InProgress → Resolved/WontFix/Duplicate. Transitioning out of a terminal status clears `ResolvedAt` and `ResolvedByUserId`.
- Reporter ownership follows `UserInfo.AllUserIds` from Users: merged-account issues remain in the same person’s list, Mine filter and actionable count, with detail, screenshot, thread and comment access intact. Reporter labels and auto-reopen recognize comments from either account. This restores the same person’s ownership; handler roles and access to other people’s issues do not change. Stored reporter IDs remain historical. Reporter and assignee filters match all IDs of the selected person, including historical assignments. Filtering by an assignee never bypasses the viewer’s queue restrictions.
- A reporter posting a comment on a terminal issue **auto-reopens** it to `Open` (audit-logged as `IssuesAuditActions.IssueStatusChanged` with actor = the reporter).
- A handler may post a comment and atomically mark the issue resolved in the same request ("Comment & mark resolved"). The comment and resolution fields commit in one repository save, before follow-up messages. The status change is audit-logged after that save.
- Visibility: a regular human sees only the issues they reported. A section role-holder sees all issues whose `Section` maps to one of their roles. Admin sees every issue.
- Mutation: only handlers (Admin or section role-holders) may change status, assignee, section, or GitHub link, or post a comment as a non-reporter. The reporter may post a comment but cannot change other fields.
- Both rules above are enforced in `IssuesService`, not in a controller, and every member that answers for a viewer — the per-item reads and mutations, the queue, the badge count — takes an `IssueViewer` to make that possible. The handle test itself is `IssueSectionRouting.CanHandle`, which `IssuesAuthorizationHandler` also reads, so the browser and a Backdoor key cannot drift apart. Out of reach and gone are the same answer: a read returns null, mutations return the same missing result as for a deleted issue, while thread reads throw the same not-found exception, so an id is not an oracle for issues outside the caller's queue.
- Machine creation requires a known reporter. `IssuesService.CreateIssueAsync` returns null for an empty or unknown reporter ID before creating a row, notifying handlers or writing an audit entry; Backdoor translates that refusal to HTTP 400.
- A mutation is authorized against the section the issue is **in**, not the one it is moving to, so a handler may route an issue out of their own queue.
- `Section` is editable in any non-terminal state (handlers may re-route at any time before the issue closes).
- Screenshots are validated for allowed file types (JPEG, PNG, WebP) and a max size of 10 MB before storage, and are written and deleted only through `IFileStorage`.
- Screenshot writes use the shared atomic `IFileStorage`. After a failed Issue-row save, non-cancellable verification removes the upload only when no row exists. A committed row or failed verification preserves the file; verification/cleanup faults are logged without replacing the persistence error.
- Screenshot submissions return localized upload refusals before file or row writes: at most 10 MB, PNG/JPEG/WebP only, and a basename of at most 256 characters. Both the full form and floating widget show the refusal instead of reporting a server failure; path prefixes are not stored as filenames, and supported MIME types are matched case-insensitively and stored canonically.
- Retention captures screenshot references before row removal and verifies each issue is absent before best-effort file cleanup, including after a lost save acknowledgement. Existing or unverifiable rows retain their files; one verification/storage failure does not stop the remaining cleanup. Verification and cleanup ignore caller cancellation and preserve the deletion result or original exception. GDPR erasure instead deletes owned screenshots before removing their rows; storage errors propagate with the keys intact for retry. Once erasure deletion begins, screenshot and row removal ignore caller cancellation.
- A screenshot is served only by `GET /Issues/{id}/Screenshot` (cookie) or `GET /api/backdoor/issues/{id}/screenshot` (API key, same `IssueViewer` reach check) to a viewer who may see the issue (a handler of its section, or its reporter; everyone else gets 404, same as Detail). The Shell blocks the static `/uploads/issues/` path, so a known URL grants nothing. Screenshot responses use `Cache-Control: private, no-store`; the file key comes from the authorized issue record, never a caller-supplied path.
- All issue mutations are audit-logged via `IAuditLogService.LogAsync` (`IssuesAuditActions.IssueStatusChanged`, `IssuesAuditActions.IssueAssigneeChanged`, `IssuesAuditActions.IssueSectionChanged`, `IssuesAuditActions.IssueGitHubLinked`). Audit writes happen **after** the business save, never before — see `coding-rules.md` "audit-after-save".
- Creation is audited only on the machine path (`CreateIssueAsync`, `IssuesAuditActions.IssueCreated`), where the filer and the reporter can differ and the entry is the filer's only durable record. The in-app reporter is their own filer, so `Issue.ReporterUserId` says it all and `SubmitIssueAsync` writes no creation audit.
- API-initiated changes are audit-logged with the key's owner as actor — the key resolves to a human before any handler runs, so nothing on this path writes as nobody.

- Browser and machine field mutations use the same result-returning contract: missing/inaccessible, rule-rejected, successful, or a logged dependency failure with a safe message. Cancellation before persistence propagates. After saving, notifications, email and alert resolution finish independently of request cancellation. Actionable counts read current rows on each request. Neither controller classifies failures from exception types or diagnostic text; the machine path returns 404/422/500 respectively.
- Comment posting returns an explicit missing outcome; unexpected dependency failures reach the controller's generic failure handling. A failed comment-and-resolve operation reports failure even if the comment was already saved.

## Negative Access Rules

- A regular human **cannot** see issues they did not report — even in sections they do not own.
- A section role-holder **cannot** see, comment on, or mutate issues whose `Section` does not map to one of their roles. (Their elevated access is scoped to their section; null-section issues are Admin-only.)
- Status, assignee, section and GitHub-link actions share one controller triage gate: resolve the viewer, read the visible issue, authorize Handle, then validate the form before mutation.
- A regular human **cannot** change an issue's status, assignee, section, or GitHub link — even on issues they reported. (They may comment, and that comment may auto-reopen a terminal issue, but the status field itself is handler-only.)
- An API client **cannot** call `/Issues/*` (the cookie-authenticated controller) — and a cookie-authenticated user **cannot** call `/api/backdoor/issues/*` without an API key.
- A key holder **cannot** reach an issue by id that their own queue would not have listed: `GET {id}`, its comments, `POST {id}/comments` and every `PATCH` all answer 404, the same as the browser shows them nothing.

## Triggers

- `CleanupIssuesJob` stays internal to the section; registration and scheduling use its runtime type through `ISectionJobs`.

- Issues sends full localized notice copy to Notifications, which bounds stored previews to 200 Unicode characters for titles and 2,000 for bodies. Oversized titles are retained in the body before the detail excerpt; ellipses mark shortened copy. The issue link exposes the complete stored description or comment.
- When an issue is submitted, an in-app `IssuesNotificationSources.IssueSubmitted` notification fans out to the queue's handlers — role-holders of `IssueSectionRouting.RolesFor(issue.Section)`, or Admins when no role owns the queue — excluding the reporter, using `sourceKey: issue.Id.ToString()`. The next nav-badge count read sees the current issue rows. When the issue transitions to a terminal status, `IssuesService` calls `ResolveSubmittedNotificationsAsync`, which resolves those `IssueSubmitted` notifications by that sourceKey. In-app issue titles, status bodies and action labels are rendered per supported recipient `PreferredLanguage`, with English fallback for missing or unsupported preferences. A failed language-group preparation or delivery is logged without blocking later groups. This includes cancellation exceptions from detached notification dependencies; they do not represent cancellation of the saved mutation.
- Queue-handler lookups for saved submissions and reporter comments are best-effort per role: a failed lookup is logged, later roles are still attempted, and comment dispatch still attempts any known assignee. Even when every role lookup fails, the saved issue or comment remains a successful operation; no additional fallback role is granted.
- When a comment is posted, an in-app notification fans out to the **other party** — the queue's handlers (same Admin fallback) + assignee when the reporter comments, the reporter + assignee when a handler comments. Email is sent **only when a handler comments** (to the reporter), using the already-resolved reporter’s `UserInfo.Email` and a localized `IEmailService.SendAsync(IssuesEmails.IssueComment(...))` queued through the email outbox (`OutboxEmailService` in production). Reporter→handler comments are in-app only — handlers see the new comment in their queue without an email ping. Comment emails use the reporter’s supported language, with English fallback for missing or unsupported preferences.
- Reporter-email lookup, preparation and enqueue failures are logged without failing the saved reply or skipping its in-app dispatch; any requested resolution has already committed. After saving the reply, recipient lookup, email enqueue and in-app dispatch ignore request cancellation. Cancellation exceptions from those detached email dependencies are logged like other email failures, preserving the saved reply, in-app notices and submitted-alert resolution.
- When status changes, the reporter and current assignee are notified.
- When an issue is assigned, the new assignee is notified.
- The shared in-app dispatcher resolves recipients and the excluded actor/sender together before deduplication and language grouping. Submission, comment, status-change and assignment notices all deliver merged-away ids to their survivor and exclude the actor by resolved id. `UpdateAssigneeAsync` stores the resolved id, and the Detail assignee dropdown selects the survivor's option for a stored id that was merged away.
- When a reporter comments on a terminal issue, the issue is auto-reopened to `Open` and an audit row records the implicit status change with actor = the reporter.
- `CountActionableAsync` filters on status, section and reporter. Creation, status changes, reopening, routing and erasure are visible on the next count read; assignment does not move the count.
- **Retention.** The cleanup job uses internal `IIssuesService` through its existing scoped registration, without a separate public retention contract or DI alias. Issues that have been in a terminal state (Resolved / WontFix / Duplicate) for at least 6 months are deleted by `CleanupIssuesJob` (daily Cron job at 05:00 UTC). Comments cascade via FK; the screenshot file (via `IFileStorage.DeleteAsync` on the row's stored key) is removed best-effort in the same pass. A reporter comment that auto-reopens a terminal issue clears `ResolvedAt`, which automatically excludes the issue from the retention sweep. Failures and shutdown show on the job's Cron run history (`/Cron/issues-cleanup`).
- When a user is purged via `IAccountDeletionService.PurgeAsync`, `IssuesService.EraseForUserAsync` deletes their reported issues outright (comments cascade via `FK_issue_comments_issues_IssueId`; the screenshot file is removed). Comments they left on other people's issues keep the row with `SenderUserId` nulled; `AssigneeUserId` / `ResolvedByUserId` on other people's issues are nulled the same way — in C#, not by a DB delete behavior, since there is none.

## Cross-Section Dependencies

- **Audit actions:** declared on `IssuesAuditActions` (`src/Sections/Humans.Issues/IssuesAuditActions.cs`), one `AuditActionDefinition` each, written through `IAuditLogService`: `IssueStatusChanged`, `IssueAssigneeChanged`, `IssueSectionChanged`, `IssueGitHubLinked`, `IssueCreated`.
- **Users/Identity:** Browser detail rows carry reporter, assignee, resolver and thread-actor ids and render names through the shared Human component. Resolver and thread attribution has no profile links; reporter and assignee links retain their existing destinations. Null audit actors retain the localized System label; missing human identities use the shared localized unknown label. The controller does not bulk-load display users. `IUserService.GetUserInfosAsync` still supplies machine-API names, email data, audit descriptions and assignee-picker labels (cross-domain navs are stripped per `design-rules.md`, *No cross-domain joins*).
- Handler-reply emails skip missing or tombstoned reporters even when an address remains readable. The committed comment and any requested resolution remain saved; live merged recipients still use the survivor’s email.
- Reporter comment emails use the same `UserInfo` snapshot for canonical email, name and supported culture; no second email-only lookup.
- **Auth:** `ISystemRoleService` — used by the section-routing logic to fan out notifications to the set of users who currently hold a role mapped to the issue's `Section`.
- **Email:** transport only. Issues owns its one template — `IssuesEmails` (internal) builds the `EmailMessage` from Issues' own `Issues_Email_*` keys in `IssuesResource`, rendered in the recipient's culture via `CultureScope`, and `IssuesEmailPreviews` (`IEmailPreviewContributor`, registered in `Section.Register`) lists it at `/Email/EmailPreview` (`memory/architecture/email-templates-live-in-sender.md`, peterdrier/Humans#1651). `IEmailService.SendAsync` with `IssuesEmails.IssueComment` — comment-thread emails (queued through the outbox in production).
- **Notifications:** `INotificationEmitter` — `IssuesNotificationSources.IssueSubmitted`, `IssuesNotificationSources.IssueComment`, `IssuesNotificationSources.IssueStatusChanged`, `IssuesNotificationSources.IssueAssigned` in-app notifications; `INotificationAutoResolve` — resolves the `IssueSubmitted` notifications when the issue goes terminal. Its sources are declared in `IssuesNotificationSources` (`src/Sections/Humans.Issues/IssuesNotificationSources.cs`), one `NotificationSourceDefinition` each: `IssueComment` (informational, to issue participants: comment added to an issue); `IssueStatusChanged` (informational, to issue participants: issue status changed); `IssueAssigned` (actionable, to the assignee: issue assigned to a user); `IssueSubmitted` (actionable, to admins + section role-holders: new issue submitted).
- **Audit Log:** `IAuditLogService.LogAsync` for writes and `IAuditViewerService.GetFilteredAsync` for the thread read — every mutation (`IssuesAuditActions.IssueCreated`, `IssuesAuditActions.IssueStatusChanged`, `IssuesAuditActions.IssueAssigneeChanged`, `IssuesAuditActions.IssueSectionChanged`, `IssuesAuditActions.IssueGitHubLinked`).
- **GDPR:** implements `IUserDataContributor` to export the user's reported issues and their threads under `IssuesService.Issues`. Their own comments on other people's issues are exported separately under `IssuesService.IssueComments`, with only comment content, timestamp and issue reference; other authors' comments and issue submission context are excluded. Both slices recognize merged account IDs and include each issue/comment once. `EraseForUserAsync` deletes own issues and detaches authorship on comments retained in other people's threads; each slice declares that existing erasure behavior.
- **Base:** `ISectionCatalog` — tells the unrouted-section warning whether the value names a real section.

## Architecture

**Owning services:** `IssuesService`
**Owned tables:** `issues`, `issue_comments`
**Status:** Own project — `src/Sections/Humans.Issues`, with the cross-section surface in its `Contracts/` folder.

- `IssuesService` (`Humans.Issues.Services`, `internal sealed`) depends only on Application-layer abstractions and its own repository — no `DbContext`, no `IDbContextFactory<>`. `IssuesService` owns recipient lookup, culture-grouped notification/email delivery and submitted-alert resolution, using the existing dependencies without a DI registration. `IssuesService` owns retention, GDPR export/erasure and screenshot deletion; the facade resolves merged user IDs before export. `IssuesService` owns viewer-scoped detail, screenshot, queue, thread, reporter and badge reads, including merged-identity visibility checks reused by comments, triage and GDPR export. Triage persistence and audit writes remain in the facade. These owners reuse the existing dependencies without DI registrations; visibility, delivery order, detached tokens, deletion verification and failure handling are unchanged.
- `IIssuesRepository` (impl `src/Sections/Humans.Issues/Data/IssuesRepository.cs`) is the only code path that touches `issues` and `issue_comments` via `DbContext`. Singleton + `IDbContextFactory<IssuesDbContext>` per `design-rules.md`, *Section caching pattern*.
- **Issue lookup:** reads and mutations share the detached issue-with-comments query. Saves attach that aggregate to their own context; no tracking context spans the service operation.

- **Aggregate-local navs kept:** `Issue.Comments ↔ IssueComment.Issue`. Both sides live in Issues-owned tables, so `.Include(i => i.Comments)` is legal inside the repository.
- **Decorator decision — no caching decorator.** Issues are per-section queues triaged by handlers, not a hot bulk-read path. Same rationale as User / Governance.
- **No cross-domain navs:** `Issue.Reporter`, `.Assignee`, `.ResolvedByUser`, `IssueComment.SenderUser` do not exist as nav properties. The repository does not `.Include()` them; `IssuesService` resolves display data in memory via `IUserService.GetUserInfosAsync` (design-rules.md, *No cross-domain joins*). There is no FK to configure — `ReporterUserId`/`AssigneeUserId`/`ResolvedByUserId`/`SenderUserId` are bare columns.
- **Cross-section calls** — the public interfaces this section consumes: `IUserService`, `ISystemRoleService`, `IEmailService`, `INotificationEmitter`, `INotificationAutoResolve`, `IAuditLogService`, `IAuditViewerService`, `ISectionCatalog`.
- **Nav-badge counts:** `IssuesService` reads current actionable counts through the repository for the viewer’s owned queues plus their own reports (all queues for admins). Counts are not cached: an in-flight read cannot republish an old count after a mutation, retention purge or erasure.
- **Cross-section surface** — The `Contracts/` folder carries `IIssueTriage` (the machine door), `IssueStatus` and `IssueCategory` (named by `Humans.Agent`'s `handoff` draft), and the read models the machine door serialises. `IIssueQueueOwner` (section-owned queue declarations) lives in Base (`src/Humans.Base/Issues/`, namespace `Humans.Issues.Contracts`), so a section declares a queue without referencing Issues. Everything else is internal to the section — the actionable count is on the internal-only `IIssuesService`, read by this section's own `IssuesUserMenuViewComponent`.
- **Architecture test** — `tests/Humans.Issues.Tests/Architecture/IssuesArchitectureTests.cs` pins the shape: the constructor takes the cross-section read interfaces (`IUserService`, `ISystemRoleService`), and audit discriminators are literals.

### Touch-and-clean guidance

- Do **not** reintroduce `.Include(i => i.Reporter | i.Assignee | i.ResolvedByUser)` or `.Include(c => c.SenderUser)` anywhere — new read paths should go through the repository's existing methods (or extend the repository with a new narrowly-shaped query) and stitch display data in `IssuesService` via `IUserService`.
- Aggregate-local `.Include(i => i.Comments)` is fine — `issue_comments` is Issues-owned.
- `IssuesUserMenuViewComponent` passes `HttpContext.RequestAborted` through `IssuesService.GetActionableCountForViewerAsync` to the repository’s existing count query. No count cache or role-holder lookup for invalidation is needed.
- A section gains a queue by implementing `IIssueQueueOwner` (in Base, so the section needs no Issues reference) on its own `Section` entry point — a queue key, the roles that own it, its Area-label resource key and first-segment page-path aliases. Routing holds no list of sections: `IssueSectionRouting` is a lookup over the `IEnumerable<IIssueQueueOwner>` DI discovered, so a section joins or leaves the routing table without an edit here. Area dropdowns, labels and page-path inference consume the same discovered declarations; a new queue needs no central mapping edit. Do not invent free-form section strings outside the declared set.
- **`Issue.Section` is validated on every write** (nobodies-collective/Humans#1509). Both write paths — the reporter's Area dropdown and a handler re-routing — go through `IssuesService.NormalizeSection`, which trims, canonicalizes casing against `IssueSectionRouting.Resolve`, and coerces anything unrouted to `null` (the Admin queue) with a logged warning. Over 64 characters (the column width) is a hard failure: no dropdown and no handler produces it, so it throws rather than being silently truncated. Coercing rather than rejecting an unknown value is deliberate — the routing table is meant to change without a migration.
- **A queue exists because a section declared it, so the table cannot drift from the section list.** `IIssueQueueOwner` derives from `ISectionAnnotations` and publishes its own "Issue queue" annotation, so `/Debug/Sections` still shows where a reported issue lands — contributed by the owning section, not by Issues. A queue key need not equal its section's name: `Profiles` (merged into Users) and `Legal` (renamed Consent) are declared by Users and Consent under the spelling their stored rows carry, so those queues keep routing to `UsersAdmin` and `ConsentAdmin` with no migration — and `/Debug/Sections` lists both as unmatched annotations, which is the rename showing rather than hiding. A key nobody declares falls through to the Admin-only queue. Validation still keys off `IssueSectionRouting`, not `ISectionCatalog`: the catalog is the set of sections that exist, the routing lookup is the set of queues they declared.
- New tables that logically belong to Issues must be added to this doc's Architecture block; do not silently grow the section's footprint.

Section-change refusals return a resource key and optional character limit; the member controller localizes terminal-state and length feedback in all supported cultures. Unexpected failures use the generic localized error. Existing safe English API reasons, refusal HTTP status, authorization, unchanged-data and audit/badge behavior remain.
