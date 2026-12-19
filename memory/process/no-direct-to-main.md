---
name: No direct commits to main
description: "HARD RULE. Feature branch + PR for every change, even trivial ones and `memory/**`-only ones. `main` rejects a direct push from anyone."
---

Never commit and push to `main`, however small the change: typo fixes, dev-only scripts, "obviously safe" changes, `AGENTS.md`, `docs/**`, section docs, `memory/**` atoms. Always a feature branch and a PR.

**Why:** merging deploys to QA. A direct push skips review, the preview environment and the bots, and mixes unrelated work into one SHA. Peter, after a dev-login fix went straight to main: "that's exactly why we changed that rule." Since 2026-12-19 the repository enforces it: `main` takes only a squash-merged PR with a green CI Gate, with no bypass ([`build.md`](../../docs/architecture/build.md), invariant 2).

**How to apply:**

- A `memory/**` atom rides the PR whose work surfaced the rule. One with no such PR gets its own small PR; an all-Markdown diff skips the build, so it is quick.
- Locally, work from a worktree, never the main checkout ([[always-use-worktree]]).
