---
name: No manual DB writes, any environment, any reason
description: "HARD RULE. No manual DB writes, psql or admin edits, `__EFMigrationsHistory` patches or fix-up migrations in any environment. Check recovery authority separately."
---

Direct database writes are never allowed in production, QA, preview or local dev:

- no `INSERT`/`UPDATE`/`DELETE` through `psql`, Coolify's DB UI, pgAdmin or any ad-hoc tool;
- no editing `__EFMigrationsHistory` to match a regenerated migration;
- no no-op "fix-up" migration whose only purpose is to rewrite history;
- no hand-seeding test data.

**Why:** an out-of-band write desyncs code from data. Any environment could then be in any state and the next migration may apply differently. Every state change lives in code, reviewable and reproducible. Peter, on both manual seeding and history patching: "never allowed".

**Instead:**

- A failed QA or preview migration needs investigation. Preserve the environment, deployed revision, logs and rollback point. Escalate to its recovery owner. A normal preview lifecycle grants no authority to drop, recreate or recycle a shared environment. Check the exact target, recovery plan and authorization before any reset.
- Need test data: `DevSeedController`, a stub such as `StubTicketVendorService`, or a real dev seeder.
- Normal application code writing through services and repositories is not a manual write.

Related: [`no-data-backfills`](no-data-backfills.md) · [`no-hand-edited-migrations`](../architecture/no-hand-edited-migrations.md)
