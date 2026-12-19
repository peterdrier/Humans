---
name: The first Admin is a database insert
description: "Reviewing bootstrap, setup or adoption: the first Admin on a new install is one SQL insert, by design. Never file, flag or build an alternative."
---

On a new installation the first Admin is added with one SQL insert, as `docs/adopting-humans.md` step 5 shows. That is the design, not a gap: do not raise it as a finding, file an issue for it, or build a setup page, seed, claim flow or CLI to replace it.

**Why:** It happens once per installation, done by the operator who already holds the database. Any in-app path to "become Admin with no Admin present" is an attack surface kept forever for a one-time step. Agents re-filed it as a problem about monthly; Peter closed peterdrier/Humans#3149 on 2026-12-19: "first administrator on new installation is not a problem. We insert in the database."

**How to apply:** When an audit, review or adoption pass reaches "a fresh install has no Admin", stop there. The insert is also the one standing exception to "never hand-edit the database", and it stays the only one: every later role is granted in the app, where the audit trail records it.
