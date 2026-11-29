# How we change the database

For anyone, person or agent, about to change a table, a column or the rows in them. This page says what the steps are and why there are so many. The rules themselves live in the atoms it links; where this page and an atom disagree, the atom is right.

## Why it is this convoluted

Almost every database change in this repo is written by an LLM. An LLM will confidently write a migration that looks right and quietly loses data, and a deploy runs it with nobody watching. So the process is built, on purpose, as a chain of double checks: each step is small, each is checked by something other than the agent that wrote it, and the steps that can lose data need a person.

It is slower than it needs to be for a careful human. That is the point. Do not shorten it.

## The three kinds of change

**1. The shape of the database (tables, columns, indexes).**

- Change the model, then let `dotnet ef migrations add` write the migration, in the context of the section that owns the table. Every line is EF's and is committed as generated: [`no-hand-edited-migrations`](../../memory/architecture/no-hand-edited-migrations.md).
- A migration never changes data: [`no-data-backfills`](../../memory/process/no-data-backfills.md). A hook (`.claude/block-data-migration-hook.sh`) blocks an agent that tries.
- The database does not enforce business rules. Services do: [`db-enforcement-minimal`](../../memory/architecture/db-enforcement-minimal.md).
- Each section has its own migrations and its own history table. At start-up the app applies them section by section, and takes a snapshot of the database first when anything is pending (Production and Staging).

**2. The rows (moving or fixing data).**

- Never by hand, in any environment: [`no-manual-db-writes`](../../memory/process/no-manual-db-writes.md).
- Never by a script that runs unseen. The section registers a data migration, and `/Debug/DataMigrations` shows every row it would change before an admin presses Apply. Each run is written to the audit log. Details: [Debug.md](../../src/Sections/Humans.Debug/Docs/Debug.md#data-migrations).

**3. Removing something (a column, a table, rows, stored files).**

- Its own PR, marked destructive, with a written case, evidence that nothing uses it, and Peter's yes for that one drop: [`destructive-drops-need-approval`](../../memory/architecture/destructive-drops-need-approval.md).
- Taking code off a column does not mean dropping the column: [`no-column-drops-for-decoupling`](../../memory/architecture/no-column-drops-for-decoupling.md).
- A check keeps a list of every destructive step in the migrations, so a new one cannot slip in unlisted (`NoDestructiveMigrationOps.baseline.txt`).
- Not during the event: [`event-deploy-freeze`](../../memory/process/event-deploy-freeze.md).

## Moving data from an old place to a new one

This takes three PRs, each proven before the next:

1. **Move.** Add the new place. Register the data migration that copies into it. Code reads the new place and falls back to the old one.
2. **Retire.** Once production reports the copy done (`GET /api/data-migrations`), delete the copy code and the fallback.
3. **Drop.** Remove the old place, under the rules for removing something.

## Other deployments

Other groups run Humans from this code. Their databases only change through what start-up does by itself, so "production reports done" says nothing about them. Until the design below is built, retiring a copy or dropping its old place can hide or lose their data, and no data migration is retired.

The design that closes this, with the one allowed exception to "nothing changes data unseen": [data migrations that reach every deployment](../superpowers/specs/2026-11-29-data-migrations-for-other-deployments-design.md).

When we flatten the migrations, the last version before it is marked as a checkpoint: a GitHub release on the production repository. Every existing database has to start on that version once before going past it.

If you run your own deployment: update by starting the app, never with `dotnet ef database update`; try the update on a copy of your database first; restoring is described in the [restore runbook](../database-restore-runbook.md).
