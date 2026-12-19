---
name: release
description: "Release main to production: check the commit passed QA, draft the release notes, and on an explicit go publish the GitHub release that starts Deploy Production. Use for \"release\", \"ship to prod\", \"promote to production\", \"cut a release\", \"prod release\"."
argument-hint: "[commit or tag on main; default: origin/main]"
---

# Release to production

Publishing a GitHub release on a `v*` tag starts Deploy Production, which moves production to the image QA already ran. How that works and what it refuses: [`docs/architecture/build.md`](../../../docs/architecture/build.md). This skill prepares the release and publishes it; it never builds anything.

Publishing needs an explicit go from an [authorized decision-maker](../../../memory/process/authorized-decision-makers.md) for this release. Steps 1–5 need none.

## Steps

### 1. Fetch

```bash
git fetch origin main --tags
[ "$(git rev-parse --is-shallow-repository)" = false ] || git fetch --unshallow origin
```

A shallow clone miscounts the commits. Stop if it cannot be unshallowed.

### 2. Target and what production runs

```bash
TARGET=$(git rev-parse "${1:-origin/main}^{commit}")
git merge-base --is-ancestor "$TARGET" origin/main || echo "NOT ON MAIN — STOP"
PROD=$(git rev-parse "$(curl -fsS https://humans.nobodies.team/api/version | sed -nE 's/.*"commit":"([0-9a-f]+)".*/\1/p')")
git merge-base --is-ancestor "$PROD" "$TARGET" || echo "TARGET IS NOT AHEAD OF PRODUCTION — STOP"
LAST=$(gh release list --limit 1 --json tagName --jq '.[0].tagName // empty')
BASE=$(git rev-parse "${LAST:-$PROD}^{commit}")
N=$(git rev-list --count "$BASE..$TARGET")
git log --oneline "$BASE..$TARGET"
```

`PROD` is the commit production's image was built from; `BASE`, where the notes start, is the last release, which may be later when its newest commits changed no image input. `N` of 0 means there is nothing to release: say so and stop. A target that is not ahead of production is a rollback, which is not this skill ([`build.md`](../../../docs/architecture/build.md), Operations).

### 3. QA passed

```bash
gh run list --workflow deploy-qa.yml --commit "$TARGET" --limit 1 --json status,conclusion,url
curl -fsS https://humans.n.burn.camp/api/version
```

The run must be `completed` and `success`. Still running: wait for it. Red or missing: stop and report the run; Deploy Production would refuse it anyway, and a red `main` is owned work. A newer merge cancels an older run, so a commit that is not the head of `main` may have no green run of its own: release the head instead.

### 4. Database changes

```bash
git diff --name-status "$BASE..$TARGET" -- '*/Migrations/*'
```

List the new migrations per context, in apply order, for the notes. CI already proved each chain on every merge; this is for the reader, and for Peter to see a destructive one before it ships.

### 5. Draft the release

- **Tag:** the next version after `gh release list --limit 1`. With no earlier release, or when the scheme is unclear, ask.
- **Notes:** one line per commit, oldest first, `` `<short sha>` <subject> ``. Qualify every reference ([`issue-refs-qualified`](../../../memory/process/issue-refs-qualified.md)): a trailing `(#NNN)` is this repository's PR, or the fork's when the commit predates 2026-12-19. Then a **DB changes** section from step 4, or "None." Then a **Checkpoint** section when `git diff "$BASE..$TARGET" -- docs/architecture/database-changes.md` adds a row to its Checkpoints table: the commit to stop on and the code migrations to finish there, for anyone running their own deployment.

Show the target commit, `N`, the tag and the notes, and wait for the go.

### 6. Publish

```bash
gh release create "$TAG" --target "$TARGET" --title "$TAG" --notes-file "$NOTES"
```

Then give the run's URL (`gh run list --workflow deploy-prod.yml --limit 1 --json url`). It waits for a maintainer to approve the `production` environment. Never approve it yourself.

### 7. Confirm

The run must conclude `success`: it has already waited for `/api/version` to report the commit of the image it deployed. That commit is the target, or an earlier one when the newest commits changed no image input, so never compare `/api/version` with the target yourself. A failed run is reported with its failing step; never retried with `allow_rollback`.

### 8. Discord notes

Draft the member-facing notes per [`discord-release-notes-format`](../../../memory/process/discord-release-notes-format.md), as one copy-paste block. Peter posts them.

## What this skill does not do

- Approve the production deployment, or post to Discord.
- Roll back, or release anything that is not on `main` and green on QA.
- Merge or change pull requests.
