<!-- freshness:triggers
  src/Sections/Humans.Audit/**
  src/Sections/Humans.Audit/Contracts/**
  src/Humans.Base/Audit/**
-->
<!-- freshness:flag-on-change
  Audit log append-only invariant, audit action definitions and registry, and self-persisting semantics — review when AuditLog service/repo/entity changes.
-->

# Audit Log — Section Invariants

Vocabulary: [`CONTEXT.md`](CONTEXT.md).

System audit trail in two sides: who did what, when, to which entity. Used by every section that performs a privileged or irreversible action. The **permanent side** is append-only per design-rules.md, *Append-only entities*; the **temporary side** holds actions declared `AuditKept.RetentionPeriod` and is deleted once older than the app-wide retention period. Reads show both sides together.

- **For:** the Board can see what people, admins and automation did to members' records and the association's data, after the fact, without trusting anyone's memory.
- **Good looks like:** every privileged or automated change leaves one row, written after the change saves; nothing can edit or delete a permanent row, and a temporary row goes only by age or erasure; any page can show the history of the thing it shows without reading audit itself; every shown entry names people, never ids.
- **Deliberate choices:** best-effort writes (an audit hiccup never fails the business step); no cache; database-side filtering because the table never stops growing; no retention or pruning on the permanent side, under GDPR Art. 30 and 17(3)(b); two tables rather than a flag, so the delete-refusing triggers keep guarding every permanent row.
- **Out of scope:** Google sync history (Google's own log), deciding anything from audit rows.

## Concepts

- An **Audit Log Entry** is an append-only record of a single user-initiated or job-initiated action. Captures actor (or System with the job name), action, subject and optional target, free-text description, and timestamp.
- The **kept side** (`AuditKept`) is a required argument on every `AuditActionDefinition`, with no default: `Forever` writes to `audit_log_entries`, `RetentionPeriod` to `audit_log_temporary_entries`. Changing an action's side affects new entries only; existing rows never move. `/Audit/Actions` lists every declared action with its side, and entries on the temporary side show a "temporary" marker wherever they render.
- An **audit action** is an `AuditActionDefinition` (`Humans.Audit.Contracts`): the stored `Name`, the English `Verb` and `SelfVerb` for the narrative line, `DescriptionIsTail`, `Alert` (highlighted rows, counted on the admin page) and `QuickFilter` (a button label on the admin page). The section that writes an action declares it as a `public static readonly` field on its `<Section>AuditActions : AuditActionContributor` class and registers that class as an `IAuditActionContributor`; `AuditActionRegistry` collects every contributor at startup, fails the boot on a duplicate (ignoring case, as filters match) or over-long name, and resolves a stored name back to its definition for rendering (a name nobody declares any more renders as a bare definition). When a section is deleted, its stored names move to this section's `RetiredAuditActions`, so they stay declared. The name is a contract — grep it to find the single writer.
- `SurveyResponsesExported` records the requesting human, survey id and response row count for available Surveys response exports.
- **Self-persisting audit** (design-rules.md, *Decorators versus in-service crosscuts*): `IAuditLogService.LogAsync` saves each entry immediately via `IAuditLogRepository.AddAsync`, which uses `IDbContextFactory<AuditLogDbContext>` to open a fresh per-call context and `SaveChangesAsync`. Callers do not need to `SaveChanges` to flush audit, and must not expect audit to roll back if a later business step fails.
- **Best-effort** — audit save failures are logged at Error and swallowed inside `AuditLogService.PersistAsync`. An audit hiccup never fails the business operation that called it.

## Data Model

### AuditLogEntry

Append-only per design-rules.md, *Append-only entities*. Enforced by the Postgres triggers `prevent_audit_log_update` / `prevent_audit_log_delete` (both calling `prevent_audit_log_modification()`, which raises an exception on any UPDATE or DELETE against `audit_log_entries`). The section's baseline migration, `Data/Migrations/20260810193154_BaselineAuditLog.cs`, creates them.

**Table:** `audit_log_entries` (DbSet `AuditLogEntries`, `AuditLogDbContext`, history `__EFMigrationsHistory_AuditLog`)

| Property | Type | Purpose |
|----------|------|---------|
| Id | Guid | PK |
| Action | string (100) | An `AuditActionDefinition.Name` |
| SubjectType | string (100) | Type of the subject, the thing the action was done to (e.g. `"User"`, `"Team"`, `"GoogleResource"`) |
| SubjectId | Guid | Id of the subject (non-nullable) |
| Description | text | Complete human-readable description of what happened |
| OccurredAt | Instant | When the action occurred — callers stamp via `IClock` |
| ActorUserId | Guid? | Bare cross-section Guid column — no FK constraint, no nav. Nullable because system jobs write audit with no actor. |
| TargetId | Guid? | Id of the target, a second thing the action involved (e.g. the added user when SubjectType=Team) |
| TargetType | string? (100) | Type of the target |
| JobName | string? (100) | The background job that wrote the entry; null for human actors. Older job entries carry the job name as a description prefix instead. |

**Dropped columns.** `ResourceId`, `Success`, `ErrorMessage`, `Role`, `SyncSource` and `UserEmail` were the Google-sync wing, replaced by Google's `google_sync_log_entries` in nobodies-collective/Humans#1083. Google copied the old rows across, and the columns were then dropped; the old audit rows themselves stay.

**Indexes:** `(SubjectType, SubjectId)`, `(TargetType, TargetId)`, `OccurredAt`, `Action`.

### TemporaryAuditLogEntry

The temporary side. Same columns, lengths and indexes as `AuditLogEntry` (without the retired Google columns), and no triggers. Deleted only by `IRetentionPeriodContributor.DeleteOlderThanAsync`, which the Settings section's daily `RetentionPeriodJob` calls with the cutoff, and by GDPR erasure.

**Table:** `audit_log_temporary_entries` (DbSet `TemporaryAuditLogEntries`, `AuditLogDbContext`)

**Reads:** every repository read runs over both tables as one `UNION ALL` query, so filters, order and paging run in the database. Each row comes back as an `AuditLogEntrySnapshot` carrying the side it is stored on, which `AuditEntry.Kept` passes to the views.

Note: Budget's field-level changes are the `BudgetChanged` action on the temporary side; its retired `budget_audit_logs` table is read only by the temporary import.

## Routing

All Audit Log routes are owned by `AuditController` (`[Route("Audit")]`).

| Route | Action | Auth policy |
|-------|--------|------------|
| `GET /Audit` | `AuditController.Index` | `BoardOrAdmin` |
| `GET /Audit/Actions` | `AuditController.Actions` | `BoardOrAdmin` |

Drive-activity checks belong to [Monitor](../../Humans.Monitor/Docs/Monitor.md).
Per-resource and per-human sync audits belong to
[Google](../../Humans.Google/Docs/Google.md):

| Route | Now |
|---|---|
| `POST /Monitor/CheckDriveActivity` | `MonitorController.CheckDriveActivity`, `BoardOrAdmin` |
| `GET /Google/Resource/{id}` | `GoogleController.Resource`, `BoardOrAdmin` |
| `GET /Google/Human/{id}` | `GoogleController.Human`, `UsersPolicies.Read` |

`AuditController` injects the internal `AuditViewerService`. The Audit log navigation entry opens `/Audit`, where the heading shows the entry count for the current filter across all pages.

## Actors & Roles

| Actor | Capabilities |
|-------|--------------|
| Any service / job | Write audit entries via `IAuditLogService.LogAsync(...)`: the caller overloads (no actor; new code), or the older human and job overloads. No authorization check at the log site — the caller has already authorized the underlying action |
| Board, Admin | View the system audit log via `GET /Audit` (`[Authorize(Policy = PolicyNames.BoardOrAdmin)]`), with filter + pagination via the internal `AuditViewerService.GetPageAsync` |
| Any authenticated viewer of an entity page | See per-entity audit history rendered through the shared `AuditLogViewComponent` (e.g. on Profile, Team, Calendar, Store order) — entries are scoped by the `<vc:audit-log>` predicate attributes and inherit the host page's authorization |

No one reads audit entries anonymously. The `/Audit` dashboard is gated to BoardOrAdmin; per-entity audit history is gated by the host page's policy.

## Invariants

- The member-accessible widget gallery localizes its parameter descriptions and sample history in every supported culture.

- Audit-list paging computes offsets without integer overflow; pages beyond the available entries stay empty and counts remain unchanged.

- **Temporary import (`ITemporaryAuditImport`, `Contracts/`):** Budget's `budget.audit-log-to-audit` data migration copies its retired history table into the temporary side through it, keeping each row's id, time and actor and skipping ids already copied; Events' moderation copy will reuse it. It refuses an action kept forever, so it never writes the permanent side. It goes when the last of those tables is dropped.
- Permanent entries are append-only. `IAuditLogRepository` exposes `AddAsync`, `GetXxxAsync` and two deletes that touch only `audit_log_temporary_entries` (`DeleteTemporaryBeforeAsync`, `DeleteTemporaryForUserAsync`) — **no** update, and no delete of any kind on `audit_log_entries`.
- The `audit_log_entries` table itself rejects UPDATE and DELETE at the database layer via the `prevent_audit_log_update` and `prevent_audit_log_delete` Postgres triggers (created by `Data/Migrations/20260810193154_BaselineAuditLog.cs`). No application path can mutate or delete an existing row.
- `LogAsync` is self-persisting — each call routes through `AuditLogRepository.AddAsync`, which opens a fresh `DbContext` via `IDbContextFactory<AuditLogDbContext>`, adds the entry, and calls `SaveChangesAsync`. Callers do not flush audit.
- Descriptions preserve complete action details without a separate length cap. Valid 4000-character Workgroup notes still fit when their audit descriptions include action and document names.
- Callers must audit **after** their business transaction commits (design-rules.md, *Decorators versus in-service crosscuts*). An independent audit write cannot roll back with a later business failure.
- Audit commits separately from the business change. The repository suppresses any caller ambient transaction while creating, saving and disposing its per-write context; the caller transaction is restored afterward. The rare failure mode is "business saved, audit did not" — logged loudly, detectable by reconciling row counts, and strictly better than "audit silently vanishes".
- Audit save failures are swallowed after a log at Error inside `AuditLogService.PersistAsync`. The audit `LogAsync` overloads do not throw back to the caller, with one exception: a caller overload (no actor argument) called with neither a signed-in person nor a system scope throws `InvalidOperationException`, because an audited action always has an actor.
- The caller overloads read `ICurrentUserContext`: the signed-in person becomes `ActorUserId`; a system caller's name becomes `JobName`. Sites move to them section by section; the actor and job overloads go once none remain (caller-context plan step 12).
- `ActorUserId` is nullable — system jobs (Cron jobs) write audit entries with no actor; the job-overload `LogAsync(..., string jobName, ...)` stores the job name in `JobName`, and the actor renders as "System (job name)".
- `AuditLogService` implements `IUserDataContributor`, exposing every entry where the user is actor, subject, or target to the GDPR export orchestrator.
- Per-user reads chain-follow merge tombstones via `UserInfo.AllUserIds` of the record `IUserService.GetUserInfoAsync(userId)` returned (the survivor's own id plus `MergedUserIds`; never the requested id) so audit entries written under a now-merged source id surface for the fold target, and a read through a merged-away id shows the survivor's rows too. `IAuditViewerService.GetForUserAsync` can filter stored action names before applying its count, matching subjects and targets while excluding actor-only activity. Applies to `GetByUserAsync`, the per-entity history filter when entity is a User, and `ContributeForUserAsync` (GDPR). Audit entries are append-only (`design-rules.md`, *Append-only entities*) and stay attributed to the source User row by design, `AnonymizeForMergeAsync` does NOT rewrite `ActorUserId` / `SubjectId` / `TargetId` columns.

### `<vc:audit-log>` — the render path for other sections

A section that wants to *show* audit history emits `<vc:audit-log>` with a predicate; it never reads audit itself. The component owns the read (`IAuditViewerService`) and the render; it propagates a cancelled host request instead of logging it as a failed empty history. `include-targets="true"` lets each subject id also match rows that name it as their target, so one component shows everything logged about, say, a Store order: its lines, payments and invoice.

- **Predicates** (first match wins): `subject-ids` (several ids, one query each, merged newest-first, capped at `limit`); otherwise `subject-type` / `subject-id` / `user-id` / `actions`. `since` drops anything older, applied after the read.
- Actions starts in the registry's ordinal name order. The audit-log table sorts When newest first by timestamp, independent of the retention badge. Clicking the active header reverses the order. The paged audit page keeps server sorting.
- **Layouts** (`layout`): `line` (default) is the narrative one-line-per-entry list; `table` is When · Actor · Action · Person · Description · Team, subsettable via `columns`. The Google sync grid is Google's own internal `GoogleSyncLogViewComponent`, not a layout here.
- **Chrome:** `title`, `empty-text`, `column-labels` and `show-card`. AuditResource supplies localized default titles, empty states, column headings and entry labels; host pages can override the chrome. It also supplies action badges and narrative verbs in all supported cultures, keyed by action name, and a definition without entries renders its English verb and its name split into words. `column-labels` is **keyed, not positional** (`when:Fecha,actor:Remitente`): an unsupplied or unknown key falls back to the localized default column heading, and reordering `columns` can never silently mis-header the table.
- Every consuming assembly needs `@addTagHelper *, Humans.Audit` in its `_ViewImports.cshtml`. Missing it is silent: the element ships as inert literal markup with a green build and no runtime error. Pinned by `AuditPageRenderTests` (`Humans.Integration.Tests`, a PR check).

## Negative Access Rules

- Sections **cannot** read audit to render it. Reading `IAuditViewerService` from another section's service, controller or view model to build a table is the anti-pattern `<vc:audit-log>` exists to remove.
- Callers **cannot** update an audit entry or delete a permanent one. The repository exposes no such methods, and the database triggers reject the operation even if a caller went around the repository.
- Services **cannot** call `IAuditLogService.LogAsync` inside an outer `DbContext` transaction expecting audit to roll back with it — audit uses its own context via `IDbContextFactory`.
- Services **cannot** bypass `IAuditLogService` and write `audit_log_entries` directly. `AuditLogRepository` is the only file that touches `DbContext.AuditLogEntries`.
- The permanent side **cannot** be pruned by anyone; its entries persist indefinitely. The temporary side is pruned only by the daily retention job, whose period an admin sets on `/Settings#retention`.
- Audit **cannot** read the retention period: it never references Settings (`crosscut-purity`). The Settings job reads it and passes a cutoff through Base's `IRetentionPeriodContributor`.
- Controllers **cannot** read `audit_log_entries` directly. The `/Audit` page goes through the internal `AuditViewerService.GetPageAsync`, and per-entity / per-user views go through `IAuditViewerService` — the viewer service composes the page (entries + actor/subject/team display batching, with display names resolved through Base's `IEntityNameContributor` fan-out) inside the Audit Log section. `IAuditLogService` is the write side; the read+render path is `IAuditViewerService`.

## Triggers

- **On any privileged business write:** the owning section's service calls `IAuditLogService.LogAsync(action, subjectType, subjectId, description, actorUserId, ...)` after its business `SaveChangesAsync` returns successfully.
- **On a background job action:** the job calls the job overload `IAuditLogService.LogAsync(action, subjectType, subjectId, description, jobName, ...)` — `ActorUserId` is recorded as null and the job name goes in `JobName`.
- **Daily retention run (Settings' `RetentionPeriodJob`, 03:40):** calls `DeleteOlderThanAsync(cutoff)`, which deletes temporary entries only; the job audits each run that deleted anything, with the count. The database triggers reject DELETE on the permanent side in every case.

## Cross-Section Dependencies

Nearly every other section **writes** into this section via `IAuditLogService`. This section depends on almost nothing:

- **No section (display names):** `AuditViewerService` injects `IEnumerable<IEntityNameContributor>` from `Humans.Base` and asks every contributor to name the Guids on a page — actor, person and team ids in one pass. Teams and Users implement it on their existing caching services; ids nobody owns come back unnamed. The sections point at the Base contract; Audit names none of them.
- **GDPR (`IUserDataContributor`):** `AuditLogService` contributes per-user audit slices to the GDPR export orchestrator via `ContributeForUserAsync`. Two slices: `Audit` (action, subject type, time, role) and `AuditTemporary` (the same plus the description, only on rows where the person is not the actor, since an actor's description can quote someone else's data). `EraseForUserAsync` deletes the temporary entries naming that exact user id (actor, subject or target), so the `AuditTemporary` category declares no retention. The `Audit` category is retained under its `ErasureDeclaration`: an append-only record of processing activity (Art. 30) and the evidence trail for the erasure itself (Art. 17(3)(b), Art. 5(1)(f)), including any identifier a description quotes from when the action happened.
- **Users/Identity:** `IUserService.GetUserInfoAsync`, the returned `UserInfo.AllUserIds` chain-follows merge tombstones on every per-user audit read so source-attributed entries surface for the fold target. The read also resolves a tombstone id forward to its survivor, so a per-user audit read keyed on a merged-away id returns the survivor's history.

- **Retention (`IRetentionPeriodContributor`, Base):** `AuditLogService` implements it for the temporary side; the Settings section's job is the only caller.

No other cross-section writes from this section outward. Audit is a sink.

## Architecture

**Owning services:** `AuditLogService` (write + raw queries) and `AuditViewerService` (read+render), both `Humans.Audit.Services`, plus the singleton `AuditActionRegistry` (also registered as an `IHostedService` so it is built at startup). Verbs and flags come from the `AuditActionDefinition` on each `AuditEntry`, which backs both `RenderPlainText` (agent tool output, with viewer-GUID → "You" substitution) and the shared `_Entry.cshtml` partial (view-component HTML composition).
**Append failures:** user and background-job writes remain best-effort. A failed save logs Error with the exception and the attempted entry's ID, action, subject, timestamp, actor, target, job name and description. Only a successful save emits the informational audit-success log.
**Owned tables:** `audit_log_entries`, `audit_log_temporary_entries`
**Status:** G5 — own project `src/Sections/Humans.Audit`, cross-section surface in its `Contracts/` folder (nobodies-collective/Humans#866).

### Read+render path and the Contracts home

`AuditViewerService` wraps the section's own `IAuditLogReader` raw queries with actor, person and team name resolution, taken from `IEnumerable<IEntityNameContributor>` (`Humans.Base`). Its one project reference is `Humans.Base`, which also carries `IUserService` for merge-tombstone chain-following.

**Two homes, one namespace.** The append path every section calls — `IAuditLogService` (writes only) and `AuditActionDefinition` / `IAuditActionContributor` / `AuditActionContributor` — lives in `src/Humans.Base/Audit/`, so writers need no reference to this section. The section's `Contracts/` folder keeps every read: `IAuditViewerService` / `AuditEntry` (Agent, Issues, Expenses, Users, Shifts) and the temporary `ITemporaryAuditImport` (Budget). All use namespace `Humans.Audit.Contracts`.

User-history reads recognize `User`, `Profile` and `WorkspaceAccount` subjects as people, matching the rendering resolver. Both the agent history and user-filtered component include these direct entries as well as target entries; the component also includes actions taken by the user. Explicit subject-type filters remain exact.

**Section-internal reads: `IAuditLogReader`.** `internal interface IAuditLogReader` (`Services/IAuditLogReader.cs`) holds the raw-snapshot reads, over the internal `AuditLogEntrySnapshot`, whose only caller is `AuditViewerService` — `GetFilteredAsync`, `GetByUserAsync` and `GetFilteredEntriesAsync`. `AuditLogService` implements it alongside `IAuditLogService`; `Section.Register` maps both to the same scoped instance. Nothing outside this assembly can name it, which is the point: those reads stay off the public surface.

**`<vc:audit-log>` binding.** The component is public in `Humans.Audit.ViewComponents`; its views are at `Views/Shared/Components/AuditLog/`. Every consuming assembly — `Humans.Budget`, `Humans.Calendar`, `Humans.Expenses`, `Humans.Store`, `Humans.Teams`, `Humans.Tickets`, `Humans.Users` — needs both a `ProjectReference` and `@addTagHelper *, Humans.Audit` in its `_ViewImports.cshtml`; a missing directive ships inert literal markup with a green build. Note the reference can be IL-invisible: Razor resolves `@addTagHelper` at compile time and the generated tag helper names no type from this assembly, so a consumer that only *renders* audit shows no `Humans.Audit` entry in `GetReferencedAssemblies()`. Seeded-marker render assertions guard the binding (`Humans.Integration.Tests`, a PR check): `AuditPageRenderTests` on `/Users/Admin/{id}` and `/Profile/{id}` and a check that `/Development/Components` renders a sample instead of the seeded audit entry, `StoreControllerTests` on `/Store/Order/{id}`, plus a source scan asserting every `<vc:audit-log>` call site sits under a `_ViewImports` chain that binds it.

- `AuditLogService` (`internal sealed`, `Humans.Audit.Services`) depends only on abstractions — no `DbContext`, no `IMemoryCache`. Its cross-section surface is `IAuditLogService`'s two `LogAsync` overloads; cross-section reads go through `IAuditViewerService`.
- `IAuditLogRepository` (impl `src/Sections/Humans.Audit/Data/AuditLogRepository.cs`, `internal sealed`) is the only file that touches `DbContext.AuditLogEntries` — confirmed by source: no other repository references the `AuditLogEntries` DbSet. Uses `IDbContextFactory<AuditLogDbContext>` with short-lived contexts per call.
- **Decorator decision — no caching decorator (the no-decorator shape in design-rules.md, *Section caching pattern*).** Writes are scattered across most sections; reads are admin-only and already filtered server-side by index. No benefit from a section-owned cache.
- **Predicate-pushed reads (sanctioned exception to `no-linq-at-db-layer`).** Unlike most sections where in-memory filtering is preferred, `IAuditLogRepository` keeps predicate-pushed query methods (`GetByUserIdsAsync`, `GetFilteredAsync`, `GetFilteredEntriesAsync`, etc.) rather than exposing a `GetAll().Where(...)` surface. Reason: `audit_log_entries` is a large append-only table with many writers, indefinite retention, and no ceiling on row count — loading all rows into RAM for in-memory filtering does not scale here. The section doc explicitly justifies this exception.
- **Append-only enforcement:** the Postgres triggers `prevent_audit_log_update` and `prevent_audit_log_delete` reject UPDATE/DELETE on `audit_log_entries`; `IAuditLogRepository` has no update at all, and its deletes name only the temporary table.
- **Own DbContext (#858):** `AuditLogDbContext` (`src/Sections/Humans.Audit/Data/AuditLogDbContext.cs`) maps `audit_log_entries` and `audit_log_temporary_entries`, migrates under `Data/Migrations/` against `__EFMigrationsHistory_AuditLog`, and carries the immutability triggers in its baseline.
- **Cross-domain navs on the entity:** `ActorUserId`, `SubjectId` and `TargetId` are bare cross-section Guid columns — no FK constraint, no nav property. Display names for those Guids come from the `IEntityNameContributor` fan-out.

- **Member-facing resources.** `AuditResource` localizes line/table entry labels, action badges and person/self/no-person verb forms in en, es, de, it, fr, ca and nl, keyed by action name; a definition with no entry falls back to its English verb and its name split into words. Stored descriptions and `RenderPlainText` output stay unchanged. Admin-only `/Audit` pages retain English copy under the admin localization exemption; the admin page's quick-filter buttons and alert banner come from the registry's `QuickFilter` and `Alert` flags, not from the view.

### Touch-and-clean guidance

- A new audit action is a field on your section's `<Section>AuditActions`, documented in your section's `Docs/<Section>.md`; nothing in this section changes. Reviewers should be able to grep the name to find the single writer.
- Do **not** call `IAuditLogService.LogAsync` before the business save. Audit goes after, always.
- Do **not** add an update, or a delete that touches `audit_log_entries`, to `IAuditLogRepository`; the database triggers will reject the operation regardless.
- Do **not** add a `Kept` column or flag to one table instead of the second table: the triggers guard the permanent side precisely because no temporary row ever shares its table.
- Do **not** attempt to log inside an outer transaction expecting rollback — audit commits independently via its own `DbContext`.
- Do **not** read `audit_log_entries` from outside this section. New admin dashboards go through `IAuditViewerService`; a new raw-snapshot read belongs on the internal `IAuditLogReader`, and only a read another section genuinely cannot get from the view component earns a place on `IAuditLogService`.
- Do **not** read `budget_audit_logs` as live history: Budget's changes are `BudgetChanged` entries on the temporary side, rendered at `/Budget/Admin/Changes` through `<vc:audit-log>`.
