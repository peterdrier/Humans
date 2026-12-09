# Data migrations that reach every deployment: design

**Status: direction chosen by Peter on 29 Nov 2026, nothing built, open for review.** Worked out by Peter and Claude on 28 and 29 Nov 2026. How we handle database changes today, and why, is in [`docs/architecture/database-changes.md`](../../architecture/database-changes.md).

Words used here:

- **Section**: one part of the app that owns its own tables and its own list of migrations (its **chain**).
- **Data migration**: code that copies or fixes rows, shown on `/Debug/DataMigrations` for an admin to review and apply. Not an EF migration.
- **Drop**: an EF migration that removes a column, a table or rows.
- **Flatten**: replacing every section's chain with one fresh baseline migration.
- **Other deployment**: anyone running this code on their own database.

## Problem

Other groups now run Humans in production. They deploy whatever commit of main they pulled, with no releases and no version numbers.

When we move data from an old place to a new one, we do it in three PRs:

1. **Move PR.** Adds the new column or table and registers a data migration (`ISectionDataMigrations`). The page `/Debug/DataMigrations` lists every pending row and an admin presses Apply.
2. **Retirement PR.** Once production reports done, deletes the copy code and the fallback that still read the old place.
3. **Drop PR.** Drops the old column or table. This runs by itself at start-up, on every deployment.

"Production reports done" proves something about our database only. On any other deployment where nobody pressed Apply:

- after the retirement PR, the data still sits in the old place but no code reads or copies it, so members see it as gone;
- after the drop PR, the column is dropped at start-up and the data is lost. The only way back is the pre-change snapshot, which is taken only in Production and Staging mode and sits on the same server.

About a dozen migrations went through all three steps between 22 October and 21 November 2026. Nine are registered now and are next.

Two more facts shape the design:

- Each section has its own migration chain. Start-up runs one section's whole chain, then the next section's, in name order. A move from section A to section B needs "add in B, copy, drop in A", and nothing today ties B's chain to A's.
- The chains keep growing, so we flatten them now and then (last on 9 August 2026; the next may be a year away). A flatten replaces each chain with one new baseline.

## What we want

- We keep our flow. Peter presses the button and sees every row first.
- On every other deployment the same copy happens by itself, in the right order, with nobody pressing anything.
- A deployment can update across hundreds of PRs in one go. No "deploy X before you may deploy Y", with one exception: a flatten, about once a year, announced ahead.
- One copy of the logic. What other deployments run is what we ran on our own data.

## The design in short

There are three kinds of change.

| Kind | Us | Every other deployment | When it can be retired |
|---|---|---|---|
| Plain drop, nothing worth keeping | as today | as today | any time |
| **SQL copy**: a copy that SQL can express | button runs the SQL early | the same SQL runs at start-up, after the add and before the drop | any time |
| **Code migration**: needs the app's own code | button | runs by itself right after the chains, before the app takes requests | only at a checkpoint |

A **checkpoint** is a tagged commit that every existing database has to start on once before going further. A flatten is a checkpoint. It is the only forced stop. Peter, 29 Nov 2026: the next flatten may be a year away, so code migrations and what they read stay that long.

## SQL copies

### Registering one

The move PR registers the copy in the section that owns the new place, with:

- its key, as today (`camps.registration-info-from-city-planning`);
- a query that lists the pending rows, for the page;
- the copy statements, in order. They take no parameters: time and new ids come from the database. They must change nothing for rows already moved. Each returns one row per change with the columns an audit entry needs (`action`, `subject_type`, `subject_id`, `description`), and the registration lists the audit actions they may return;
- a hook that runs after a button press, in which the section reloads its own cached data. The statements do not go through the section's services, and there is no shared way to reload a section's cache.

The page works as today: it shows the pending rows and an Apply button. Apply runs all of the copy's statements inside one Postgres transaction, writes one audit entry per returned row with the admin as actor, and calls the hook.

### Retiring one

The retirement PR deletes the fallback read, as today, and marks the registration as retired, which takes it off the page. The registration stays, and from then on start-up runs the statements by itself. No extra migration is generated for this (Peter, 29 Nov 2026: an empty migration per copy would double the migration files).

The registration says two things about order:

- **After.** For each section the statements read or write, the migration that must be applied first, named by section and migration id (`Teams`, `20261120101500_...`). Without this a new install fails: Governance runs before Teams by name, so a Governance copy would read a `teams` table that does not exist yet.
- **Before.** The drop of the old place, added by the drop PR. A drop here means anything that removes what the copy reads: a dropped column, a dropped table, or deleted rows (EF generates a row delete when seed rows are removed from the model). Several copies can name the same drop; the drop waits until every one of them has run.

How start-up uses them:

- Repeat until every section finishes:
  1. Advance sections in name order, as today. A section pauses just before any pending drop named by a retired copy that has not run yet.
  2. Run every retired copy whose "after" migrations are all applied and whose "before" drop is not yet recorded in history (in deterministic key order, or after another copy if declared). Each copy runs all of its statements inside one Postgres transaction.
  3. Any drop whose copies have all run is now unblocked for the next pass.
- If a full pass makes no progress, start-up halts on the diagnostic page below naming the stuck migrations and copies.
- A copy whose drop is already recorded in the old section's history is skipped for good. That history is the record; there is no extra table.
- Every copy runs its pending query first, with or without a drop. If zero rows are pending it does nothing (no write, no snapshot). If rows are pending, start-up takes the pre-change snapshot first (if not already taken this boot, recording pending copy keys in the snapshot's `.migrations` frontier so a failing retry carries the rollback snapshot forward) and then runs the copy in one transaction. That keeps retirement PRs protected by a snapshot before their drop PR ships, and keeps steady-state restarts read-only.

On our deployments the statements return no rows, because the button already did the work. If they do return rows on a database we believed was done, that is logged as a warning.

Because a copy runs against the tables as they are once its "after" migrations have run (and before its paused "before" drop), a later PR that reshapes a table a copy reads or writes updates the statements and bumps that section's "after" migration id in the same PR. An architecture test in `Humans.Web.Tests` enforces this against the tables each registration's SQL names (`SqlCopyRegistrationTests`, built):

- every "after" / "before" migration id must exist;
- any migration with `DropTable`, `DropColumn`, `RenameTable`, `RenameColumn`, `AlterColumn`, `DeleteData`, `UpdateData` or `CreateTable` targeting a declared table (and not at or before the copy's "after" in that section) fails the build unless it is listed in "before" or the copy is updated with it.

`dotnet ef database update` would apply a drop without its copy. The adopter guide says updates happen by starting the app, never by that command. Because `build.yml`'s `verify-migrations-apply` and `SectionMigrationRunnerTests` run each context against its own isolated empty database (and `dotnet ef` skips copies), `Humans.Integration.Tests` also runs the full multi-section start-up against one shared empty Postgres database on every code PR.

**The open technical risk.** Today the runner tells EF "apply everything". Pausing means "apply up to here", and when EF is given a stopping point it undoes every applied migration above that point. On a database that already applied a later migration (a drop merged late, with an older id), that would run other migrations backwards. So the runner needs its own way to apply one migration at a time that never undoes anything. This is built and proven first, before anything else in the plan, covering EF Core 10 / Npgsql's real internals — finalizing `migration.TargetModel` with `IModelRuntimeInitializer`, keeping `MigrationCommand.TransactionSuppressed` DDL outside transactions while wrapping all other commands plus the `__EFMigrationsHistory` insert in one transaction, holding `IHistoryRepository.AcquireDatabaseLockAsync()` across rolling-deploy overlap, and calling `ReloadTypes()` when types or extensions change — with the test "a late-merged drop below an applied migration undoes nothing". Built and proven on 29 Nov 2026: `SectionMigrationRunner.ApplyAsync`, tested by `SectionMigrationRunnerStopTests`, which fails when EF's own stopping point is used instead.

### Audit

Rows returned by a copy that ran at start-up are written to the audit log right after that copy's transaction commits, with the job named as actor.

Because `AuditLogRepository` writes through `AuditLogDbContext` (compiled against `HEAD`'s schema) and opts out of ambient transactions, `Audit` must reach `HEAD` before any copy runs. Drops on `Audit` tables therefore wait for a checkpoint rather than pausing `Audit`'s chain before a copy — otherwise `Audit` paused at a drop followed by a later `Audit` migration would deadlock every copy trying to write audit rows.

### When the statement fails

Start-up stops there, before the drop, and the copy's transaction rolls back cleanly. Peter, 29 Nov 2026: if going on would break somebody's data, stopping is right. The pre-change snapshot has already been taken (either because a migration was pending or because a no-drop copy had pending rows), and its `.unfinished` marker stays in place. The deployment needs a fix from us.

Instead of letting the full app continue booting (which would warm caches against unmigrated tables, start Hangfire jobs, and mark the snapshot complete), `DatabaseMigrationHostedService` throws a dedicated `StartupHaltException`. `Program.cs` catches it and starts a minimal standalone fallback host — no DbContexts, no caches, no Hangfire — that logs the cause at `Critical` and returns HTTP `503` on `/health/ready` and all app routes with one fixed page; what stopped and which step is only in the log (Peter, 6 Dec 2026: the page is public). On `/health/live` (the container `HEALTHCHECK`):

- **A failing SQL copy or code migration, or any failure after the database has changed:** returns `200`, so orchestrators like Coolify stop the old container and swap traffic to the `503` halt page instead of leaving the old app running against a half-migrated database.
- **Skipped checkpoint (database untouched):** returns `503`, so Coolify aborts the bad deploy and keeps the untouched older version online (with the required checkpoint tag in the deploy logs), while plain Docker Compose shows the `503` halt page.

The adopter guide tells other deployments to update a QA copy of their database first; that is their test.

## Code migrations

Some migrations make decisions that only the app's code makes. `users.legacy-identity-emails` is the example: for each old address it validates it, matches it with our address rules, refuses an address another account has verified and leaves it for a person, refuses for an erased account, and keeps exactly one primary address. Writing that again in SQL would be a second set of email rules.

This kind needs the app's services, which a migration step does not have, so it cannot sit inside a chain. For these:

- The copy code, its fallback and the old column all stay until the next checkpoint. Peter accepted this on 28 Nov 2026: keeping the copy around is the point.
- On our deployments the button works as today.
- On other deployments they run by themselves at start-up, through the same code as the button. This is a setting in the settings module: on by default, off on QA and production (and off in `Testing` / `WebApplicationFactory` hosts, like `Hangfire:ServerEnabled`, so test databases are never mutated mid-assertion). Because the default is on, the setting ships one promotion before the code that obeys it, so Peter can turn it off on QA and production first. The audit entry names the job as actor. They run once per start, right after the chains finish and before the app takes requests. Nothing retries them in the background. Peter, 29 Nov 2026: this is a chain, each step has to work every time; a failure halts start-up on the same diagnostic page as a failing SQL copy, and the next start tries again. Rows a migration leaves for a person are not a failure.
- The snapshot covers them too. When a start has no pending EF migration but a code migration has `PendingRows`, start-up takes the pre-change snapshot first, recording `code:<key>` in the snapshot's `.migrations` file, the same as for a SQL copy with no drop. The snapshot is marked complete (`MarkMigrationsComplete`) only after the code migrations have finished, not after the chains as today, so a failing code migration leaves it as the rollback point.
- `DataMigration.Apply` takes the acting admin today. It has to accept a run with no person behind it, and so do the service methods under it that take an actor (for the emails migration, `AdminMarkVerifiedAsync`). This is a change to public surface in Base.
- `DataMigrationStatus` splits actionable `PendingRows` from `BlockedRows` (rows the migration decided to leave for a person, such as duplicate legacy emails). A code migration counts as finished for a checkpoint when `PendingRows` is empty, even if `BlockedRows` is not. Passing a checkpoint with `BlockedRows` still unresolved means dropping the legacy column afterwards permanently discards those rows; `/Debug/DataMigrations` surfaces them clearly so an admin can resolve them before upgrading past a checkpoint.

Nothing a code migration reads may be dropped before a checkpoint.

### Which kind each current migration is

Read from the code on 29 Nov 2026. The final call is made when each one is converted.

| Migration | Kind | Note |
|---|---|---|
| `camps.registration-info-from-city-planning` | SQL copy | reads City Planning's and Settings' tables, both later by name, so it waits for them; distinguishes `NULL` (fallback) from `''` (explicitly cleared) and skips blank sources |
| `auth.role-renames` | SQL copy | one update with a fixed list of old and new names |
| `teams.retire-governance-bodies` | SQL copy | two updates in one transaction; one audit row per member |
| `users.leftover-merge-requests` | SQL copy | deletes each pending `user_emails` row (`PendingEmailId`) and marks the merge request rejected in one transaction; `ResolvedByUserId` stays `NULL` |
| `governance.body-links-from-teams` | SQL copy | reads Teams' and Google's tables, writes two Governance tables |
| `auth.end-retired-roles` | code migration | ends the roles "no section declares", a list the running app computes. SQL only if we freeze the list of retired names in the statement |
| `teams.remove-governance-body-roles` | SQL copy | two deletes, one audit row per holder and per role. The code version also re-synced the Coordinators team for holders of a management role; that sync only counts teams that are not system teams, so there was nothing for it to do here |
| `budget.audit-log-to-audit` | code migration | which rows are pending depends on the clock and the audit retention setting, and it writes Audit's table through Audit's service |
| `users.legacy-identity-emails` | code migration | see above |

One more copy sits outside the page: the Google sync history copy (`IGoogleSyncHistoryMigrationService`), which reads six `audit_log_entries` columns that are to be dropped. Peter, 29 Nov 2026: those six columns can be dropped ahead of this design, since the one other deployment does not use Google. If they are still there when this is built, the `Audit` rule above applies and the drop waits for a checkpoint.

The five SQL copies were written as code and several are already done on production. Their SQL versions will be new and will not have run on our real data. Each gets a test against a database seeded with old-shape rows, and a run on a preview database, before it is retired. From then on every new copy is SQL from its first day, and the button is its first real run.

## First case: the governance bodies (PR #2775)

PR #2775 is the retirement PR for two migrations, and the PR after it deletes the three team rows. It is the hole described under "Problem", about to happen:

- `governance.body-links-from-teams` copies each body's Google group address (from `teams`) and its Google files (from `google_resources`) into `governance_body_links` and `governance_body_files`.
- `teams.retire-governance-bodies` deactivates the Board, Asociados and Colaboradores teams and ends their memberships.
- Next PR: an EF-generated migration deletes the three seed rows from `teams`.

On a deployment where nobody pressed Apply, #2775 as it stands leaves the three bodies in Governance with no Google group and no files, and leaves the three teams active with their members. The next PR then deletes the team rows, and the group address that lived on them is gone (and `ON DELETE CASCADE` deletes active memberships with no audit trail).

Under this design the same work becomes:

1. The migrations are converted to SQL copies while still on the page (built: all three, including `teams.remove-governance-body-roles`). Production already reports them done, so the button shows nothing pending for us.
2. #2775 becomes the first retirement the new way: the page entries and fallback code go, the two registrations stay. The links copy runs after the Teams and Google migrations that created what it reads.
3. The row-delete migration in Teams is named as "before" on **both** `governance.body-links-from-teams` and `teams.retire-governance-bodies`, so both run before the rows are deleted and both are skipped for good once the delete is in Teams' history.

A deployment that pulls all of it in one go then runs: Google's and Governance's chains; Teams up to the row delete, where it pauses; the links copy and the deactivation; the row delete. This is the first test of the start-up changes, including a new install, where the seeded teams have no Google links and the copy writes three empty rows.

#2775 merged first (2026-12-02), with the two migrations deleted outright. The start-up build brings them back as SQL copies already marked `Retired`; `teams.remove-governance-body-roles` stays on the page.

## Checkpoints and flattening

- A checkpoint is a tag on the production repository. There is no date for the first one; it comes with the next flatten.
- Each checkpoint is also published as a GitHub release on the production repository, named as a checkpoint, saying: every existing database has to start on this version once before going past it. That is where people running their own deployment see it. Making the tag and the release is a step in the promotion skill. Commit ids from the fork do not survive promotion, so it has to be a tag.
- At a checkpoint we may: flatten the chains, delete copy registrations whose drops are done, and retire code migrations.
- The tagged commit writes one "checkpoint passed" stamp with that exact tag name into the database as soon as its chains have finished and every code migration reports zero actionable `PendingRows`. That check runs both after start-up and after every manual Apply on `/Debug/DataMigrations` (so QA and production, where auto-run is off, earn the stamp without an extra restart). `/Debug/DataMigrations` and `/api/data-migrations` show whether the current checkpoint stamp is written. The stamp is one row in the platform's part of the database (`SystemDbContext`); adding it there is Peter's call.
- The first commit after a checkpoint runs the checkpoint check at the very start of `DatabaseMigrationHostedService.StartingAsync` — **before** `PreMigrationSnapshot` (so a refused jump never creates an `.unfinished` dump) and before any history table or legacy sentinel check:
  - **New install:** no `__EFMigrationsHistory_*` tables and no known section tables in the `public` schema (never "no tables in the database" — Hangfire creates its `hangfire.*` schema in `Program.cs` before `StartingAsync` runs). Gets the new baselines.
  - **Has this checkpoint's exact stamp (`stamp == RequiredCheckpointTag`):** in **one Postgres transaction**, records this checkpoint's new baseline id as applied for every section that already has prior history rows or whose table exists (skipping sections absent on this database, such as `DevelopmentDbContext` in Production or a brand-new section added at or after the flatten). The stamp row stays in place so an interrupted attempt is idempotent on retry.
  - **Already on this checkpoint's new baselines (without a matching stamp):** every existing section already carries this checkpoint's exact baseline id — or a fresh install stopped halfway with zero pre-flatten history rows. Carries on.
  - **Anything else:** halts on the diagnostic page naming the exact checkpoint tag and GitHub release to deploy first. On the tagged commit itself, `/Debug/DataMigrations` and the log name the code migrations that are not finished yet.
- Without that check a flattened chain does not fail. Today's runner records the first migration as applied whenever a section's history is empty and its first table exists, so an old database would be marked as up to date over an old shape, silently. The check has to come before that.
- `docs/upgrade-checkpoints.md` is the log: one line per checkpoint with its tag, date and what to do. The next planned checkpoint is announced there ahead of time. `docs/adopting-humans.md` gets an "Updating" part that points to it, says to back up first, and says that rolling back means restoring the snapshot.

Notes for the flatten itself:

- The check decides for all sections before changing any, and records the new baselines atomically in one transaction.
- The Audit and Consent baselines carry hand-written trigger SQL that a regenerated baseline would lose. It has to be carried over.
- Retire the pre-August-2026 sentinel-table fallback in `SectionMigrationRunner` (or update every renamed sentinel such as `system_settings`, `audit_log` and `role_assignments`), since those old table names no longer exist on flattened baselines.
- A fork with its own extra migrations cannot pass the check. The guide says so before the first flatten.
- A section that a copy reads from is not deleted before the next checkpoint, or the copy fails when the chain is replayed.

## What happens in each case

- **New install.** Each copy waits for the tables it reads, then runs on empty or freshly seeded tables. The seeded governance teams mean a few steps do real work on a new database; that is expected.
- **Updates now and then.** A SQL copy runs at the start after its retirement was pulled. Until then the fallback reads the old place. Code migrations run at any start, after the chains.
- **Updates across hundreds of PRs at once.** Every add, copy and drop runs in order in one start. Code migrations run after the chains.
- **Jumps over a checkpoint.** Stopped before any change (and before taking a snapshot), serving the diagnostic page naming the tag.
- **Us.** Button first, setting off, drop approvals unchanged (`destructive-drops-need-approval`). The start-up run later changes nothing.
- **Rows that became pending again after we pressed.** The start-up run moves them, and logs a warning.
- **Rollback.** Restore the snapshot. Never across a checkpoint.

## Rules this changes

Peter's answers of 29 Nov 2026 are noted. The atoms are updated in the PRs that build the matching part.

- `no-data-backfills`: **allowed.** This is the exception: data changes run with nobody watching on other deployments. On ours the review and confirm page still comes first, so for us the automatic run should never do anything.
- "Never touch another section's tables": **allowed for copies.** A copy moves data from one section's table to another's, so it has to touch both. Peter: these exist only for migrations and stand outside the other rules. The hard rules file is his to edit if he wants it written there.
- `no-startup-guards`: **allowed** where going on would break data: a failing SQL copy or code migration, and a database that skipped a checkpoint. Both halt before caches or Hangfire start and show the diagnostic page.
- `no-hand-edited-migrations`: untouched. No migration file is written or edited for a copy.
- The agent hook `.claude/block-data-migration-hook.sh` only looks at migration files, so it would not see copy statements. It is widened (built) to block raw-SQL DML (`ExecuteSql*`/`SqlQuery*` carrying `UPDATE`/`INSERT`/`DELETE`) outside repositories and the SQL-copy registration path.
- `removed-section-migrations`: a section a copy reads from waits for a checkpoint.

## Plan

One branch, one PR, one commit per phase.

1. **Start-up.** Proven first: applying one migration at a time without ever undoing one (including model finalization, `TransactionSuppressed`, advisory lock and type reload). Then: the multi-pass pause/copy loop, transactional copy execution, no-drop pending-check snapshot gating, and the standalone `503` diagnostic fallback host on `StartupHaltException`.
2. **SQL copies on the page.** Registration with pending query, declared tables/columns, copy statements and reload hook. Apply runs them in one transaction, audits each returned row and calls the hook. Audit rows for copies that ran at start-up. The build check in `Humans.Web.Tests` and the shared-DB multi-section integration test.
3. **Code migrations.** The setting first, one promotion ahead (off in `Testing`). Then headless actor support, `PendingRows` vs `BlockedRows`, the run after the chains that halts on failure, and the snapshot taken before it and marked complete after it.
4. **Convert the five** to SQL copies, each with its seeded test, starting with the two in PR #2775. Retire them as production reports done.
5. **Checkpoints**, built before the next flatten, whenever that is: the stamp (written on boot and after manual Apply, exposed on `/Debug/DataMigrations` and `/api/data-migrations`), the atomic pre-snapshot check, retiring stale sentinel fallbacks, the tag and GitHub release step in the promotion skill, `docs/upgrade-checkpoints.md`, the "Updating" part of the adopter guide. The code migrations that are done retire at that flatten.

Until phase 2 is on production, none of the nine current migrations is retired. That includes PR #2775.

Tests kept to behaviour: a drop waits for every copy naming it when a copy's section is later by name; chained multi-round waits settle or halt on a cycle; a copy waits for a table in a later-named section; a failing multi-statement copy rolls back atomically and halts on the `503` fallback host before the drop (with caches and Hangfire stopped and `.unfinished` snapshot preserved); a copy that already ran changes nothing and a no-drop copy takes no snapshot when zero rows are pending (and takes one when pending); a late-merged drop undoes nothing; the checkpoint check's four outcomes (including Hangfire tables present on a fresh DB, multi-checkpoint tag mismatch, absent sections, and atomic retry); a code migration runs after the chains with the setting on and not with it off (or in `Testing`), halts start-up when it fails with the snapshot left unfinished, takes a snapshot when it has pending rows and no EF migration is pending, and stamps after manual Apply.

## Considered and dropped

- **Drop nothing before a flatten; every copy stays code and runs by itself after start-up.** Much less to build: no SQL versions, no pausing, no change to how start-up applies migrations, and other deployments run exactly the code we ran. But every old column, row and fallback read stays until the next flatten, which may be a year away. Peter chose SQL copies on 29 Nov 2026. This stays the fallback if applying one migration at a time cannot be made safe.
- **Running the code copies by themselves, with a tag to stop at for each retirement.** Peter does not want "X before Y" stops.
- **Writing the SQL only at retirement.** A second copy that never runs on our data.
- **One chain for all sections, sorted by timestamp.** Breaks a new install on today's history (Finance's and Holded's old migrations create the same tables and only work in name order), and EF would undo migrations that were merged late.
- **A separate log table for copy steps.** The drop in the old section's own migration history is the record.
- **An empty generated migration to mark each copy's place.** Doubles the migration files.
