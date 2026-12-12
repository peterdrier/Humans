---
name: skill-branch-name-wins
description: "Use the skill branch convention over default claude/* or codex/* names within the assigned scope and permissions."
---

When a skill prescribes a branch name, prefer it over a default name such as `claude/*` or `codex/*`. A prescribed name does not authorize a new checkout or a push outside the task.

**Why:** the skill's tooling parses its own branch name. `docs/maintenance/section-doctor/doctor.py` matches `^section-doctor/(.+)$` to derive the run and gate the push; a `claude/*` branch breaks the run. The harness prompt and the skill say different things every time a skill runs in the cloud, and the answer has always been the same one. Peter 2026-09-14, after it was raised again: "we use the section doctor skill name.. end of fucking story, stop bringing this up every fucking section doctor review."

**How to apply:** Use the skill convention when allowed (`section-doctor/<timestamp>` for section doctor). Keep explicit assignments and host limits. If they conflict with the tooling, report the exact constraint and continue permitted work. Otherwise use the host default when the skill has no convention.
