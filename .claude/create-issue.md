# Issue conventions for Humans

Read by the `pd:create-issue` skill. Where this conflicts with the skill, this file wins.

## Which repo

This one: `gh issue create` from the checkout needs no `--repo`.

References are always qualified (`nobodies-collective/Humans#123`), never a bare `#123` ([`issue-refs-qualified`](../memory/process/issue-refs-qualified.md)).

## Required labels

- **Type:** bug, enhancement, documentation, etc. Always.
- **Section:** `section:{name}` — always. If no section label fits, put `**Section:** TBD` in the body instead of guessing ([`issues-need-section`](../memory/process/issues-need-section.md)). `gh label list --search section:` shows the current set.
- **Size:** `size:XS` (<30 min), `size:S` (30 min–2 hr), `size:M` (2–6 hr), `size:L` (6–16 hr), `size:XL` (16+ hr).
- **Tier:** `tier:direct`, `tier:lightweight`, `tier:standard`, `tier:thorough`. Defaults from size: XS→direct, S→lightweight, M→standard, L/XL→thorough.
- **DB migration:** `db:yes`, `db:no`, `db:maybe`.

Size, tier and db only when you have enough context; a missing label beats a wrong one. Status labels: `blocked:spec-incomplete` and `blocked:needs-design`.

## Body

Add a **Key files** line listing the likely files to change, using section paths (`src/Sections/Humans.<Section>/...`).
