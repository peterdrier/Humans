---
name: Never put data backfills in EF migrations
description: "HARD RULE. No data SQL in EF migrations or autonomous backfills. Admins review and confirm bulk repairs. Only retired handovers run at startup on other deployments."
---

Migrations are schema-only. Nothing that mutates data (`UPDATE`, `INSERT`, `DELETE`, "set this column from that one") goes in a migration, however small.

**Forbidden:**

- `migrationBuilder.Sql(...)` data statements in `Up()` or `Down()`. If EF generated one, fix the model and regenerate ([`no-hand-edited-migrations`](../architecture/no-hand-edited-migrations.md)).
- "Run this script once after deploy" in a PR description.
- Fire-and-forget runners that fix rows without the operator seeing what will change first, even behind a button.
- Proposing a backfill alongside a new invariant.

**Default scope when tightening an invariant:** enforce on writes going forward and surface existing violations through a scanner page. Stop there. Rows already wrong get fixed through the UI. Self-healing on read (idempotent, fires when the data is touched) is fine.

**When Peter asks for a bulk fix:** register an `ISectionBackfills` contribution in the owning section. `/Debug/Backfills` then supplies the every-row review list, the `data-confirm` Apply and the `DataMigrationApplied` audit entry ([Debug.md](../../src/Sections/Humans.Debug/Docs/Debug.md#backfills)). Never a new per-section screen. Once production reports it done, the next PR retires it ([database-changes.md](../../docs/architecture/database-changes.md#moving-data-from-an-old-place-to-a-new-one)).

**A copy that plain SQL can express** is registered as a `Handover` (`ISectionHandovers`) by the section that owns the new place, and shows on the same screen. Its statements live only in that registration: raw `UPDATE`/`INSERT`/`DELETE` anywhere else outside a repository is blocked by the agent hook. A copy may read and write two sections' tables; that is allowed for copies and for nothing else.

**The one exception to "nothing runs unseen":** once a handover's retirement PR sets `Retired`, start-up runs it by itself, before the drop it names in `Before`, on every deployment that has not run it. On ours the button already ran it, so it finds nothing to do. Each row it changes is written to the audit log. This exists because other groups run Humans and have no one pressing our button ([database-changes.md](../../docs/architecture/database-changes.md)). It is not a pattern for anything else.

**Why:** Peter, 2026-05-09: "we never do backfill database things ever in migration.. ever.. never again" and "we're allowed to have admin screens which do backfill with a proper 2 step process." A migration-time write runs unattended at deploy, can't be reviewed per row, and leaves no audit record. Peter, 2026-11-29, on the exception: for us it "should never do anything"; it is there so other deployments are not broken by our retirements.
