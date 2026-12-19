# How we change the database

For anyone, person or agent, about to change a table, a column or the rows in them. This page says what the steps are and why there are so many. The rules themselves live in the atoms it links; where this page and an atom disagree, the atom is right.

## Why it is this convoluted

Almost every database change in this repo is written by an LLM. An LLM will confidently write a migration that looks right and quietly loses data, and a deploy runs it with nobody watching. So the process is built, on purpose, as a chain of double checks: each step is small, each is checked by something other than the agent that wrote it, and the steps that can lose data need a person.

It is slower than it needs to be for a careful human. That is the point. Do not shorten it.

## The three kinds of change

**1. The shape of the database (tables, columns, indexes).**

- Change the model, then let `dotnet ef migrations add` write the migration, in the context of the section that owns the table. Every line is EF's and is committed as generated: [`no-hand-edited-migrations`](../../memory/architecture/no-hand-edited-migrations.md).
- A migration never changes data: [`no-data-backfills`](../../memory/process/no-data-backfills.md). A hook (`.claude/block-data-sql-hook.sh`) blocks an agent that tries.
- The database does not enforce business rules. Services do: [`db-enforcement-minimal`](../../memory/architecture/db-enforcement-minimal.md).
- Each section has its own migrations and its own history table. At start-up the app applies them section by section, and takes a snapshot of the database first when anything is pending (Production and Staging).

**2. The rows (moving or fixing data).**

- Never by hand, in any environment: [`no-manual-db-writes`](../../memory/process/no-manual-db-writes.md).
- Never by a script that runs unseen, with one exception described under [Other deployments](#other-deployments). The section registers a backfill, and `/Debug/Backfills` shows every row it would change before an admin presses Apply. Each run is written to the audit log. Details: [Debug.md](../../src/Sections/Humans.Debug/Docs/Debug.md#backfills).

**3. Removing something (a column, a table, rows, stored files).**

- Its own PR, marked destructive, with a written case, evidence that nothing uses it, and Peter's yes for that one drop: [`destructive-drops-need-approval`](../../memory/architecture/destructive-drops-need-approval.md).
- Taking code off a column does not mean dropping the column: [`no-column-drops-for-decoupling`](../../memory/architecture/no-column-drops-for-decoupling.md).
- A check keeps a list of every destructive step in the migrations, so a new one cannot slip in unlisted (`NoDestructiveMigrationOps.baseline.txt`).
- Not during the event: [`event-deploy-freeze`](../../memory/process/event-deploy-freeze.md).

## Moving data from an old place to a new one

This takes three PRs, each proven before the next:

1. **Move.** Add the new place. Register the copy into it. Code reads the new place and falls back to the old one.
2. **Retire.** Once production reports the copy done (`GET /api/backfills`), the next PR deletes the fallback. A handover stays registered and is marked `Retired`. A code migration is deleted with its fallback. Where plain SQL can express what it did, the same PR registers a retired handover under its key; otherwise it adds the key to the [checkpoints](#checkpoints).
3. **Drop.** Remove the old place, under the rules for removing something. The handover names that migration as its `Before`.

Write the copy as a **handover** whenever plain SQL can express it: a `Handover` registered by the section that owns the new place (`ISectionHandovers`). It carries a query for the rows still to move, the statements that move them, the migrations it runs after and the drop it runs before. Only when the move needs the app's own code is it a **code migration** (`ISectionBackfills`).

## Other deployments

Other groups run Humans from this code. Nobody presses our button on their database, so "production reports done" says nothing about them. Their databases change only through what start-up does by itself:

- Start-up applies each section's migrations one at a time and **holds a drop that a retired handover names as its `Before`** until that handover has run.
- It then runs the copy: the same statements our button ran, in one transaction, with one audit entry per changed row. This is the one allowed exception to "nothing changes data unseen" ([`no-data-backfills`](../../memory/process/no-data-backfills.md)). On our own deployments the button already ran it, so it finds nothing to do.
- If a migration or a copy fails, or the chain cannot move, start-up **stops** and the app serves only a fixed "Humans is stopped" page (the reason is in the server log, on the `Start-up halted` line), the one exception to [`no-startup-guards`](../../memory/architecture/no-startup-guards.md). It never retries in the background. The snapshot taken before the first change is what you restore.
- A build check (`HandoverRegistrationTests`) fails when a later migration changes a table a handover touches without the handover being moved along with it, and an agent hook blocks raw data SQL written anywhere but a repository or a handover.

A code migration is the exception: start-up cannot run it. Its retirement PR replaces it with a retired handover under the same key wherever plain SQL can express the copy (Peter, 2026-12-19: "Rewrite as handovers where SQL can"), and start-up then runs that. What SQL cannot express makes a checkpoint.

If you run your own deployment: update by starting the app, never with `dotnet ef database update`; stop at every [checkpoint](#checkpoints) on the way; try the update on a copy of your database first; restoring is described in the [restore runbook](../database-restore-runbook.md).

## Checkpoints

A checkpoint is a version every existing database has to stop on once. Deploy it, apply every backfill on `/Debug/Backfills` until `GET /api/backfills` reports them all done, then go on. The versions after it no longer carry those code migrations or the fallbacks that read the old place, so a database that skipped the checkpoint keeps its data where nothing reads it, and the drop that follows deletes it. Nothing checks this at start-up: the [design](../superpowers/specs/2026-11-29-data-migrations-for-other-deployments-design.md) for that is not built.

Peter, 2026-12-19: "we start with now for backfills.. we don't add any additional history, but keep it right going forwards." So the first checkpoint is `main` as it stood that day, and a database from before it gets there by stopping on it. No older checkpoint is reconstructed.

Going forward, a PR that retires a code migration plain SQL cannot replace adds a row: a commit on `main` that still carries it, the date production reported it done, and its key. A flatten of the migrations also makes a checkpoint: the last version before it. The notes of the release that ships a new row name it (`/release`).

| Stop on | Done on production | Code migrations to finish there |
|---|---|---|
| `ae7a1e360` | 2026-12-19 | `budget.audit-log-to-audit`, `teams.move-roles`, `users.legacy-identity-emails`, `users.profile-pictures-by-user-id` |
