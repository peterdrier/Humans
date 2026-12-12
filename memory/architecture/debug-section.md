---
name: Debug section — operational diagnostics at /Debug
description: "Operational diagnostics live under `/Debug`. Signed-in design reference pages live under `/Development`."
metadata:
  type: project
---

**Operational diagnostics live at `/Debug/*`.** Board and Admin can read them. Actions require Admin.

**Design references live at `/Development`.** Anyone signed in can use them, including before onboarding. The admin sidebar links to the reference tabs. The member navigation omits them. **Seed data** is the last tab for Admins outside Production with `DevAuth:Enabled`. Dev login keeps its own gate.

**Why:** Per [[no-admin-url-section]] there is no `/Admin/` section going forward. Diagnostics are cross-cutting — owned by no domain section — so they get their own `Debug` section. Peter (2026-05-22): *"Gut says Debug.. DebugController, /Debug/foo. that honestly holds logs/diagnostics/anything a developer wants. db/cache stats, etc."*

**How to apply:**

- New diagnostics pages belong at `/Debug/<Page>`.
- Pages sit at `/Debug/*` directly, **not** `/Debug/Admin/*`: the section has no member pages, so there is no public-vs-admin split. (The `/<Section>/Admin/*` shape in [[no-admin-url-section]] disambiguates admin from public actions inside a *mixed* section.)
- Do **not** migrate the legacy `/Admin/*` diagnostics (Logs, DbStats, CacheStats, Configuration, Maintenance) as part of unrelated work — that's a separate refactor Peter will scope; they land in `/Debug/*` when he does.
- Section contract: [`Debug.md`](../../src/Sections/Humans.Debug/Docs/Debug.md), inside the section's own project.
