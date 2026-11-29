# Data migrations that reach every deployment: design

**Status: proposed, nothing built.** Worked out by Peter and Claude on 28 and 29 Nov 2026. Peter's review of this file is the approval step. The section "Rules this changes" lists what only Peter can allow.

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
- The chains keep growing, so we flatten them now and then (last on 9 August 2026, next planned for the end of December). A flatten replaces each chain with one new baseline.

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
| **SQL copy**: a copy that SQL can express | button runs the SQL early | the same SQL runs at start-up, placed between the add and the drop | any time |
| **Code migration**: needs the app's own code | button | runs by itself once the app is up | only at a checkpoint |

A **checkpoint** is a tagged commit that every existing database has to start on once before going further. A flatten is a checkpoint. It is the only forced stop.

## SQL copies

### Registering one

The move PR registers the copy in the section that owns the new place, with:

- its key, as today (`camps.registration-info-from-city-planning`);
- a query that lists the pending rows, for the page;
- the copy statements, in order. They take no parameters: time and new ids come from the database. They must change nothing for rows already moved. Each returns one row per change with the columns an audit entry needs (action, subject type and id, target, description);
- a hook that runs after a button press, in which the section reloads its own cached data. The statements do not go through the section's services, and there is no shared way to reload a section's cache.

The page works as today: it shows the pending rows and an Apply button. Apply runs the statements, writes one audit entry per returned row with the admin as actor, and calls the hook.

### Retiring one

The retirement PR deletes the page entry and the fallback read, as today. It also generates one empty migration in the same section with `dotnet ef migrations add`. That migration is a **marker** and nothing else:

- It gives the copy its place in the section's chain, after the add.
- The section's own history table records it, so that table is the record that the copy ran. No extra table.
- The generated file is committed as generated. The copy statement stays in its own file and is tied to the marker's id.

At start-up, when a section's chain reaches a marker, the runner runs the copy statements and then applies the marker, in that order. If the app stops between the two, the statements run again next time and change nothing.

Three things keep the marker honest:

- A build check: every marker and every waiting step named in a registration exists, and the marker's `Up` is empty.
- `/ef-regen` must not fold a marker into another migration or change its id. The check above fails if it does.
- `dotnet ef database update` applies a marker without its copy. The adopter guide says updates happen by starting the app, never by that command.

On our deployments the marker runs the statement once and it returns no lines, because the button already did the work. If it does return lines on a database we believed was done, that is logged as a warning.

### Waiting across sections

One rule, used in both directions: a step in one section's chain can wait for a named migration in another section's chain.

- **The drop waits for the copy.** The drop PR generates the drop in the old section as today, and adds one line to the copy's registration: this drop waits for that marker. A drop here means anything that removes what the copy reads: a dropped column, a dropped table, or deleted rows (EF generates a row delete when seed rows are removed from the model).
- **The copy waits for what it reads.** The registration names, for each other section the statement reads, the migration that last shaped the tables it reads. Without this a new install fails: Governance runs before Teams by name, so a Governance copy would read a `teams` table that does not exist yet.

Start-up keeps running sections in name order. When a section's chain reaches a step that waits for a migration not applied yet, that section pauses just before it, the other sections run, and the paused section continues afterwards. This repeats until every chain is finished. If nothing can move, start-up stops and names the steps that are stuck; the integration tests already run the real start-up on one empty database on every code PR, so that is caught before merge.

A build check fails when a migration removes, renames or reshapes a column, table or seed rows that a copy reads without being listed as waiting for it.

**The open technical risk.** Today the runner tells EF "apply everything". Pausing means "apply up to here", and when EF is given a stopping point it undoes every applied migration above that point. On a database that already applied a later migration (a marker or drop merged late, with an older id), that would run other migrations backwards. So the runner needs its own way to apply one migration at a time that never undoes anything. This is built and proven first, before anything else in the plan, with the test "a late-merged step below an applied migration undoes nothing". If it cannot be made safe, the simpler alternative below is the fallback.

### Audit

Rows returned by a copy that ran at start-up are written to the audit log right after its marker is applied, with the job named as actor, not held until the end: a later chain that fails must not lose them. Audit's own chain is small and rarely changes; a copy waits for it like for any other section it needs.

### When the statement fails

Start-up stops there, before the drop, the same way it stops today when a schema migration fails. The marker is a pending migration, so the pre-change snapshot has already been taken. The deployment needs a fix from us. There is no safe way around it by hand.

## Code migrations

Some migrations make decisions that only the app's code makes. `users.legacy-identity-emails` is the example: for each old address it validates it, matches it with our address rules, refuses an address another account has verified and leaves it for a person, refuses for an erased account, and keeps exactly one primary address. Writing that again in SQL would be a second set of email rules.

The chain runs before the app is up, so this kind cannot be a chain step. For these:

- The copy code, its fallback and the old column all stay until the next checkpoint. Peter accepted this on 28 Nov 2026: keeping the copy around is the point.
- On our deployments the button works as today.
- On other deployments they run by themselves once the app is up, through the same code as the button. This is a setting in the settings module: on by default, off on QA and production. Because the default is on, the setting ships one promotion before the code that obeys it, so Peter can turn it off on QA and production first. The audit entry names the job as actor. A failure is logged and the migration stays pending; the app keeps running.
- `DataMigration.Apply` takes the acting admin today. It has to accept a run with no person behind it, and so do the service methods under it that take an actor (for the emails migration, `AdminMarkVerifiedAsync`). This is a change to public surface in Base.
- A code migration must count as finished when all that is left are rows it has decided to leave for a person. Otherwise a deployment can never pass a checkpoint.

Nothing a code migration reads may be dropped before a checkpoint.

### Which kind each current migration is

Read from the code on 29 Nov 2026. The final call is made when each one is converted.

| Migration | Kind | Note |
|---|---|---|
| `camps.registration-info-from-city-planning` | SQL copy | reads City Planning's and Settings' tables, both later by name, so it waits for them |
| `auth.role-renames` | SQL copy | one update with a fixed list of old and new names |
| `teams.retire-governance-bodies` | SQL copy | two updates; one audit row per member |
| `users.leftover-merge-requests` | SQL copy | the "rejected by" field is left empty |
| `governance.body-links-from-teams` | SQL copy | reads Teams' and Google's tables, writes two Governance tables |
| `auth.end-retired-roles` | code migration | ends the roles "no section declares", a list the running app computes. SQL only if we freeze the list of retired names in the statement |
| `teams.remove-governance-body-roles` | code migration | also re-syncs the Coordinators team for people who held a management role. SQL only if we accept that the hourly sync does that part |
| `budget.audit-log-to-audit` | code migration | which rows are pending depends on the clock and the audit retention setting, and it writes Audit's table through Audit's service |
| `users.legacy-identity-emails` | code migration | see above |

One more copy sits outside the page: the Google sync history copy (`IGoogleSyncHistoryMigrationService`), which reads six audit columns that are to be dropped. It is registered like the others before those columns go.

The five SQL copies were written as code and several are already done on production. Their SQL versions will be new and will not have run on our real data. Each gets a test against a database seeded with old-shape rows, and a run on a preview database, before its marker is merged. From then on every new copy is SQL from its first day, and the button is its first real run.

## First case: the governance bodies (PR #2775)

PR #2775 is the retirement PR for two migrations, and the PR after it deletes the three team rows. It is the hole described under "Problem", about to happen:

- `governance.body-links-from-teams` copies each body's Google group address (from `teams`) and its Google files (from `google_resources`) into `governance_body_links` and `governance_body_files`.
- `teams.retire-governance-bodies` deactivates the Board, Asociados and Colaboradores teams and ends their memberships.
- Next PR: an EF-generated migration deletes the three seed rows from `teams`.

On a deployment where nobody pressed Apply, #2775 as it stands leaves the three bodies in Governance with no Google group and no files, and leaves the three teams active with their members. The next PR then deletes the team rows, and the group address that lived on them is gone.

Under this design the same work becomes:

1. Both migrations are converted to SQL copies while still on the page. Production already reports them done, so the button shows nothing pending for us.
2. #2775 becomes the first retirement through markers: one marker in Governance for the links copy, one in Teams for the deactivation. The Governance copy waits for the Teams and Google migrations that created what it reads.
3. The row-delete migration in Teams waits for the Governance marker.

A deployment that pulls all of it in one go then runs: Google's chain; Governance up to its marker, where it pauses; Teams up to the row delete, where it pauses; the links copy and its marker; the deactivation and its marker; the row delete. This is the first test of the start-up changes, including a new install, where the seeded teams have no Google links and the copy writes three empty rows.

#2775 stays unmerged until phases 1 and 2 are in.

## Checkpoints and flattening

- A checkpoint is a tag on the production repository. Commit ids from the fork do not survive promotion, so it has to be a tag.
- At a checkpoint we may: flatten the chains, delete markers and their copy statements, and retire code migrations.
- The tagged commit, once its chains have finished and every code migration reports nothing pending, writes one "checkpoint passed" stamp with the tag's name into the database. The stamp is one row in the platform's part of the database; adding it there is Peter's call.
- The first commit after a checkpoint checks every database before it changes anything:
  - no tables at all: a new install, gets the new baselines;
  - already on the new baselines, fully or partly (a first start that failed halfway): carries on;
  - has the stamp: is marked as being on the new baselines, meaning each section's new baseline is recorded as applied without running it;
  - anything else stops with one message that names the tag to deploy first. On the tagged commit itself, the page and the log name the code migrations that are not finished yet.
- Without that check a flattened chain does not fail. Today's runner records the first migration as applied whenever a section's history is empty and its first table exists, so an old database would be marked as up to date over an old shape, silently. The check has to come before that.
- `docs/upgrade-checkpoints.md` is the log: one line per checkpoint with its tag, date and what to do. The next planned checkpoint is announced there ahead of time. `docs/adopting-humans.md` gets an "Updating" part that points to it, says to back up first, and says that rolling back means restoring the snapshot.

Notes for the flatten itself:

- The check decides for all sections before changing any.
- The Audit and Consent baselines carry hand-written trigger SQL that a regenerated baseline would lose. It has to be carried over.
- A fork with its own extra migrations cannot pass the check. The guide says so before the first flatten.
- A section that a copy reads from is not deleted before the next checkpoint, or the copy fails when the chain is replayed.

## What happens in each case

- **New install.** Each copy waits for the tables it reads, then runs on empty or freshly seeded tables. The seeded governance teams mean a few steps do real work on a new database; that is expected.
- **Updates now and then.** A SQL copy runs at the start after its retirement was pulled. Until then the fallback reads the old place. Code migrations run after any start.
- **Updates across hundreds of PRs at once.** Every add, copy and drop runs in order in one start. Code migrations run once the app is up.
- **Jumps over a checkpoint.** Stopped before any change, told which tag.
- **Us.** Button first, setting off, drop approvals unchanged (`destructive-drops-need-approval`). The marker later changes nothing.
- **Rows that became pending again after we pressed.** The marker moves them, and logs a warning.
- **Rollback.** Restore the snapshot. Never across a checkpoint.

## A simpler alternative

The third review of this design asked why not this instead:

- Nothing a copy reads is dropped before a checkpoint.
- Every copy stays as code, as it is today. No SQL versions, no markers, no waiting between sections, no change to how start-up applies migrations.
- On our deployments the button, as today. On every other deployment the copies run by themselves once the app is up.
- At the checkpoint the stamp proves every copy finished. After it, the copy code, the fallback reads and the old columns all go at once.

What it keeps: Peter's button, automatic everywhere else, any jump works except over a checkpoint, and other deployments run exactly the code we ran on our data. It also needs only one rule change (`no-data-backfills`) plus the checkpoint stop.

What it costs: old columns, old rows and fallback reads stay for up to a year, where today they go within weeks. The row delete after PR #2775 would wait for the December flatten. And the copy does not happen during start-up, in order, as part of the chain, which is what Peter asked for.

What the SQL design buys over it is exactly that: drops within weeks, and the copy finished before the app serves its first page.

## Rules this changes

Each of these needs Peter's yes. The atoms are updated in the PRs that build the matching part.

- `no-data-backfills`: data changes would run with nobody watching, at start-up for retired SQL copies and after start-up for code migrations on deployments that leave the setting on. The review and confirm page still comes first on ours.
- "Never touch another section's tables": a copy's statement lives in the new owner's section and reads the old place in another section's table. Some also read a third section's living table. Proposed as a named exception for copy statements only.
- `no-hand-edited-migrations`: untouched in letter. An empty generated migration used as a marker is a new pattern and is written into the atom.
- The agent hook `.claude/block-data-migration-hook.sh` only looks at migration files, so it would not see copy statements. It is widened to cover them, with the registration path as the allowed place.
- `no-manual-db-writes` bans a migration that exists only to rewrite history. The marker is an empty migration that exists only to mark a place, so the atom gets the marker as a named pattern.
- `no-startup-guards`: two stops. A copy statement that fails, and a database that skipped a checkpoint.
- `removed-section-migrations`: a section a copy reads from waits for a checkpoint.

## Plan

One branch, one PR, one commit per phase.

1. **Start-up.** A step can wait for a migration in another section. A marker runs its copy statement before it is applied. Proven first: applying one migration at a time without ever undoing one.
2. **SQL copies on the page.** Registration with pending query and copy statement. Apply runs the statement, audits each returned line and reloads the section's cache. Audit lines for copies that ran at start-up. The build check for drops.
3. **Code migrations.** The setting first, one promotion ahead. Then a run without a person and the run after start-up.
4. **Checkpoints.** The stamp, the check, the tag step in the promotion skill, `docs/upgrade-checkpoints.md`, the "Updating" part of the adopter guide.
5. **Convert the five** to SQL copies, each with its seeded test, starting with the two in PR #2775. Retire them through markers as production reports done.
6. **First checkpoint at the end-of-December flatten.** The code migrations that are done retire there.

Until phase 2 is on production, none of the nine current migrations is retired. That includes PR #2775.

Tests kept to behaviour: a drop waits for a marker in a later-named section; a copy waits for a migration in a later-named section; a failing copy stops before the drop; a copy that already ran changes nothing; a late-merged step undoes nothing; the checkpoint check's four outcomes; a code migration runs after start-up with the setting on and not with it off.

## Considered and dropped

- **Running the code copies by themselves, with a tag to stop at for each retirement.** Peter does not want "X before Y" stops. (With the yearly checkpoint as the only stop it becomes the simpler alternative above.)
- **Writing the SQL only at retirement.** A second copy that never runs on our data.
- **One chain for all sections, sorted by timestamp.** Breaks a new install on today's history (Finance's and Holded's old migrations create the same tables and only work in name order), and EF would undo migrations that were merged late.
- **A separate log table for copy steps.** The marker uses the section's own migration history.
