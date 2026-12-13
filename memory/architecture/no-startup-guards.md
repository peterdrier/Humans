---
name: No startup guards — ever
description: "HARD RULE. Always boot. Never throw or skip registration on preflight. Use runtime or admin repair. Only the database update chain can halt startup to protect data."
---

The application MUST always start. Never add a startup guard / pre-flight check / boot-time invariant that throws or aborts if data or environment is wrong.

**Why:** A booting app is recoverable — an admin can click a button or run a migration. A non-booting app is a production outage with no in-app recovery path. Confirmed 2026-04-29 in the email-identity-decoupling PR 2 review when an earlier draft mentioned a "startup orphan guard refuses to boot if any orphan Users remain": "we NEVER startup guard anything anytime ever in this application. The application always starts, and fixes problems if it needs to, or has admin manual fixes we can run when necessary. HARD rule."

**How to apply:**

- Don't propose startup-time invariant checks that throw / `Environment.Exit` / refuse to register services.
- For data-integrity concerns, the answer is one of:
  1. Handle gracefully at runtime (skip the bad row, log a warning, return empty result)
  2. Admin button on `/<Section>/Admin/...` that an operator clicks to repair
  3. Generated schema migration for a schema problem. For data, use the [reviewed copy procedure](../../docs/architecture/database-changes.md). Idempotence does not authorize data SQL in a migration.
- If a spec or earlier-draft document mentions a startup guard, **strip it out** even if previously approved. This rule supersedes.
- **The one exception** (Peter, 2026-11-29): updating the database at start-up is a chain that has to work every time. When a migration or a retired handover fails, or the chain cannot move, start-up stops there and the app serves only a fixed stopped page, with the reason in the server log (`StartupHaltException`, `StartupHaltPage`; `/health/live` stays 200). Going on would drop data that was never copied. No retry in the background, ever. Nothing else may halt start-up this way.
- Architecture test failures at build time are fine (those don't run in production); runtime boot guards are not.
