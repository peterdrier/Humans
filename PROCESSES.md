# Development Processes

How to use the skills and agents in this project. Ordered by typical workflow. Each skill's full instructions live in `.claude/skills/<name>/SKILL.md`; scheduled maintenance procedures live in `docs/maintenance/`.

## Planning: `/plan-sprint`

**When:** Deciding what to work on next. Runs locally.

**What it does:** Reads the open issues, classifies pipeline status, assesses importance and effort, and groups issues into file-disjoint batches. Only the batches Peter approves are published as a `sprint` tracking issue.

**Output:** `local/sprint-{date}.md`, plus the tracking issue that fires `/execute-sprint`.

```
/plan-sprint                  # full backlog analysis
/plan-sprint quick            # skip research, use issue metadata only
/plan-sprint section:shifts   # focus on one section
/plan-sprint migrations       # only items that need EF migrations
```

## Execution: `/execute-sprint`

**When:** A cloud routine fires on a sprint tracking issue, or an unattended session is told to work the sprint queue.

**What it does:** Works each approved batch on its own `claude/sprint-<date>-batch-<n>` branch through the `batch-worker` agent, skips gated items to a Needs-Peter list, and never merges.

**Output:** One PR per batch, and a run report on the tracking issue.

## Review: `/spec-review`

**When:** Before creating a PR, or to audit an existing PR against its linked issues.

**What it does:** Fetches the linked GitHub issue specs, extracts acceptance criteria, reads the actual code (not the PR description), and checks each criterion with evidence. Catches implementation drift — building something plausible but wrong.

**Output:** Structured report with PASS/FAIL per criterion, drift analysis, blocking issues.

```
/spec-review PR 64                                # review existing PR
/spec-review nobodies-collective#264 peterdrier#265   # current changes against specific issues
/spec-review                                      # current branch against issues in commit messages
```

## Review: `/reuse-review`

**When:** Before creating a PR that adds files, types, interface methods, routes or DI registrations.

**What it does:** Flags new durable surface that should reuse an existing owner instead.

```
/reuse-review         # current branch
/reuse-review PR 64
```

## Review findings: `/fix`

**When:** Bot or human review findings are open on a PR, before any fix commit in a review loop.

**What it does:** Treats every finding as a hypothesis to refute; fixes only what is proven real, reachable, in scope and above the round's severity bar, and declines or files the rest. The bar rises each round.

```
/fix        # current branch's PR
/fix 123
```

## Migrations: `/ef-regen`

**When:** A branch's in-flight migrations have accumulated cruft, or the branch merged main and its migrations are stuck mid-chain.

**What it does:** Scraps the branch's migrations and regenerates them as one consolidated migration.

```
/ef-regen AddContainers   # name of the consolidated migration
```

## Testing: `/test-site`

**When:** After deploying to QA or a preview environment.

**What it does:** Runs [versioned browser checks](.claude/skills/test-site/SKILL.md) with an approved synthetic identity. Set the target and suite independently. A URL alone requests observation only.

```
/test-site smoke <approved-url>   # or: all | auth | profile | consent | teams | admin | gdpr | i18n
```

## Release: `/release`

**When:** `main` has passed QA and should go to production.

**What it does:** Checks the commit is green on QA, drafts the release notes, and on Peter's explicit go publishes the GitHub release that starts the production deploy. The path it drives: [`docs/architecture/build.md`](docs/architecture/build.md).

## Section health: section doctor

**When:** Run by the [maintenance dispatcher](docs/maintenance/dispatcher.md) on weekdays, or on demand.

**What it does:** Picks a section, inventories every file, derives its target shape, and strikes a ranked list of findings on a 2–3h budget. One PR per run; the run report and Needs-Peter queue live in `docs/health/runs/`. Once the PR is up, it captures the section's pages, looks at them against the screen rules and posts proposals on the PR. `resume` applies Peter's answers later. Procedure: [`docs/maintenance/section-doctor/README.md`](docs/maintenance/section-doctor/README.md).

```
follow docs/maintenance/section-doctor/README.md
follow docs/maintenance/section-doctor/README.md with --section=Camps
follow docs/maintenance/section-doctor/README.md with resume
```

## Horizontal health: drift radar

**When:** Run by the [maintenance dispatcher](docs/maintenance/dispatcher.md) on Saturdays, or on demand.

**What it does:** Scans 30-day code/test/rules velocity (`scripts/drift-metrics.mjs`) plus a fresh sample of recent diffs to catch emerging cross-section slop and legacy rules getting in agents' way. Read-only toward the repo: opens at most one capped issue when something trips the bar. Procedure: [`docs/maintenance/drift-radar.md`](docs/maintenance/drift-radar.md).

```
follow docs/maintenance/drift-radar.md
node scripts/drift-metrics.mjs --days 30
```

## Questions for Peter

**When:** Started by the [maintenance dispatcher](docs/maintenance/dispatcher.md) each morning when anything carries the `question` label, or on demand.

**What it does:** The one place Peter is asked things. Gathers the cards runs left on issues and PRs, drops the ones that are no longer questions, asks the rest one at a time, and writes each answer back where it was asked. Procedure: [`docs/maintenance/questions-for-peter.md`](docs/maintenance/questions-for-peter.md).

```
follow docs/maintenance/questions-for-peter.md
```

## Debt: `/debt-sweep` and debt review

**When:** Daily debt burndown.

**What they do:** `/debt-sweep` works the least-recently-served theme in `docs/architecture/debt-ledger.yml` for a time budget and opens one PR. Debt review ([`docs/maintenance/debt-review/README.md`](docs/maintenance/debt-review/README.md), started by the dispatcher once Codex's PR is up) reviews, repairs and stewards the nightly Codex debt PR (`codex/daily-debt/<date>`), judging each commit GOOD / REPAIR / REVERT.

```
/debt-sweep --budget=2h
follow docs/maintenance/debt-review/README.md   # newest unreviewed codex/daily-debt PR
```

## Docs: freshness sweep and `/cleanup-memory`

**When:** Docs may have drifted from code, or rule files need hygiene.

**What they do:** The freshness sweep ([`docs/maintenance/freshness-sweep/README.md`](docs/maintenance/freshness-sweep/README.md), Wednesdays via the dispatcher) refreshes the docs listed in `docs/architecture/freshness-catalog.yml` against code changed since the last sweep and opens one PR. `/cleanup-memory` migrates durable rules from per-machine agent memory into `memory/` and audits the in-repo rules for dead links, duplication and drift.

```
follow docs/maintenance/freshness-sweep/README.md
follow docs/maintenance/freshness-sweep/README.md with --full
/cleanup-memory report-only
```

## Tests: `/trim-tests`

**When:** A test file or section carries LLM-generated test bloat.

**What it does:** Uses Stryker mutation scores to delete low-value tests, consolidate redundant ones and fill coverage gaps — score up, test count down.

```
/trim-tests          # worst-scored file
/trim-tests Shifts   # one section
```

## Tests: flaky tests

**When:** Run by the [maintenance dispatcher](docs/maintenance/dispatcher.md) on Mondays, or on demand.

**What it does:** Finds tests that passed and failed on the same commit in the last week, keeps the ranking in the `flaky-tests` tracker issue, and fixes the worst one. Procedure: [`docs/maintenance/flaky-tests.md`](docs/maintenance/flaky-tests.md).

```
follow docs/maintenance/flaky-tests.md
```

## Brand: `/redraw-logo`

**When:** Whenever a new model ships, once per model and effort level; runs in parallel.

**What it does:** Draws the Vitruvian Man against the frozen brief (`src/Humans.Web/wwwroot/img/logo-library/brief-v1.md`) and adds it as one entry to the logo library (`wwwroot/img/logo-library/`, shown at `/About/Logos`), then opens the PR. Never touches the live logo; promoting an entry is a separate step Peter asks for.

```
/redraw-logo Claude Opus 5.5 high
```

## Triage: `/triage`

**When:** Regularly, to work user-reported problems. The logs phase also runs daily against production, started by the [maintenance dispatcher](docs/maintenance/dispatcher.md): [`docs/maintenance/prod-triage.md`](docs/maintenance/prod-triage.md).

**What it does:** Five phases: application logs, closing already-shipped GitHub issues, pending feedback, the in-app Issues backlog, and agent conversations whose refusals reveal FAQ gaps.

```
/triage          # all phases
/triage logs
/triage issues
```

## Other Tools

| Skill | When to use |
|-------|-------------|
| `/reforge` | Roslyn-powered queries for references, callers and implementations |

## Agents (not invoked directly)

These are used internally by the skills above:

| Agent | Used by | Purpose |
|-------|---------|---------|
| `batch-worker` | `/execute-sprint` | Implements a batch of issues with review loops |
| `spec-compliance-reviewer` | `/spec-review` | Checks code against issue acceptance criteria |
| `doctor-reader` | section doctor | Reading threads (freshness, tests, history, comments, inbox) |
| `doctor-reviewer`, `doctor-reviewer-light` | section doctor | Follow [the selector](docs/maintenance/section-doctor/doctor.py). Escalate light reviews involving authorization, money or cross-section contracts to the normal reviewer |
| `ef-migration-reviewer` | Manual (before committing migrations) | Reviews EF Core migrations for common traps |

Codex runs its own nightly debt pass from `.codex/` (see `.codex/README.md`); debt review picks up their PRs.

The menu describes tracked procedures. For installed adapters compare the host, source path, revision, hash and local customizations before replacing any copy. [Claude stewardship](.claude/steward.md) applies to that client. Use the actual host handoff elsewhere. The [G5 extraction template](docs/sections/G5-SECTION-TEMPLATE.md) is historical. Start new section work with the [current template](docs/sections/SECTION-TEMPLATE.md).

## Typical Session Flow

1. **`/plan-sprint`** — groom the backlog; publish approved batches as a sprint tracking issue
2. **`/execute-sprint`** — let the cloud run work the batches (or work manually)
3. **`/spec-review`** and **`/reuse-review`** — verify before the PR
4. **Open the PR**; **`/fix`** review findings as they arrive
5. **Merge the PR** (with Peter's go) — `main` auto-deploys to QA
6. **`/test-site`** — smoke test the QA deployment
7. **`/release`** — release to production once QA passes
