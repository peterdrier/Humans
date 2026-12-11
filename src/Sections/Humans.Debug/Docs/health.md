# Debug — Target Shape

Derived fresh each section-doctor run, before any scan. History rows at the bottom.

## 1. What the section does

The operator's window onto the running process. Board and Admin open it to answer "what is the
app doing right now, and is it healthy?": what has been logged since the last restart, which
requests failed and for whom, what browsers and screens visitors bring, how the database and the
caches are being hit, how long named operations take, which configuration values are set, what
the database server looks like, and which sections the app was composed from. Nearly all of it
is read from memory and vanishes on the next deploy. Admin can zero the query and cache tallies.
An agent signed in through the MCP server can read the same warning and error buffer, grouped.

It is also where a legacy-to-new data copy is run: every section's registered data migration
shows its pending rows here, an admin applies it, and an anonymous endpoint lets another
deployment's tooling see when each copy is done.

A second, unrelated job shares the roof: the design reference. Every colour token, control and
typographic style; a catalogue of every reusable widget rendered against sample data; the date
formatters side by side in two cultures; and every resource set's translation coverage. The
admin dashboard also borrows one card from here: how the member base overlaps across profile,
ticket, shift and marketing opt-in. A row-by-row view of the user cache rounds it out.

## 2. The shapes

| Question shape | Asked by | Answered by |
|---|---|---|
| "Show me the recent buffer of X" (log events, error responses) | operator, reading | `DebugController.Logs` / `DebugController.HttpErrors`, count-clamped, newest first, lifetime counts on top; the MCP `logs` tool (`LogsTool.List`) groups the same log buffer by template |
| "Show me the tally since restart of X" (queries, cache hits, client mix, status codes, timings) | operator, reading | `DebugController.DbStats` / `CacheStats` / `ClientStats` / `Timings`: snapshot projected into rows |
| "Reset that tally" | admin, acting | `DebugController.ResetDbStats` / `ResetCacheStats` |
| "What is configured, without showing me secrets?" | operator, reading | `DebugController.Configuration` |
| "What does the database server look like?" | operator, reading; deployment tooling, anonymous | `DebugController.Database`; `DebugController.DbVersion` (JSON, migration names and counts) |
| "What was the app composed from?" | operator, reading | `DebugController.Sections`, the DI-published catalog rendered as-is |
| "Which legacy copies are still pending, and run one" | operator reading, admin acting; other deployments, anonymous | `DataMigrationsController.Index` / `Apply` over `DataMigrationService`; `/api/data-migrations` (`Section.WriteStatusAsync`) |
| "What does the design system contain?" | designer, developer | `ColorPaletteController.Index` (anonymous), `WidgetGalleryController.Index`, `ScreenRulesController.Index` (admin only), `DebugController.FormatGallery`, `DebugController.Translations` |
| "What does the user cache hold, row by row?" | operator, reading | `UsersDebugController.Index` |
| "How does the member base overlap?" | the admin dashboard, through a chrome slot | `UserSetMembershipCardViewComponent` over `UserSetMembershipCalculator` |

Vocabulary: none crosses the boundary. Every type here is `internal` except `Section`.

## 3. Structure

- **Controllers by audience**, all `internal sealed`, routed by Shell's feature provider:
  `DebugController` (diagnostics and the two reflection galleries), `DataMigrationsController`,
  `UsersDebugController`, `WidgetGalleryController`, `ScreenRulesController` and `ColorPaletteController`.
- **View models per page**, built in the controller from Base singletons' snapshots. No service
  layer for the read-outs: there is no rule to enforce, only projection.
- **One service, `DataMigrationService`**, because applying a migration is a sequence (find by
  key, run the owner's delegate, audit) that a test must pin. Scoped, since each delegate
  resolves the request's own services.
- **One MCP tool, `LogsTool`**, the grouped read of the log buffer.
- **The screen rules guide**: `ScreenRulesFile` parses the embedded rules file, `ScreenRulesGuide`
  finds the example views and holds the not-shown reasons; the examples are views, one per rule.
- **One static calculator** (`UserSetMembershipCalculator`) and its view component: the
  dashboard card's mask maths is the one piece of read-side logic worth a unit test.
- **Contribution seams on `Section`**: admin nav, the dashboard chrome card, the
  `/api/data-migrations` endpoint, the access-matrix rows, the audit action set.
- **Docs**: the invariant doc, the authorization table, and one feature spec per telemetry
  screen with non-obvious capture rules (client stats, HTTP errors).

## 4. Invariants

- **Board and Admin read; only Admin acts.** Every controller but the colour palette and the
  screen rules guide (Admin only, `ScreenRulesController.cs#ScreenRulesController`) carries a
  class-level Board-or-Admin policy (`DebugController.cs#DebugController`,
  `DataMigrationsController.cs#DataMigrationsController`,
  `UsersDebugController.cs#UsersDebugController`,
  `WidgetGalleryController.cs#WidgetGalleryController`, `LogsTool.cs#LogsTool`) and every POST
  adds Admin-only (`DebugController.ResetDbStats`, `DebugController.ResetCacheStats`,
  `DataMigrationsController.Apply`, `WidgetGalleryController.ApproveTableDemoRow`).
- **Anonymous surfaces return no row data**: `DebugController.DbVersion` returns migration names
  and counts, `Section.WriteStatusAsync` returns keys, pending counts and done flags, and
  `ColorPaletteController.Index` renders static markup.
- **Sensitive configuration values never render in full**: at most the first four characters,
  and values of four characters or fewer are fully masked (`DebugController.Configuration`).
- **Buffer reads are clamped**: `count` to 1..1000 on `DebugController.Logs` and
  `DebugController.HttpErrors`; the MCP tool's `limit` to 1..50 with message text cut at 300
  characters (`LogsTool.List`).
- **Applying a data migration runs only the owner's delegate and audits it**; an unknown key
  writes and audits nothing (`DataMigrationService.ApplyAsync`). A retired handover is gone from
  the screen and the endpoint (`DataMigrationService.All`).
- **The only domain write reachable from here is a data migration's Apply.** Every other POST
  changes in-memory state only (`DebugController.ResetDbStats`, `DebugController.ResetCacheStats`,
  `WidgetGalleryController.ApproveTableDemoRow`).
- **The only localizer the section binds is the shared set**, read as data by the translations
  page; every string here is English operator copy
  (`DebugArchitectureTests.Localizers_BindOnlySharedResource`).
- **The all-users grid clamps page size to 10..200**, and a page past the end is empty, never a
  wrap (`UsersDebugController.Index`).
- **The dashboard card renders nothing when there are no users**
  (`UserSetMembershipCardViewComponent.InvokeAsync`).

## 5. Seams

None.

## 6. Deliberately not done

- **No service layer for the read-outs, no `IApplicationService`.** Each action projects a
  singleton's snapshot; a service would be a pass-through.
- **No caching decorator.** The sources are already in-memory singletons.
- **No persistence for any tally.** Since-deploy is the accepted window for a debug aid
  (client-stats.md, http-errors.md).
- **No resx.** Operator pages are exempt from localization, and the translations page reads
  every set as data.
- **No `Humans.Debug.Contracts` project.** Nothing outside the section names a Debug type; what
  Debug contributes goes through Base seams.
- **No `/Debug/Admin/*` split.** The section has no member pages, so the `/<Section>/Admin/*`
  convention has nothing to disambiguate.
- **No section named for the widget gallery.** Each section's own gallery cards arrive through
  the `ChromeSlots.WidgetGallery` slot, so the page holds no per-section state.

## Load-bearing weirdness

- **`ColorPaletteController` is `[AllowAnonymous]`** on purpose: a static design reference,
  reachable without a session, linked from the admin sidebar's Debug group.
- **`DbVersion` and `/api/data-migrations` are anonymous** because deployment tooling and other
  deployments poll them; they publish counts, never rows.
- **`DataMigrationService` is scoped, not singleton**: each migration's delegates resolve the
  owning section's services from the request scope, so the copy stays inside its owner.
- **The table demo's approvals are a static dictionary** shared by every viewer and reset on
  restart; it exists only to demo the act-in-place row action.
- **The status-code tally and the error buffer disagree slightly by design**: Kestrel-rejected
  requests never reach the middleware, so `/Debug/HttpErrors` can run below the
  `/Debug/ClientStats` meter count.

## History

| Run | Date | Headline | PR |
|---|---|---|---|
| 1 | 2026-09-06 | First doctor pass — the code is close to target; the docs are not: the invariant doc knows only one of the section's controllers, the contracts README credits a nav tree the section replaced, and comments across the section name projects (`Humans.Infrastructure`, `Humans.UI`) that no longer exist | peterdrier/Humans#1598 |
| 2 | 2026-12-11 | The code was near target and the docs were not: the users grid showed one field twice under a false subtitle, the access matrix kept the jobs page that moved to Cron, and the invariant, authorization and contracts docs described an older section | peterdrier/Humans#3038 |
