<!-- freshness:triggers
  src/Sections/Humans.Debug/**
  src/Humans.Base/ViewComponents/AdminNavComposition.cs
  src/Humans.Web/Middleware/ClientStatsMiddleware.cs
  src/Humans.Web/Services/ClientStatsTracker.cs
  src/Humans.Web/Program.cs
  src/Humans.Base/Interfaces/ISectionDataMigrations.cs
  src/Humans.Base/Interfaces/ISectionHandovers.cs
  src/Humans.Base/Hosting/DatabaseMigrationHostedService.cs
-->

# Debug - Section Invariants

Developer/diagnostics section: operator pages (Board reads, Admin acts) exposing operational insight that no domain section owns, plus the design reference (colour palette, widget gallery, format and translation galleries). Owns no tables.

## Concepts

- The **Debug** section is the developer/diagnostics area: operator pages (readable by Board and Admin, actionable by Admin) surfacing operational insight (client demographics, request health, logs, cache/db stats, timings, configuration status, the section catalog) that belongs to no domain section.
- It is the home for "any tool a developer wants." New developer/diagnostic pages live at `/Debug/*`, not under the `/Admin/*` shell route.
- It also hosts the **design reference**: `/ColorPalette` (tokens, controls, typography), `/Debug/WidgetGallery` (every reusable widget rendered against sample data), `/Debug/ScreenRules` (a do and a don't for each screen rule a person checks by looking), `/Debug/FormatGallery` and `/Debug/Translations`.
- The section owns no domain data. Most figures it shows come from process-local, in-memory trackers that reset on every restart/redeploy.
- The User set membership charts under More statistics on `/Admin` draw once their containers have a visible width and resize with the available space.
- It is the permanent home of **data migrations**: every section's operator-run copy from a legacy shape into its own (see [Data migrations](#data-migrations)).

## Data Model

This section owns no entities. Displayed telemetry comes from in-memory, process-local singletons (`IClientStatsTracker`, `IHttpStatusTracker`, query/cache statistics). Migration status routes through diagnostics services rather than domain repositories.

## Routing

Controllers: `DebugController` (`/Debug/*`, diagnostics and the reflection galleries), `UsersDebugController` (`/Debug/Users`), `DataMigrationsController` (`/Debug/DataMigrations`), `WidgetGalleryController` (`/Debug/WidgetGallery`), `ScreenRulesController` (`/Debug/ScreenRules`) and `ColorPaletteController` (`/ColorPalette`). Pages sit at `/Debug/<Page>` directly, not `/Debug/Admin/*`: the section has no user-facing pages, so there is no public-vs-admin split to disambiguate. The `/<Section>/Admin/*` shape in [`../../../../memory/architecture/no-admin-url-section.md`](../../../../memory/architecture/no-admin-url-section.md) exists to separate admin actions from public ones inside a mixed section.

| Route | Method | Auth | Purpose |
|-------|--------|------|---------|
| `/Debug/Logs` | GET | Board, Admin | In-memory warning/error log buffer; optional `minLevel` query param filters to `Warning`, `Error`, or `Fatal` |
| `logs` (MCP tool) | call | Board, Admin | The same buffer, one row per message template and exception type with a count and first and last time, newest first; process start and lifetime counts on top; `errorsOnly`, `search`, `limit` 1..50, `stack` adds the newest trace's top 8 lines; text cut at 300 characters. `at`, a row's last time, returns only that second's events, ungrouped, each with the message uncut and the whole exception text, trace and inner exceptions included |
| `/Debug/HttpErrors` | GET | Board, Admin | Rolling buffer of the last 1000 error responses (status > 399); per-request detail with timestamp, code, method, URL, IP, user, and classified client label |
| `/Debug/Configuration` | GET | Board, Admin | Auto-discovered configuration status; sensitive values masked |
| `/Debug/DbVersion` | GET | Anonymous | Migration status JSON for deployment tooling |
| `/Debug/Database` | GET | Board, Admin | Server version, size, connections, settings, extensions; per-table live row counts (pg_stat, no count(*)), sizes and activity; per-index size and scans |
| `/Debug/DbStats` | GET | Board, Admin | Query statistics |
| `/Debug/DbStats/Reset` | POST | Admin | Reset query statistics |
| `/Debug/CacheStats` | GET | Board, Admin | Cache hit/miss/size statistics |
| `/Debug/CacheStats/Reset` | POST | Admin | Reset cache statistics |
| `/Debug/ClientStats` | GET | Board, Admin | Browser/device/status-code telemetry |
| `/Debug/FormatGallery` | GET | Board, Admin | Date/time formatting reference |
| `/Debug/Translations` | GET | Board, Admin | Translation coverage for every resource set: `SharedResource` first, then each section's `<Section>Resource` by name (from `ISectionCatalog`, so Debug references no section for it); grand key total and per-language coverage up top; the body shows one set (`?set=`, default Shared, with its orphan keys), narrowed by a search (`?q=`); `?set=All` searches every set and lists nothing without a search; optionally only rows with missing translations (`?missing=true`) |
| `/Debug/Users` | GET | Board, Admin | All-users debug grid (`UsersDebugController`): flat paginated/sortable table of every user incl. tombstones, from `IUserService.GetAllRawUserInfosAsync` plus the consent, ticket and marketing reads; page size clamped 10-200, offsets past the end give an empty page |
| `/Debug/DataMigrations` | GET | Board, Admin | Every registered data migration, one tab per key: section, title, what it retires, pending count and every pending row |
| `/Debug/DataMigrations/Apply` | POST | Admin | Run one migration (`key`) for the acting admin; `data-confirm`, antiforgery, audited `DataMigrationApplied`; redirects back to that migration's tab |
| `/api/data-migrations` | GET | Anonymous | Data-migration progress JSON — keys, pending counts, done flags; never row data |
| `/Debug/Timings` | GET | Board, Admin | Operation timing table: per-operation call count, last/avg/min/max ms, total ms, last-called timestamp; ordered by total cost descending |
| `/Debug/Sections` | GET | Board, Admin | The DI-published section catalog: every discovered section with its tables, contracts, resx set, seams, dependencies, and which of guide page / agent doc key / issue queue it has |
| `/Debug/WidgetGallery` | GET | Board, Admin | Catalog of every reusable widget rendered against sample data and live keys |
| `/Debug/WidgetGallery/TableDemo/Approve` | POST | Admin | Toggles approval of a sample row in the gallery's table demo; held in memory, reset on restart |
| `/Debug/ScreenRules/{section?}` | GET | Admin | One section of `docs/design/screen-rules.md` per page (default the first; unknown section 404): each `look` rule's words with a do and a don't built from the real components, then every other rule with its tags |
| `/ColorPalette` | GET | Anonymous | Static design reference: colour tokens, controls, typography; a Normal / High contrast switch previews the page in high contrast without saving |

## Actors & Roles

| Actor | Capabilities |
|-------|--------------|
| Board | Reads every page; no POST |
| Admin | Full access to every page, including every POST |
| Anyone | `/Debug/DbVersion` (migration names and counts), `/api/data-migrations` (data-migration keys and counts) and `/ColorPalette` (static markup, no data) |
| All other roles | Nothing else - an authenticated user who is neither Board nor Admin gets `302 -> /Account/AccessDenied` on every admin-gated page (cookie authentication's `AccessDeniedPath`, app-wide) |

## Invariants

- Operation timing rows measure instrumented `TimeOperation` scopes and snapshot in-process aggregates since startup.

- Every page requires `PolicyNames.BoardOrAdmin` (class-level `[Authorize]` on every controller except `ColorPaletteController`, which is anonymous, and `ScreenRulesController`, which is `AdminOnly`) and every POST carries its own `PolicyNames.AdminOnly`, so Board sees everything and changes nothing; the forms hide behind `authorize-policy="AdminOnly"`. The deliberate anonymous surfaces: `/Debug/DbVersion`, which returns only migration names and counts, `/api/data-migrations`, which returns only data-migration keys, counts and done flags, and `/ColorPalette`, which renders static markup. `DataMigrationsTests` exercises the status response, migration execution and audit behavior.
- Sensitive configuration values never render in full on `/Debug/Configuration`: at most the first four characters, and values of four characters or fewer are fully masked. Pinned by `DebugControllerTests`.
- Debug owns no domain data; its in-memory telemetry is process-local and resets on restart/redeploy.
- New developer/diagnostics pages are added here (`/Debug/*`), never under `/Admin/*`.
- Debug pages do not mutate domain state themselves. The other POSTs reset in-memory statistics or toggle an in-memory table-demo approval. The one domain write reachable from here is `/Debug/DataMigrations/Apply`, and it runs the *owning* section's delegate — Debug never touches another section's data itself.
- Buffer reads (`/Debug/Logs`, `/Debug/HttpErrors`) clamp `count` to 1..1000.

## Negative Access Rules

- A user who is neither Board nor Admin cannot reach gated Debug pages: `302 -> /Account/AccessDenied`, pinned by `DebugPageRenderTests` (`Humans.Integration.Tests`, run after each merge to main and nightly, not on a PR).
- Data-migration Apply is Admin-only (Board reads the screen), antiforgery-protected, and audited.
- `/api/data-migrations` never returns row data — no user id, email or legacy value. Pinned by `DataMigrationsTests`.
- No type in the section may bind `IStringLocalizer<T>` for any `T` but `SharedResource`. Debug carries no resource set of its own - every string is English developer copy - and the one localizer it binds is the shared set read as *data* by `/Debug/Translations`. That page reads every section's set the same way, through the untyped `IStringLocalizerFactory` and the catalog's `SectionInfo.ResourceType`, never by referencing the section. Enforced by `DebugArchitectureTests`.

## Triggers

Telemetry collection is described below. The one write trigger is `/Debug/DataMigrations/Apply`; a retired handover also runs at start-up through `DatabaseMigrationHostedService` (see [Data migrations](#data-migrations)).

## Telemetry

Client demographics count successful HTML GET responses (2xx/3xx), not assets, JSON or failed form submissions. Shell's `ClientStatsMiddleware` feeds `IClientStatsTracker`; Debug reads its snapshots. User-agent classification supplies operating-system, browser, device and crawler labels. Device classes are Mobile, Desktop and Bot; crawler names have a separate breakdown.

The anonymous `/api/client-metrics` beacon records only screen width and height, with no user, IP or user-agent correlation. `client-metrics.js` uses `sendBeacon` and a sessionStorage guard. Accepted dimensions are 1..16384; resolution buckets have a soft cap of 200, with new values then grouped as Other. Concurrent first sightings may slightly exceed that cap. All telemetry resets on process restart; none is persisted.

`IHttpStatusTracker` passively observes ASP.NET Core's `http.server.request.duration` through a `MeterListener`, counting all response types by status code without resetting or interfering with the OpenTelemetry export.

The HTTP-error buffer retains the latest 1000 entries, newest first. URLs are capped at 200 UTF-16 units and user agents at 150, without splitting surrogate pairs. Lifetime per-code counts survive buffer eviction and support the page's status filters. Entries include time, code, method, URL, IP, authenticated user and classified client label; raw user-agent text is available as a tooltip. These request details are separate from the anonymous resolution tallies.

Aborted requests record as 499, except authenticated `/Profile/Picture` aborts caused by routine navigation. Status-code-page re-executions are skipped to avoid duplicates; exception-handler re-executions retain the original failing path. The rate limiter records 429s through its rejection callback before the middleware runs. Requests rejected by Kestrel before the pipeline do not reach this buffer, so its counts can differ from the status-code meter. These entries do not become Serilog warnings: bot floods must not evict real warnings from the log buffer.

## Data migrations

The single screen and status endpoint for every section's legacy → new copy, as `memory/process/no-data-backfills.md` requires (review every row → confirm → audit), so no section ever ships its own Temp backfill screen.

- **Seam:** a section implements `ISectionDataMigrations` (`Humans.Base.Interfaces`) and returns `DataMigration` records: a stable section-first `Key` (`<section>.<what-it-moves>`), `Section`, `Title`, `Retires` (what the retirement PR deletes), a `Status` delegate returning `DataMigrationStatus` (column headings plus **every** pending row — no sampling, no paging) and an `Apply` delegate taking the actor and returning rows written. The delegates resolve the owning section's own services from the request scope, so the copy stays inside the owner; Debug only calls the interface. Discovered like every other contribution seam.
- **Handovers:** a copy plain SQL can express is registered instead as a `Handover` (`ISectionHandovers`, `Humans.Base.Interfaces`): a pending query (its columns are the screen's columns), the statements (one transaction, each returning `action`, `subject_type`, `subject_id`, `description` per changed row), the audit `Actions` they return, the migrations it runs `After`, the drop it runs `Before`, and an optional `Reload` for the section's cache. While `Retired` is false it shows on this screen like any migration; Apply runs the statements and writes one audit entry per changed row with the admin as actor, then `DataMigrationApplied`. Once `Retired` it leaves the screen and start-up runs it on any deployment that has not, before its `Before` drop (`DatabaseMigrationHostedService`); a failure stops start-up on a fixed page, with the reason in the server log. Rules and reasons: [database-changes.md](../../../../docs/architecture/database-changes.md).
- **Host:** `DataMigrationService` (scoped, registered in `Section.Register`) collects the migrations, reads their status, and applies one by key — then writes `DebugAuditActions.DataMigrationApplied` (entity type `DataMigration`, description naming key, section and rows written, the acting admin as actor). An unknown key writes and audits nothing (404 on the screen).
- **Ordering:** the screen controller and status endpoint each order reports by ordinal section, then key. Status collection does not impose presentation ordering.
- Migration Apply resolves the signed-in account before invoking an owner delegate and records the surviving account as actor after a merge. Missing accounts receive 401.
- **Screen:** `/Debug/DataMigrations` (`DataMigrationsController`, `BoardOrAdmin` to read, `AdminOnly` to apply, linked from the Debug admin group) shows each migration with its pending rows and an **Apply (N)** button (`data-confirm`, `[ValidateAntiForgeryToken]`). Every migration is idempotent: a second apply finds nothing pending, and a done migration shows a Done badge instead of the button.
- **Endpoint:** `GET /api/data-migrations` (`Section`'s `ISectionEndpoints`, `AllowAnonymous`) returns `{ "version": "...", "migrations": [ { "key": "...", "pending": 0, "done": true } ] }` — the `version` is `/api/version`'s. A development session polls production's endpoint to learn when a migration is done; that reading is the approval for its retirement and drop PRs (`memory/architecture/destructive-drops-need-approval.md`).
- **Why the counts are safe to publish:** they are membership-shaped aggregates (how many profiles still hold a legacy value) with no row data — no id, name, address or value — and say nothing about any one member. Row data stays behind `BoardOrAdmin` on the screen.
- **Lifecycle:** a move PR adds the copy (a handover when plain SQL can express it, else a code migration); QA and production operators apply it from the screen; once production reports `done`, a retirement PR deletes the fallback and obsolete fields and marks a handover `Retired` (its registration stays, for other deployments); then a drop PR removes the legacy columns, and the handover names that migration as its `Before`. A code migration is not retired, and nothing it reads is dropped, until start-up can run code migrations and a checkpoint has passed ([database-changes.md](../../../../docs/architecture/database-changes.md)). Live registrations come from each section’s `ISectionDataMigrations` and `ISectionHandovers` contributions.

## Screen rules guide

- `/Debug/ScreenRules` reads `docs/design/screen-rules.md`, embedded in the assembly at build time (the Dockerfile copies the file in), so the page shows the file's own words and cannot drift from it. `ScreenRulesFile` parses it: a section is a `## ` heading holding `- R<n>. ` lines; a rule runs on over indented lines; its tags are the backticked words ending it.
- A `look` rule's example is a view at `Views/ScreenRules/Examples/_R<n>.cshtml`, rendered twice (do, then don't) from one `RuleExampleSide`; the don't sets a one-line `Why`. The view's presence is what puts the rule's example on the page. A look rule an example cannot honestly show has a reason in `ScreenRulesGuide.NotShown` instead.
- Every `look` rule has an example or a reason, and the guide names only look rules the file has: `ScreenRulesGuideTests`.
- The don'ts break the rules on purpose, and only inside `Views/ScreenRules/`, the folder markup checks exempt. The examples are `inert` and show made-up content only.

## Cross-Section Dependencies

Debug consumes in-memory telemetry trackers (`IClientStatsTracker`, `IHttpStatusTracker`, query/cache statistics), the configuration registry, `IAdminDatabaseDiagnosticsService` for migration status, `/Debug/Database` server/table/index info, and `ISectionCatalog` (`Humans.Base.Interfaces`, published by Shell at startup) to render `/Debug/Sections`. That page names no section: everything on it arrives through the catalog.

`/Debug/DataMigrations` and `/api/data-migrations` compose every section's `ISectionDataMigrations` and `ISectionHandovers` contributions and audit through `IAuditLogService`; they name no section.

The all-users grid reads `IUserService.GetAllRawUserInfosAsync` and the `UserInfo` projection, plus Consent's `IConsentService.GetConsentReviewsAsync` for its consent column and Tickets' `ITicketService.GetAllParticipationsAsync` for its has-a-ticket column (any event), and Email's `ICommunicationPreferenceService.GetPreferencesForCategoryAsync(Marketing)` for its Marketing column.

The dashboard card reads other sections through their contracts: `IUserService`, `ITicketService` (the membership card's ticket bit), `ICommunicationPreferenceService` (Email; its marketing bit and the users debug page's opt-out column) and `IShiftView`. The widget gallery reads no section at all: it catalogs Base and Shell widgets itself, and every section-owned widget arrives through the `ChromeSlots.WidgetGallery` chrome slot, contributed by the owning section's `Section` (`ISectionChrome`). `MemberTermStatus` (Governance) and `NotificationBell` (Notifications) get no gallery card at all — they already render on the page through the member-dashboard and header-right chrome-slot demos, and a `WidgetGallery` contribution would only duplicate them.

- **Audit actions:** declared on `DebugAuditActions` (`src/Sections/Humans.Debug/DebugAuditActions.cs`), one `AuditActionDefinition` each, written through `IAuditLogService`: `DataMigrationApplied`.

## Architecture

**Owning services:** `DataMigrationService` (scoped; hosts the data migrations, owns no data). The diagnostics controllers project singleton snapshots into view models. One static calculator (`UserSetMembershipCalculator`) backs the dashboard card. `LogsTool` (`Mcp/`) is the MCP `logs` tool over the same `InMemoryLogSink` as `/Debug/Logs`.
**Owned tables:** None.

- All controllers are `internal sealed` in `Humans.Debug.Controllers`, routed by Shell's `SectionControllerFeatureProvider`. `DebugController` consumes telemetry trackers, configuration metadata, query/cache counters, and admin database diagnostics, all of them Base singletons registered by their owners.
- `Section.Register` adds `DataMigrationService`, the `DebugAuditActions` audit-action contributor and the MCP `LogsTool`; `ISection` is also what puts the assembly in the discovered-sections log. `Contracts/` holds only a README - nothing outside the section names a Debug type (the data-migration seam lives in Base).
- `Section`'s `ISectionEndpoints` maps `/api/data-migrations` beside the Shell's `/api/version`.
- `Section`'s seams contribute: `ISectionAdminNav` supplies the Debug sidebar group (diagnostics plus the design references), merged into the Shell nav by `AdminNavComposition`; `ISectionChrome` contributes the `UserSetMembershipCard` view component to the admin dashboard's chrome slot.
- `/Debug/WidgetGallery` itself is a chrome-slot *consumer*: Base-hosted widgets render through `<vc:chrome-slot>`, `<vc:admin-section-name>`, `<vc:section-nav>`, `<vc:things-to-do>` and `<vc:user-parts>`, and every section's own gallery samples render through one `<vc:chrome-slot name="@ChromeSlots.WidgetGallery">` call, fed by their `ISectionChrome` contributions (`UsersGalleryViewComponent`, `ShiftsGalleryViewComponent`, `TeamsGalleryViewComponent`, and so on) — the page holds no per-section state, names no section, and Debug references no section for it. Cards arrive grouped by contributing section; the page imposes no order of its own.
- The section references `Humans.Base` despite owning no tables: it names `QueryStatistics` (`Humans.Base.Data`) and the host-local `InMemoryLogSink` (`Humans.Base.Logging`; Shell configures it from `Program.cs`, and Backdoor's `BackdoorLogsController` reads the same DI instance at `/api/backdoor/logs`). Cache-entry counts come from `ICacheStatsProvider.GetActiveEntryCounts()`; Debug never names `TrackingMemoryCache`.
- `TranslationsGalleryModelBuilder` lives in Base (`src/Humans.Base/Models/TranslationsGalleryViewModel.cs`): it enumerates `SharedResource` and `CultureCatalog`, and `SharedResourceParityTests` asserts translation parity through it. `FormatGalleryModelBuilder` lives here - its only consumer is `/Debug/FormatGallery`. Its language comparison scopes both formatting and UI cultures for each example, restoring the caller’s cultures afterward.
- **Decorator decision - no caching decorator.** Owns no data; the trackers are already in-memory singletons.
- **Cross-domain navs:** N/A - owns no entities.
