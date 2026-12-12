---
name: Production checks a run needs are readable through the MCP server
description: Building a repair, cleanup or one-off whose "is production done/clean?" a later run must know: expose that state through the MCP server (or an API), never only an admin page.
---

When something is built whose completion on production a later run will need to confirm (a repair screen, a back-fill, a "delete once prod is clean" item), build a way for a run to read that state too: an MCP tool on the Humans MCP server by preference, an API endpoint otherwise. An admin page alone is not enough.

**Why:** Peter, 2026-12-06, asked to open the Governance term-expiry repair page on production to see if it was empty (peterdrier/Humans#2665): "All checks like this should have an api way you can check. Preferably via mcp server going forward." Registered data migrations already report pending/done (`/api/data-migrations`); a standalone repair page did not, so it became a look only Peter could do.

**How to apply:**

- A new repair or one-off data fix: prefer a registered data migration (already reported). If it must be a page, add a read-only MCP tool (or endpoint) returning its count of rows left, behind the same permission as the page.
- Never hand Peter SQL to run, read-only included. Peter, 2026-12-11: "If you want me to check something in production, you have to make a migration screen." A check on existing rows is a registered handover or data migration, whose pending rows are the check.
- Before asking Peter "does production page X show nothing?", check whether a run can read it through the MCP server or an API. If not, the fix is to add that read, not to ask.
- Applies going forward; existing pages get the read when their item is next worked on.

**Related:** [`questions-for-peter`](questions-for-peter.md), [`unattended-runs-never-prompt`](unattended-runs-never-prompt.md)
