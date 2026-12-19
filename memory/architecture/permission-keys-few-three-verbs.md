---
name: Permission keys are few, <Noun>.<Verb>, three verbs
description: "Declaring, renaming or splitting a permission key: one key per section where it can be, <Noun>.<Verb> with View/Manage/Admin, none before something needs it."
---

A permission key is `<Noun>.<Verb>`. The verb is `View`, `Manage` or `Admin` (analyzer HUM0075), `Manage` includes `View` on the same noun, and a section gets one key unless one ladder would give too much. Declare no key before something needs it granted.

**Why:** Peter, 2026-12-12 (peterdrier/Humans#3084): "you're making too many permissions. Teams only need Shifts.Manage." Fifty keys with fifty verbs is a checkbox list nobody can manage; a few nouns across three verbs is a grid. A coarser key that changes who can do something is the accepted cost, and the PR that makes the change lists it.

**How to apply:**
- A new guarded action first goes under the section's existing key. Splitting a noun needs Peter's yes.
- Renaming a key ships with no alias: a stored grant under the old name is re-ticked by hand.
- Where the holding sits decides the reach, never the key: on a team it covers that team and below, through a system role it covers everything.
- No wholesale conversion of `RequireRole` policies; a policy becomes a key when someone needs it grantable.

**Related:** `src/Sections/Humans.Permissions/Docs/Permissions.md`
