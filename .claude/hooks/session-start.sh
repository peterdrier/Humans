#!/bin/bash
# Keep this short. These are project defaults within the assigned task.
set -euo pipefail

cat <<'CONTEXT'
Follow AGENTS.md, Peter's two texts and the task's memory/INDEX.md entries.
Respect explicit scope, assigned checkout and host permissions. Report a conflict
and continue permitted work. Reviews and questions alone do not authorize delivery.

For authorized delivery, follow memory/process/always-open-a-pr.md. Open the QA
PR against peterdrier/Humans main without routine confirmation. Use the available
attribution in .github/pull_request_template.md. Open unfinished work as a draft.
Request @codex review once at ready. Keep promotion and nightly runner exceptions.
Opening, merging and post-promotion synchronization are separate actions.

Use the skill branch convention over a default name when permitted. A branch
name confers no authority. See memory/process/skill-branch-name-wins.md.
CONTEXT
