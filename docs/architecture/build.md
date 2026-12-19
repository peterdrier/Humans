<!-- freshness:triggers
  .github/workflows/**
  .github/actions/**
  .github/scripts/**
-->
<!-- freshness:flag-on-change
  The path of a change, the workflow table and each invariant's "Held by". Review when a workflow, composite action or CI script changes. Fix names and steps here; a change that breaks an invariant is a question for Peter, never a reworded invariant.
-->

# Build and delivery

How a change gets from a branch to production, and the rules that path must keep.

This page is the only description of that path. Other docs, skills and rules link here; they do not restate the repository, the environments, the workflow names or the flow. The files under `.github/` are the implementation: where they and this page disagree, one of them has a bug.

## The model

One repository builds everything. A change is a branch in that repository and a pull request into `main`. Merging deploys `main` to QA. Publishing a release moves production to an image QA already ran. Nothing is compiled twice, and nothing is deployed from anywhere else.

| | |
|---|---|
| Repository | `nobodies-collective/Humans`, the `origin` of every checkout. There is no second remote. |
| Images | `ghcr.io/nobodies-collective/humans` |
| Preview | `https://<pr>.n.burn.camp`, one per eligible pull request |
| QA | `https://humans.n.burn.camp`, always `main` |
| Production | `https://humans.nobodies.team`, the latest release |
| Running commit | `GET /api/version` on any of the three: the commit the running image was built from |

Inside a checkout, `gh` and `git` already target the repository through `origin`, so commands need no `--repo` and no repository name.

## The path of a change

### 1. Pull request — `pr.yml` ("PR")

Runs on every push to a pull request. `plan.py` reads the changed paths and decides what runs: a diff made only of editorial Markdown runs nothing, anything it does not recognise runs everything.

- **Unit Tests**: build without analyzers, browser module tests, unit tests, and the EF chain check for affected contexts. A draft runs this alone.
- **Code Checks**: the analyzer build with warnings as errors, and whitespace formatting.
- **Migration Count** and **Migrations**: at most one new migration per context, and every affected chain applied from scratch to a real Postgres.
- **Build Image**: the preview image, only for a ready pull request into `main` from a branch in this repository that changes the image.
- **CI Gate**: the one required check.

Integration tests do not run here.

### 2. Preview — `pr-preview.yml` ("PR Preview")

An open, ready pull request into `main`, from a branch in this repository and not from Dependabot, gets a preview: its own database and uploads folder cloned from QA, running the image its latest green PR run built. Closing it or returning it to draft removes the preview; a daily sweep removes any left over. A pull request that changes no image input gets no preview.

### 3. Merge to `main` — `deploy-qa.yml` ("Deploy QA")

Every merge builds the image, signs a provenance attestation for it, and deploys it to QA at once. Unit tests, code checks, migrations and the integration shards run beside the deploy, never in front of it. A newer merge cancels an older run, and the next run covers everything since the last green one. A merge that changes no image input still reconciles QA onto the newest image that passed. A red run opens or updates one `nightly-red` issue, and someone owns it.

### 4. Release to production — `deploy-prod.yml` ("Deploy Production")

Publishing a GitHub release on a `v*` tag starts it. It proves the tagged commit is on `main`, that its Deploy QA run passed including the QA deploy, and that the image carries Deploy QA's attestation for that commit. A maintainer then approves the `production` environment, the proof is checked again, and production is pointed at that same image.

### Beside the path

| Workflow | When | What |
|---|---|---|
| `integration.yml` | nightly, and on request for a branch | the integration suite |
| `e2e.yml` | daily | Playwright against QA |
| `localization.yml` | twice a month | hard-coded string report |
| `test-fork.yml` | on request | unit tests for one reviewed commit of a fork pull request |
| `prox-worker.yml` | with PR and Deploy QA | the same unit tests on the fast runner; the hosted job is the fallback. A busy runner is never queued for: the worker skips itself and the hosted job starts at once |
| `claude-review.yml`, `pr-labels.yml`, `merge-conflicts.yml`, `surface-report*.yml`, `board-tidy.yml` | pull request events and schedules | review, labels and reports; none of them builds or deploys |

## Invariants

Each one says what must stay true and what holds it. A change that breaks one is a defect, whatever the tests say.

**Source**

1. **One repository.** Every image and every deploy comes from this repository. No workflow reads another repository's runs, images or branches, and no other repository holds a deploy credential or a runner for these environments. *Held by:* the workflows name only `github.repository`; credentials live in this repository's environments.
2. **`main` changes only by pull request.** Squash merge by a maintainer, with CI Gate green. An admin may merge a pull request past a red or pending gate, and then owns the red `main`. No direct push, no force push, no deletion, for anyone. *Held by:* ruleset "Main CI & Squash"; merging needs write access, which only maintainers have.
3. **CI Gate cannot pass by omission.** It fails on a failed or cancelled job, and on a job that should have run and was skipped. *Held by:* the `ci_gate` job in `pr.yml`.
4. **Unknown means everything.** Only a diff that is entirely editorial text skips the build. A path the plan does not recognise runs the full set. *Held by:* `plan.py`, tested by `test_plan.py`.

**Trust**

5. **Outside code gets nothing of ours.** A pull request from a fork runs no workflow until a maintainer approves it, and then with a read-only token, no secrets, no shared cache and a hosted runner. Fork and Dependabot pull requests never get an image, a preview or the fast runner. *Held by:* the Actions approval setting for outside contributors, and the same-repository conditions on `build_image`, `try_prox` and PR Preview.
6. **A workflow that holds a secret runs `main`'s copy and executes nothing from the pull request.** This covers PR Preview, Claude Review, PR Labels, Merge Conflicts and Post Surface Report. *Held by:* their `pull_request_target` and `workflow_run` triggers, and checkouts pinned to `main`.
7. **Deploy credentials are scoped to an environment.** `preview` and `qa` accept only `main`; `production` accepts only `main` and `v*` tags and needs a maintainer's approval. *Held by:* the three environments' branch policies and reviewers.

**Images**

8. **An image is built once and never changes.** One tag per image: `sha-<full commit>` on `main`, `pr-<number>-<run>-<attempt>` for a preview. No `latest`, no retagging. *Held by:* the tag check in `build-image`, and the per-run preview tag.
9. **Only Deploy QA on `main` makes a releasable image.** It is the only workflow that signs an attestation, and production runs nothing without that attestation for that exact commit. *Held by:* `gh attestation verify` in `verify-qa.py`.

**QA**

10. **QA is `main`.** Every merge deploys. QA never falls back to an image that failed, and a late run never replaces a newer deploy. *Held by:* `deploy_qa`, `verify-qa.py latest-image`, and `on_downgrade: skip`.
11. **Tests never delay QA, and a red `main` is owned.** *Held by:* job order in `deploy-qa.yml` and the `report-failure` action.
12. **Integration tests never run on a pull request push.** After a merge, nightly, or on request. *Held by:* the triggers of `deploy-qa.yml` and `integration.yml`.

**Previews**

13. **A preview never touches QA's data.** It has its own database and uploads, cloned from QA, and they are removed with it. *Held by:* `preview.sh`.
14. **A preview runs the image of its pull request's latest green run and nothing older.** *Held by:* the per-run tag, and `preview.sh` resolving the run for the current head.

**Production**

15. **Production runs only what QA ran.** No compile, no retag, no retest: the same image digest. *Held by:* `verify-qa.py verify`, and `recheck` after approval.
16. **Production moves only forward along `main`.** A release of an older or unrelated commit is refused unless the run is started by hand with `allow_rollback`. *Held by:* the compare check in the `deploy` action with `on_downgrade: fail`.
17. **Only a maintainer can start a release.** `v*` tags can be created, moved or deleted only by maintainers, and the deploy waits for a maintainer's approval. *Held by:* ruleset "Protected Release Tags" and the `production` environment.
18. **A deploy is proven, not assumed.** Each one waits for the rollout and then for `/api/version` to report the expected commit. *Held by:* the `deploy` action.

## Settings that live outside the repository

These can drift without a commit. Check them after any change to rulesets, environments, runners or secrets, and whenever a deploy behaves oddly.

| Setting | Must be |
|---|---|
| Ruleset "Main CI & Squash" on `main` | pull request required, squash only, required check `CI Gate`, no deletion, no force push; bypass for the repository admin role, on pull requests only |
| Write access | the `humans-maintainers` team and admins only; everyone else read or triage. No ruleset restricts merging, so write access is the merge right |
| Ruleset "Protected Release Tags" on `v*` | creation, update and deletion restricted; bypass for `humans-maintainers` only |
| Environment `preview`, `qa` | deploys from `main` only; own `COOLIFY_APP_UUID`, `COOLIFY_API_URL`, `COOLIFY_API_TOKEN`; `qa` also `APP_URL` |
| Environment `production` | deploys from `main` and `v*`; required reviewers `humans-maintainers`; own `COOLIFY_*` and `APP_URL` |
| Repository variables | `PREVIEW_SETUP_RUNS_ON`, `QA_COOLIFY_RUNS_ON`, `E2E_RUNS_ON`, `PROX_WORKER_ENABLED`; optional `PROD_COOLIFY_RUNS_ON`, `BUILD_RUNS_ON`, `INTEGRATION_SHARD_COUNT`, `DEBT_REVIEWERS`. No `COOLIFY_*` at repository level: a job without an environment must get none |
| Actions | fork pull requests need approval from all outside contributors; default token read-only; merge commits and rebase merges off |
| Self-hosted runners | registered to this repository only |

```bash
gh api repos/{owner}/{repo}/rulesets --jq '.[] | "\(.id) \(.name) \(.enforcement)"'
gh api repos/{owner}/{repo}/rulesets/<id> --jq '{conditions, bypass_actors, rules}'
gh api 'repos/{owner}/{repo}/collaborators?affiliation=all' --jq '.[] | select(.permissions.push) | "\(.login) \(.role_name)"'
gh api repos/{owner}/{repo}/environments --jq '.environments[] | {name, protection_rules, deployment_branch_policy}'
gh api repos/{owner}/{repo}/environments/<name>/deployment-branch-policies --jq '.branch_policies[] | "\(.type) \(.name)"'
gh api repos/{owner}/{repo}/environments/<name>/variables --jq '.variables[] | "\(.name)=\(.value)"'
gh api repos/{owner}/{repo}/actions/variables --jq '.variables[] | "\(.name)=\(.value)"'
gh api repos/{owner}/{repo}/actions/permissions/fork-pr-contributor-approval
gh api repos/{owner}/{repo}/actions/runners --jq '.runners[] | "\(.name) \(.status)"'
```

## Operations

**What is in production.** `curl -s https://humans.nobodies.team/api/version` gives the commit production's image was built from. `git log --oneline <commit>..origin/main` is what QA has and production does not, plus any released commits after it that changed no image input.

**Release.** Use the `/release` skill. It needs an explicit go from an [authorized decision-maker](../../memory/process/authorized-decision-makers.md). By hand: `gh release create <v-tag> --target <commit on main> --generate-notes`, then approve the `production` deployment on the run.

**Roll back.** `gh workflow run deploy-prod.yml -f ref=<earlier tag or commit> -f allow_rollback=true`. The earlier commit must still have its attested image. A rollback does not undo a migration.

**Integration tests on a branch.** `gh workflow run integration.yml --ref <branch>`.

**A fork pull request.** Leave the fork's own workflow runs unapproved: approving them lets the contributor's workflow file choose what runs. Review the diff, workflow and build files included, then run `gh workflow run test-fork.yml -f fork_pr=<number> -f fork_sha=<full reviewed commit>` from `main`. To land it or give it a preview, push that exact commit to a branch in this repository and open a pull request from it; that branch runs trusted automation, so this is the approval that counts.

**Rebuild or remove a preview.** `gh workflow run pr-preview.yml -f pr_number=<number>` reconciles one pull request from its current state. With no number it sweeps every preview without an eligible pull request.

**Changing the workflows.** PR and PR Preview, and Surface Report and Post Surface Report, find each other by display name; `prox-build.py` reads Unit Tests step names. The comments at the top of each file say which names are load-bearing.

## History

Until 2026-12-19 QA ran from a fork, `peterdrier/Humans`, and production took batched promotion pull requests from it. Its issue and pull request numbers overlap this repository's, which is why references are always written `owner/repo#N` ([`issue-refs-qualified`](../../memory/process/issue-refs-qualified.md)). Issues still open there are worked from there and closed there; GitHub cannot transfer them across owners. New issues are filed here.
