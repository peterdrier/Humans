<!-- freshness:triggers
  src/Sections/Humans.Debug/**
  src/Humans.Base/ViewComponents/AdminNavComposition.cs
  src/Humans.Web/Middleware/ClientStatsMiddleware.cs
  src/Humans.Web/Services/ClientStatsTracker.cs
  src/Humans.Web/Program.cs
  src/Humans.Base/Interfaces/ISectionBackfills.cs
  src/Humans.Base/Interfaces/ISectionHandovers.cs
  src/Humans.Base/Hosting/DatabaseMigrationHostedService.cs
-->

# Debug - Section Invariants

Debug owns operational diagnostics. The Board reads them and admins can act. It owns no tables.

## Concepts

- The **Debug** section is the developer/diagnostics area: operator pages (readable by Board and Admin, actionable by Admin) surfacing operational insight (client demographics, request health, logs, cache/db stats, timings, configuration status, the section catalog) that belongs to no domain section.
- The signed-in design reference lives in [Development](../../Humans.Development/Docs/Development.md).
- The section owns no domain data. Most figures it shows come from process-local, in-memory trackers that reset on every restart/redeploy.
- **Community** follows Operations on `/Admin` for Board and Admin. The roster counts real full-access members of the Volunteers team. Each dot stands for one Volunteer. A team is an active, non-system team. The tier breakdown uses the recorded membership tier. Sign-in recency uses only the last recorded sign-in.
- Known contacts include imported accounts with a nonblank notification address. All populations omit fake accounts, tombstones and pending deletions. A person counts once in the union of ticket holders (including arrivals) and people with a pending or confirmed shift. A buyer paid a positive amount on a paid order and can be buying for others. Only a member's own NotAttending declaration counts as saying they aren't coming. That person can still contribute.
- The remaining group has no linked ticket, arrival, purchase, active shift or recorded absence for this event. Its explicit marketing opt-ins are a count only. No addresses, member IDs or recipient lists go to the browser. Missing or wrapped events hide event measures. Failed reads must not turn into a bigger potential audience.
- Activity compares four complete UTC weeks ending yesterday. Counts use the current surviving records and can change after a merge, deletion or refund. New accounts include imports. The Google and email details use their own Admin checks. Client diagnostics now holds sign-in methods and contrast preferences.
- It is the permanent home of **backfills**: every section's operator-run copy from a legacy shape into its own (see [Backfills](#backfills)).

## Data Model

This section owns no entities. Displayed telemetry comes from in-memory, process-local singletons (`IClientStatsTracker`, `IHttpStatusTracker`, query/cache statistics). Migration status routes through diagnostics services rather than domain repositories.

## Routing

`DebugController`, `UsersDebugController` and `BackfillsController` serve `/Debug/*`.

| Route | Method | Auth | Purpose |
|-------|--------|------|---------|
| `/Debug/Logs` | GET | Board, Admin | In-memory warning/error log buffer; optional `minLevel` query param filters to `Warning`, `Error`, or `Fatal` |
| `logs` (MCP tool) | call | Board, Admin | The same buffer, one row per message template and exception type with a count and first and last time, newest first; process start and lifetime counts on top; `errorsOnly`, `search`, `limit` 1..50, `stack` adds the newest trace's top 8 lines; text cut at 300 characters. `at`, a row's last time, returns only that second's events, ungrouped, each with the message uncut and the whole exception text, trace and inner exceptions included |
| `/Debug/HttpErrors` | GET | Board, Admin | Rolling buffer of the last 1000 error responses (status > 399); per-request detail with timestamp, code, method, URL, IP, user, and classified client label |
| `/Debug/Configuration` | GET | Board, Admin | Auto-discovered configuration status; sensitive values masked; setup instructions for each credential |
| `/Debug/DbVersion` | GET | Anonymous | Migration status JSON for deployment tooling |
| `/Debug/Database` | GET | Board, Admin | Server version, size, connections, settings, extensions; per-table live row counts (pg_stat, no count(*)), sizes and activity; per-index size and scans |
| `/Debug/DbStats` | GET | Board, Admin | Query statistics |
| `/Debug/DbStats/Reset` | POST | Admin | Reset query statistics |
| `/Debug/CacheStats` | GET | Board, Admin | Cache hit/miss counts and live entries by key type, including types with no lookups since reset |
| `/Debug/CacheStats/Reset` | POST | Admin | Reset lookup counters while retaining cached entries |
| `/Debug/ClientStats` | GET | Board, Admin | Browser/device/status-code telemetry |
| `/Debug/Users` | GET | Board, Admin | All-users debug grid (`UsersDebugController`): flat paginated/sortable table of every user incl. tombstones, from `IUserService.GetAllRawUserInfosAsync` plus tickets, consent review clearance and recorded marketing opt-in. Marketing sorts by the value shown. A dash means no preference. Page size 10–200, offsets past the end give an empty page |
| `/Debug/Backfills` | GET | Board, Admin | Every registered backfill, one tab per key: section, title, what it retires, pending count and every pending row |
| `/Debug/Backfills/Apply` | POST | Admin | Run one backfill (`key`) for the acting admin; `data-confirm`, antiforgery, audited `DataMigrationApplied`; redirects back to that backfill's tab |
| `/api/backfills` | GET | Anonymous | Backfill progress JSON — keys, pending counts, done flags; never row data |
| `/Debug/Timings` | GET | Board, Admin | Operation timing table: per-operation call count, last/avg/min/max ms, total ms, last-called timestamp; ordered by total cost descending |
| `/Debug/Sections` | GET | Board, Admin | The DI-published section catalog: every discovered section with its tables, contracts, resx set, seams, dependencies, and which of guide page / agent doc key / issue queue it has |

## Actors & Roles

| Actor | Capabilities |
|-------|--------------|
| Board | Reads every page; no POST |
| Admin | Full access to every page, including every POST |
| Anyone | `/Debug/DbVersion` (migration names and counts) and `/api/backfills` (backfill keys and counts) |
| All other roles | Nothing else - an authenticated user who is neither Board nor Admin gets `302 -> /Account/AccessDenied` on every admin-gated page (cookie authentication's `AccessDeniedPath`, app-wide) |

## Invariants

- Operation timing rows measure instrumented `TimeOperation` scopes and snapshot in-process aggregates since startup.

- Controllers require `PolicyNames.BoardOrAdmin` and POSTs also require `PolicyNames.AdminOnly`. The anonymous migration status endpoints return counts and identifiers only.
- Sensitive configuration values never render in full on `/Debug/Configuration`: at most the first four characters, and values of four characters or fewer are fully masked. Pinned by `DebugControllerTests`.
- `/Debug/Configuration` shows, under each section, how to make every credential it registers: where, every scope or permission, the steps, the exact environment variable (`Section__Key`, or the bare name of an env-only setting), which environments carry it and how to check it. Debug only renders: the text is the `CredentialSetup` the owning section registers with its setting, so no instructions live here. Facts not confirmed from the code or the vendor's public documentation are marked "Not verified". Every sensitive setting has one, pinned by `SectionConfigurationSeamTests`.
- Debug owns no domain data; its in-memory telemetry is process-local and resets on restart/redeploy.
- New developer/diagnostics pages are added here (`/Debug/*`), never under `/Admin/*`.
- Debug pages do not mutate domain state themselves. The other POSTs reset in-memory statistics or toggle an in-memory table-demo approval. The one domain write reachable from here is `/Debug/Backfills/Apply`, and it runs the *owning* section's delegate — Debug never touches another section's data itself.
- Buffer reads (`/Debug/Logs`, `/Debug/HttpErrors`) clamp `count` to 1..1000.

## Negative Access Rules

- A user who is neither Board nor Admin cannot reach gated Debug pages: `302 -> /Account/AccessDenied`, pinned by `DebugPageRenderTests` (`Humans.Integration.Tests`, run after each merge to main and nightly, not on a PR).
- Backfill Apply is Admin-only (Board reads the screen), antiforgery-protected, and audited.
- `/api/backfills` never returns row data — no user id, email or legacy value. Pinned by `BackfillsTests`.
- Operator pages use English copy. `DebugArchitectureTests` checks that Debug binds no localizers.

## Triggers

Telemetry collection is described below. The one write trigger is `/Debug/Backfills/Apply`; a retired handover also runs at start-up through `DatabaseMigrationHostedService` (see [Backfills](#backfills)).

## Telemetry

Client demographics count successful HTML GET responses (2xx/3xx), not assets, JSON or failed form submissions. Shell's `ClientStatsMiddleware` feeds `IClientStatsTracker`; Debug reads its snapshots. User-agent classification supplies operating-system, browser, device and crawler labels. Device classes are Mobile, Desktop and Bot; crawler names have a separate breakdown.

The anonymous `/api/client-metrics` beacon records only screen width and height, with no user, IP or user-agent correlation. `client-metrics.js` uses `sendBeacon` and a sessionStorage guard. Accepted dimensions are 1..16384; resolution buckets have a soft cap of 200, with new values then grouped as Other. Concurrent first sightings may slightly exceed that cap. All telemetry resets on process restart; none is persisted.

`IHttpStatusTracker` passively observes ASP.NET Core's `http.server.request.duration` through a `MeterListener`, counting all response types by status code without resetting or interfering with the OpenTelemetry export.

The HTTP-error buffer retains the latest 1000 entries, newest first. URLs are capped at 200 UTF-16 units and user agents at 150, without splitting surrogate pairs. Lifetime per-code counts survive buffer eviction and support the page's status filters. Entries include time, code, method, URL, IP, authenticated user and classified client label; raw user-agent text is available as a tooltip. These request details are separate from the anonymous resolution tallies.

Aborted requests record as 499, except authenticated `/Profile/Picture` aborts caused by routine navigation. Status-code-page re-executions are skipped to avoid duplicates; exception-handler re-executions retain the original failing path. Before the tracker middleware runs, the rate limiter records 429s and the private upload gate records its 404s under `/uploads/[private]` without a filename or query. Requests rejected by Kestrel before the pipeline do not reach this buffer, so its counts can differ from the status-code meter. These entries do not become Serilog warnings: bot floods must not evict real warnings from the log buffer.

## Backfills

The single screen and status endpoint for every section's legacy → new copy, as `memory/process/no-data-backfills.md` requires (review every row → confirm → audit), so no section ever ships its own Temp backfill screen.

- **Seam:** a section implements `ISectionBackfills` (`Humans.Base.Interfaces`) and returns `Backfill` records: a stable section-first `Key` (`<section>.<what-it-moves>`), `Section`, `Title`, `Retires` (what the retirement PR deletes), a `Status` delegate returning `BackfillStatus` (column headings plus **every** pending row — no sampling, no paging) and an `Apply` delegate taking the actor and returning rows written. The delegates resolve the owning section's own services from the request scope, so the copy stays inside the owner; Debug only calls the interface. Discovered like every other contribution seam.
- **Handovers:** a copy plain SQL can express is registered instead as a `Handover` (`ISectionHandovers`, `Humans.Base.Interfaces`): a pending query (its columns are the screen's columns), the statements (one transaction, each returning `action`, `subject_type`, `subject_id`, `description` per changed row), the audit `Actions` they return, the migrations it runs `After`, the drop it runs `Before`, and an optional `Reload` for the section's cache. While `Retired` is false it shows on this screen like any migration; Apply runs the statements and writes one audit entry per changed row with the admin as actor, then `DataMigrationApplied`. Once `Retired` it leaves the screen and start-up runs it on any deployment that has not, before its `Before` drop (`DatabaseMigrationHostedService`); a failure stops start-up on a fixed page, with the reason in the server log. Rules and reasons: [database-changes.md](../../../../docs/architecture/database-changes.md).
- **Host:** `BackfillService` (scoped, registered in `Section.Register`) collects the backfills, reads their status, and applies one by key — then writes `DebugAuditActions.BackfillApplied` (stored action name `DataMigrationApplied`, entity type `DataMigration`, description naming key, section and rows written, the acting admin as actor). An unknown key writes and audits nothing (404 on the screen).
- **Ordering:** the screen controller and status endpoint each order reports by ordinal section, then key. Status collection does not impose presentation ordering.
- Backfill Apply resolves the signed-in account before invoking an owner delegate and records the surviving account as actor after a merge. Missing accounts receive 401.
- **Screen:** `/Debug/Backfills` (`BackfillsController`, `BoardOrAdmin` to read, `AdminOnly` to apply, linked from the Debug admin group) shows each backfill with its pending rows and an **Apply (N)** button (`data-confirm`, `[ValidateAntiForgeryToken]`). Every backfill is idempotent: a second apply finds nothing pending, and a done migration shows a Done badge instead of the button.
- **Endpoint:** `GET /api/backfills` (`Section`'s `ISectionEndpoints`, `AllowAnonymous`) returns `{ "version": "...", "backfills": [ { "key": "...", "pending": 0, "done": true } ] }` — the `version` is `/api/version`'s. A development session polls production's endpoint to learn when a backfill is done; that reading is the approval for its retirement and drop PRs (`memory/architecture/destructive-drops-need-approval.md`).
- **Why the counts are safe to publish:** they are membership-shaped aggregates (how many profiles still hold a legacy value) with no row data — no id, name, address or value — and say nothing about any one member. Row data stays behind `BoardOrAdmin` on the screen.
- **Lifecycle:** a move PR adds the copy (a handover when plain SQL can express it, else a code migration); QA and production operators apply it from the screen; once production reports `done`, a retirement PR deletes the fallback and obsolete fields and marks a handover `Retired` (its registration stays, for other deployments); then a drop PR removes the legacy columns, and the handover names that migration as its `Before`. A code migration's retirement PR deletes it and registers a retired handover under its key where plain SQL can express the copy; otherwise it lists it as a checkpoint, the version other deployments stop on to apply it ([database-changes.md](../../../../docs/architecture/database-changes.md#checkpoints)). Live registrations come from each section’s `ISectionBackfills` and `ISectionHandovers` contributions.

## Cross-Section Dependencies

Debug consumes in-memory telemetry trackers (`IClientStatsTracker`, `IHttpStatusTracker`, query/cache statistics), the configuration registry, `IAdminDatabaseDiagnosticsService` for migration status, `/Debug/Database` server/table/index info, and `ISectionCatalog` (`Humans.Base.Interfaces`, published by Shell at startup) to render `/Debug/Sections`. That page names no section: everything on it arrives through the catalog.

`/Debug/Backfills` and `/api/backfills` compose every section's `ISectionBackfills` and `ISectionHandovers` contributions and audit through `IAuditLogService`; they name no section.

The all-users grid reads `IUserService.GetAllRawUserInfosAsync` and the `UserInfo` projection, plus Consent's `IConsentService.GetConsentReviewsAsync` for its consent column and Tickets' `ITicketService.GetAllParticipationsAsync` for its has-a-ticket column (any event), and Email's `ICommunicationPreferenceService.GetPreferencesForCategoryAsync(Marketing)` for its Marketing column.

Community reads `IUserService`, `ITeamService`, `IGovernanceService`, `ISettingsService`, `ITicketService`, `IShiftView`, `ICampService` and `ICommunicationPreferenceService` through their contracts. Workgroups supplies its own activity ratio, Shifts and Email supply daily counts, and Google supplies its latest successful sync action through section chrome.

- **Audit actions:** declared on `DebugAuditActions` (`src/Sections/Humans.Debug/DebugAuditActions.cs`), one `AuditActionDefinition` each, written through `IAuditLogService`: `BackfillApplied` (stored as `DataMigrationApplied`, the name rows already carry).

## Architecture

**Owning services:** `BackfillService` (scoped; hosts the backfills, owns no data). The diagnostics controllers project singleton snapshots into view models. One static calculator (`UserSetMembershipCalculator`) backs the dashboard card. `LogsTool` (`Mcp/`) is the MCP `logs` tool over the same `InMemoryLogSink` as `/Debug/Logs`.
**Owned tables:** None.

- All controllers are `internal sealed` in `Humans.Debug.Controllers`, routed by Shell's `SectionControllerFeatureProvider`. `DebugController` consumes telemetry trackers, configuration metadata, query/cache counters, and admin database diagnostics, all of them Base singletons registered by their owners.
- `Section.Register` adds `BackfillService`, the `DebugAuditActions` audit-action contributor and the MCP `LogsTool`; `ISection` is also what puts the assembly in the discovered-sections log. `Contracts/` holds only a README - nothing outside the section names a Debug type (the backfill seam lives in Base).
- `Section`'s `ISectionEndpoints` maps `/api/backfills` beside the Shell's `/api/version`.
- `Section`'s seams contribute: `ISectionAdminNav` supplies the Debug sidebar group, merged into the Shell nav by `AdminNavComposition`; `ISectionChrome` contributes the `UserSetMembershipCard` view component to the admin dashboard's chrome slot.
- The section references `Humans.Base` despite owning no tables: it names `QueryStatistics` (`Humans.Base.Data`) and the host-local `InMemoryLogSink` (`Humans.Base.Logging`; Shell configures it from `Program.cs`, and Backdoor's `BackdoorLogsController` reads the same DI instance at `/api/backdoor/logs`). Cache-entry counts come from `ICacheStatsProvider.GetActiveEntryCounts()`; Debug never names `TrackingMemoryCache`.
- **Decorator decision - no caching decorator.** Owns no data; the trackers are already in-memory singletons.
- **Cross-domain navs:** N/A - owns no entities.
