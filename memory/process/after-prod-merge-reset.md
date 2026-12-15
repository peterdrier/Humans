---
name: After production merge, reset peter's `main` to upstream
description: After a promotion PR merges to `nobodies-collective/Humans`, rebuild origin's `main` as `upstream/main` plus any fork work merged since the promoted commit, and force-with-lease push against the tip you checked.
---

After a promotion PR lands on `nobodies-collective/Humans` `main`, rebuild the fork's `main` from it, keeping every fork commit that merged after the promoted one:

```bash
# 1. Identities and a clean checkout. Stop if either remote is not what it should be or the tree is dirty.
git remote get-url origin    # github.com/peterdrier/Humans
git remote get-url upstream  # github.com/nobodies-collective/Humans
test -z "$(git status --porcelain)"

# 2. P = the fork commit the merged promotion PR carried. Stop unless merged_at is set and head.repo is peterdrier/Humans.
gh api repos/nobodies-collective/Humans/pulls/<promotion-pr> --jq '.merged_at, .head.repo.full_name, .head.sha'
P=<head.sha>

# 3. T = the fork tip now. Keep it recoverable before anything moves.
git fetch origin main && git fetch upstream main
T=$(git rev-parse origin/main)
git branch "main-before-reset-$(date +%Y%m%d)" "$T"

# 4. Stop on any of these: P is not in the fork's main, production holds more than P, or the work since P has merges.
git merge-base --is-ancestor "$P" "$T"
git diff --quiet "$P" upstream/main
test -z "$(git rev-list --merges "$P..$T")"

# 5. Rebuild: production, then the fork work merged since P, in order. Stop on a conflict (git cherry-pick --abort).
git checkout -B main upstream/main
[ "$T" = "$P" ] || git cherry-pick "$P..$T"   # an empty range is an error, not a no-op
git diff --quiet "$T" main # the rebuilt main must hold exactly the content the fork had

# 6. Push against the tip checked in step 3, never a refreshed tracking ref.
git push origin main --force-with-lease="main:$T"
```

**Why:** Peter's fork is the QA branch (Coolify auto-deploys from it). Production takes the promotion by rebase merge, so its commits have different SHAs from the fork's; without the reset, the next promotion carries "ghost" commits that are already on production. But feature PRs keep merging to the fork while a promotion waits, so a plain `reset --hard upstream/main` drops them, and a bare `--force-with-lease` checks against whatever the last fetch saw, so it does not catch them (peterdrier/Humans#3152).

**How to apply:**

- Run after every successful promotion merge; don't batch these resets.
- Any stop in steps 1, 2, 4 or 5 means the reset waits for Peter: report which check failed. Never fall back to a plain reset.
- A lease rejection means the fork moved again after step 3: start over from step 3.
- The backup branch is local; delete it only once QA runs the rebuilt `main`.
- Only the fork (`origin`) needs this; production is authoritative and is never reset.

**Related:** `AGENTS.md`, *Pull requests*, for the two-remote workflow.
