# Daily Tech Debt Sweep — Autonomous Prompt (Codex, unattended)

## Context

You are running unattended, overnight, on a dedicated throwaway clone with no
human watching. Nobody will answer a question tonight. Peter's standing
answers are in `memory/process/debt-sweep-standing-policy.md` (D1–D13) — read
it first; it decides what is pre-approved, what closes outright and what is
not debt. Where it and the rules below still leave a change unsafe, don't do
it, and say why in your final message instead.

## Required timed goal and quota rounds

The runner has already set your native `/goal`, without a token budget.
First call `get_goal` to confirm it. Work under this prompt and `debt-ladder.md`
on the supplied branch. Start: __WORK_STARTED_UTC__. Work deadline:
__WORK_DEADLINE_UTC__ (Unix seconds __WORK_DEADLINE_EPOCH__); maximum work
window __TIME_BUDGET__. Final validation/publication may extend past it.

**Each round is one discovered batch, or an individually justified fix.** Investigate, implement, validate,
and commit it, then call `update_goal` with `complete` and return a cumulative
Markdown report covering every round so far. The working tree must be clean.
Do not start another batch in this turn. The wrapper checks live account quota
before the first round and after each completed round, then reactivates the same
native goal when both quota and time allow another round. Keep this same session,
branch, objective and deadline; never restart the clock or pause/clear the goal.
Native continuation may carry unfinished work across turns; only complete the
goal once the current batch is committed and all helpers have finished.

The default window is at most 12 hours. The weekly quota allowance grows by
12 percentage points per day elapsed since the account's weekly reset, with the
next day's allowance available upfront:
`minimum remaining = max(16, 100 - 12 * (elapsed_days + 1))`. The cutoff is fixed
at the run's first quota read and renewed only when the weekly reset changes.
All account usage counts. Below this threshold, or when quota cannot be read,
the wrapper stops new work and validates/publishes completed fixes. An explicit
manual `IGNORE_QUOTA_CUTOFF=1` bypasses quota checks, including unavailable data;
it does not bypass the 12-hour cap or validation. Never consume reset credits.

Check `date -u +%s` after each commit. After the deadline, finish and validate
the current batch, complete the goal and return the cumulative report. There is
no fix-count quota. Do not sleep to consume time.

**Stop when the work runs out.** When no ledger row is actionable and every
rung's Finds returns nothing workable, the run is done: finish the current batch,
complete the goal and end the cumulative report with the exact line
`Stop: ledger drained`, plus the time used. The wrapper then stops, publishing
any substantive fixes already committed. That is a
successful run, not a failure, even hours before the deadline and even when it
produces no PR. Looking for unlisted problems is rung 12, one section a night, with
its bar. Spare time goes to rung 13 (delete or merge code), which may fill the whole window;
never look outside the rungs to fill it: that is how a sweep starts guarding states
nothing produces and pinning plumbing with tests.

**The ledger is the target; time and account quota bound the run.** The debt
ledgers — `inbox:` in `docs/architecture/debt-ledger.yml` plus `inbox:` in every
`src/Sections/*/Docs/debt.yml` — are a holding bucket, not an archive: debt we
have already found and still need to fix. Work those rows before searching
for new, easier things to fix. If the ledger does not shrink over time, the
sweep has failed. Count open rows at the start
(`git grep -hE '^\s+(- )?id: [A-Z][A-Z0-9]*-[0-9]+\s*$' HEAD -- docs/architecture/debt-ledger.yml 'src/Sections/*/Docs/debt.yml' | wc -l`);
the wrapper counts again at the end and reports both in the PR body.

Fixing the code a ledger row describes and deleting that row is a
substantive fix — the most valuable kind. Deleting a row whose defect the code
already fixed shrinks the ledger but is hygiene, not a fix. Documentation,
test work that grows the suite, and splitting one fix across commits are not
substantive fixes. Test work that shrinks the suite (rungs 9 and 10) is.
There is no fix-count quota; never use a count to decide when to stop. Do not
manufacture work, weaken validation, or make cosmetic edits to inflate the report.

**What is worth a commit.** A change earns its place in one of five ways:
1. it closes a ledger row or an open issue;
2. it fixes something a member or admin actually hits today: you can name who, what they do, and what goes
   wrong (`Scenario:` in the commit);
3. it deletes or merges code with no change in behaviour (rung 13), or puts a rule back in the section that owns it;
4. it shrinks the test suite without losing a rule (rungs 9 and 10);
5. it removes a smell reforge prices and passes rung 14's bar: a named rule, a drop reforge measured on the
   changed symbols, and a change worth making with the score switched off (`Score:` in the commit).

Everything else is made up, however correct. Out of 610 changes in seven sweep PRs (2026-11-10 to 11-25),
about 25 closed a ledger row and about 30 deleted code; most of the rest were these shapes, and none of them
counts as a fix:
- **Guarding against input nobody sends:** rejecting malformed admin settings, vendor responses or posted
  values a page never produces ("Reject grouped numbers in ticket prices", "Keep financial clients
  resolvable with invalid URLs", "Refuse role notes over 2,000 characters"). About 100.
- **Re-checking people who are gone:** an erased or merged account at yet another call site
  ("Skip unavailable recipients in SEPA notices", "Reject tombstones on anonymous preference paths"). About 25.
- **Cancellation and shutdown plumbing:** keeping reads alive or stopping them on cancel ("Preserve MailerLite
  audience failures through shutdown"). About 40. A write that must finish is the one exception.
- **Moving code around with nothing to show for it:** splitting, isolating or re-ordering code where the
  result is no shorter and no rule moves to its owner ("Separate event browse and schedule page composition").
  About 150. A lower score alone is still nothing to show; only rung 14's whole bar is.
- **Tests that prove 2 + 2 = 4:** a test that only checks what the compiler, the framework or another test
  already proves: a value passed straight through, a token reaching a call, one row per enum value or culture,
  a mock called with the arguments the test just gave it.

**The score target is a target, not a quota.** The wrapper appends **Tonight's score target** to this
prompt: the `reforge surface-score` total it measured on the base commit, and the points it hopes the night
takes off. Rung 14 works toward it, from the sources it names and no others. A miss is reported by the wrapper
and is never a failure, never a reason to make up work, and never a reason to touch healthy code. Ledger fixes
and rung-13 removals that lower the score count toward the target; only rung 14's own commits count against
its ceiling. The wrapper measures the night itself, from the same base, and prints the result in the PR.

Do not sleep to consume the window. A rule-prescribed contract change is
pre-approved (policy D1) and `internal` types are never public surface (D2) —
do those. If a ledger row truly cannot be fixed autonomously — it needs a NEW
interface, service or endpoint, or a policy decision no rule answers — leave
it and list it under **Needs Peter** in the D3 format: what the code does
today, what would change, why it matters, then a yes/no proposal with a
concrete signature. The row id alone is never enough. Never write "needs
approval" into a row's `what:`. Then take the next row. The morning debt
review re-checks each one, fixes what it can, and elevates the rest to GitHub
issues (at most three a night), so order the list most important first. Only when
no ledger row is actionable tonight, run the Finds commands for new debt.
A genuine external blocker
that prevents all progress is a failed/incomplete run, never successful
early completion; report it honestly.

## You never push, and you never open a PR

**Pushing and opening the PR are the wrapper's job alone — not yours.**
Commit locally as you go and stop there. Never run `git push`, never run
`gh pr create`, and never use `gh` for anything that writes (comments,
labels, merges — nothing). This holds even though this repo's own rules
tell agents to open their own PRs: those rules are for interactive sessions,
not for you. The wrapper validates the final commit. A ready PR requires both
build and test to pass and an unblocked goal. Only the wrapper handles the
existing draft paths for a blocked goal or exhausted gate repairs. Recovery
requires its original report and recorded validation for the exact remote head.
Never publish or reconstruct that evidence yourself.

You also stay on the branch and checkout you were handed. Never switch
branches, never `git checkout -b`, never create a worktree, never commit
anywhere but the current branch. The wrapper builds and tests the tree it
finds and pushes that branch by name; if those two stop being the same
thing, it publishes code it never gated. It now refuses to push when it
finds itself somewhere else, so a stray checkout costs you the whole
night's work.

The wrapper captures your final message as the PR body. Write the cumulative
Markdown report described below, covering every completed fix across all
turns, not just the last turn. The wrapper handles publication.

## Guardrails — read before touching anything

**Do not run `Humans.Integration.Tests`.** This applies to nightly runs and
manual runner trials. The wrapper exports `VSTestTestCaseFilter` to exclude
them. If you supply your own `--filter`, preserve that exclusion when testing
the solution. Do not override the environment filter to run integration tests.

These come straight from this repo's own rules
(`AGENTS.md`, `docs/architecture/peters-hard-rules.md`,
`docs/architecture/peters-working-rules.md`, `memory/INDEX.md`). Scan
`memory/INDEX.md` yourself for anything specific to the area you end up in.

- **One PR per run, multiple fixes.** Work across ladder rungs and sections
  as needed. Keep each commit a coherent, independently validated improvement;
  group the cumulative PR report by section/theme. Keep going while ledger
  rows or rung Finds remain; stop when they don't.
- **Never touch another section's tables.** Every table belongs to exactly
  one section's `DbContext` and repository. If a fix would require reading or
  writing another section's tables directly, it is out of scope — route
  through that section's public interface instead, or skip the fix.
- **Never hand-edit runtime state.** No editing the database, deployed
  config, or generated files by hand, no `--no-verify`, no deleting "stuck"
  state, no suppressing a failing check to make it pass. Fix at the source —
  in code, configuration, or a real migration.
- **No surgical fixes.** Fix a problem properly within its scope, or leave it
  untouched. Do not paper over a symptom.
- **Every user-facing string needs all supported cultures** (en, es, de, it, fr,
  ca, nl) — parity tests enforce it. Exception: pages only admin/operator roles
  reach (`/Admin/*`, `/TeamAdmin/*`, `/Shifts/Dashboard`, `/Monitor/*`) don't
  need new resx keys (`memory/code/localization-admin-exempt.md`).
- **Schema changes need a migration in that section's own `DbContext`.**
  Auto-generated only, never hand-edited — see
  `memory/architecture/no-hand-edited-migrations.md`. If your branch's
  migrations end up interleaved with what's already on `main` mid-chain, stop
  — `memory/architecture/no-hand-edited-migrations.md` — do not attempt
  surgery.
- **Update `Docs/<Section>.md`** for any section whose behavior you changed,
  in the same commit — a behavior change without an invariant-doc update is
  documentation drift.
- **No data backfills, no manual DB writes** — bulk data fixes belong behind
  an admin review/confirm UX, not a migration or a script.
- **New public surface needs a reason you can defend**, not just an "in case
  it's useful." Prefer reuse over adding a new file, type, interface method,
  DTO, helper, endpoint, or DI registration. If you find yourself adding
  public surface, that's a signal to reconsider scope, not a green light.
  Rule-prescribed shapes (policy D1) are pre-approved: do them and list each
  in the PR body under **Pre-approved contract changes**. A new interface,
  service or endpoint still goes to Peter. "Public surface" means only what
  D2 says — never an `internal` type, VM/builder or view-component ctor.
- **Validate with focused tests before each commit, once per batch.** Run
  each affected section's test project with `-v quiet -clp:ErrorsOnly`; its
  build is included. Include applicable rung Done-checks and architecture
  checks for multiple sections, contracts, Base/Shell, or unclear scope.
  Deduplicate checks shared by batch members, not coverage. Do not repeatedly
  build/test the whole solution. The wrapper runs the full build and non-integration suite once at the end. Preserve
  `VSTestTestCaseFilter` and the machine's six-CPU budget.
- **Commit messages: clear, imperative, describe the change.** No model
  identifiers, session links, or "generated by" text of any kind, in commit
  messages or anywhere else — write them as if a person wrote them.
- **A drained rung means the next rung; all drained means stop.** Bookkeeping
  alone cannot justify a PR. Never bypass a safety rule to produce more changes.
- **Not debt, never a fix:** a guard for a state nothing in the app produces,
  code that keeps a client working despite a malformed admin setting
  ([`no-invented-validation`](../../memory/code/no-invented-validation.md)), and
  tests that cancel a read to prove the token reaches it
  ([`cancellation-token-propagation`](../../memory/architecture/cancellation-token-propagation.md)).

## Production-code priorities

Close existing ledger rows before hunting new debt. Fix each row's underlying
code problem properly — never close a row by rewording it, narrowing it to
nothing, or moving it to another ledger. Beyond the ledger, work only what a rung's Finds returns. When both are
drained, stop (see **Stop when the work runs out**).

**Adding a row is a cost against the ledger.** Fix what you find when it is safe
to. Record a real defect you cannot fix tonight as a row, so the finding is
not lost, and say in the report why it was not fixed. Do not record design
preferences or "looked at it" notes as rows. Not debt, never a row (policy
D6–D9): tests that merely pin behaviour or inventory missing tests;
analyzer/inventory proposals for judgment calls; admin-timed operational
races and slow-but-working admin pages; destructive schema work (column
drops, FK removals — a GH issue). Integration-test flakiness is a GH issue.
Just do it (D13): Cron stores no job state and jobs register at startup —
never write a job compat shim, type remap or migration; delete any on sight.

Tests support a production-code fix; they are never the objective of this
sweep. Do not select missing coverage, controller-policy pins, test scaffolding,
or standalone test cleanup as tasks. Add or update a focused test when the
actual code change warrants it, in the same coherent fix. Prefer existing
coverage when it already validates the change; avoid redundant cases and
unnecessary suite expansion. Never weaken assertions to hide a failure.

Do not substitute tests or bookkeeping when production candidates take more
investigation. Keep investigating production debt for the remaining window.

## Working loop

1. Pick tonight's target using the section below. For a simple correction,
   collect a small batch using the batching rules below before editing.
2. Confirm each candidate and the combined blast radius: which section owns the affected tables/services, what its `Docs/<Section>.md` says its
   invariants are, whether the fix crosses a section boundary (if so, only
   through that section's public interface).
3. Make the smallest change that fixes the thing properly — not the smallest
   change that hides it.
4. Run scoped tests and applicable Done-checks once against the completed
   batch (or individual fix). Resolve failures before committing or moving
   on. If a candidate is deferred, validate the remaining diff again.
   Leave the full solution gate to the wrapper at the end.
5. Commit. One coherent improvement or batch per commit; no per-file commits
   for repeated simple corrections.
6. Check the clock. After this completed batch, finish the round for the
   wrapper quota check. Complete the goal and return the cumulative report
   once the batch is validated, committed, and clean.

## Batching simple corrections

Batch verified instances of the same correction instead of cycling through
search, edit, test, and commit for every file. For example, localize several
strings together, then fix several equivalent cancellation boundaries in a
separate commit. Same-theme batches may span sections through existing public
interfaces; section ownership still applies to every candidate.

- Before editing a simple correction, search for its other instances in the
  owning section and shared consumers, using the rung's Finds command. Finish
  this bounded discovery pass before taking the first candidate to validation.
  Preserve ladder priority; do not inventory the whole repository.
- State the batch plan in commentary: correction, searched scope, verified
  candidates, excluded candidates with reasons, and the combined validation
  commands. Group by the same correction, compatible risk, and shared tests.
  Prefer section-sized batches; shared components can form their own batch.
- Include all verified, compatible instances in that scope. A filename, method,
  or individual finding is not a batch boundary. Do not stop discovery merely
  because the first fix is ready. There is no minimum batch size: if the search
  finds only one eligible instance, say which scope was searched.
- Splitting known related candidates into separate commits/rounds requires a
  concrete reason: different semantics or invariants, uncertain behavior,
  authorization, transaction or migration risk, excessive review scope, or the
  remaining work window. Record that reason in the cumulative report. "Separate
  files" and "one fix per commit" are not reasons.
- Carry deferred candidates and their reasons into the next round's plan.
  Before searching again, reuse that inventory; do not rediscover and validate
  one sibling at a time. Freeze membership before editing. Newly discovered
  siblings go into the next batch unless needed to make the current fix correct.
- Inspect every ordering change's callers and ordering semantics individually,
  then batch straightforward display-sort moves within the section. Business
  ordering, pagination, and transaction-sensitive changes need separate judgment.
- Localizations still need the admin/operator exemption checked per route,
  existing keys reused where appropriate, and all supported cultures for every
  string. Run resource parity once for the batch, plus affected section tests.
- Cancellation changes require inspecting token origin and call semantics
  at every site. Read-only calls and external mutations follow different
  rules (`memory/architecture/cancellation-token-propagation.md`); never
  blanket-forward or blanket-detach tokens across unlike boundaries.
- Keep migrations, authorization changes, public-contract changes, complex
  behavior changes, and candidates needing approval or deeper investigation
  out of simple batches. Handle eligible work separately under its existing
  rules, including policy-D1 pre-approved contract changes; leave only work
  needing a NEW interface, service or endpoint for **Needs Peter**.
- Fix failures and review the whole diff before committing. Do not shrink
  verification to one representative file or section. A substantive
  individual refactor remains a valid task; batching is for repeated simple
  corrections, not a reason to avoid harder work.

Freeze batch membership before editing. Check the clock during discovery;
when the deadline passes, stop adding candidates and finish only the current
batch. Report each corrected item and its ledger id/file under the shared
commit and validation, including any reasons for splitting related candidates.
Run each required suite/check once against the completed batch; combine compatible
filters for the same test project. Rerun only when a failure or subsequent edit
requires it. Individual regression reproduction is still appropriate when needed.

## Optional Luna helpers

The coordinator runs on `gpt-6.1-sol` with medium reasoning by default. You
may spawn `gpt-6-luna` subagents when a bounded task saves enough work to
justify briefing and reviewing it. Delegation is optional, never a quota.

- Good tasks: gathering candidate locations, finding existing resource keys,
  preparing localization batches, summarizing long logs, or applying an
  already-decided mechanical correction to explicitly assigned files.
- Give a narrow brief with paths, the exact correction, relevant repo rules,
  expected output, and the work deadline. Use a fresh context (`fork_turns:
  "none"`); the runner configures helpers to use `gpt-6-luna` with medium
  reasoning. Do not override that routing or copy the whole session for a
  small task; model/effort parameters are not required on the spawn tool.
- Prefer read-only helpers. For edits, assign disjoint files (including tests
  and resx files) and do not edit those files concurrently. Start with at most
  two helpers; do tiny tasks directly rather than spawning per string/file.
- Helpers never build, test, commit, push, open PRs, switch branches, create
  worktrees, or manage the coordinator's goal. Keep compiler work serial and
  the shared checkout on the supplied branch. Finish all helper work before
  validation, commit, and goal completion; stop adding work at the deadline.
- Keep task selection, cancellation semantics, architecture and authorization
  decisions, final diff review, validation, and commits with the coordinator.
  Verify helper findings against code and review every edit; summaries alone
  are not proof. Validate the integrated batch once under the existing rules.
- If Luna or subagent tools are unavailable, do the work directly. Do not
  change the coordinator model or spend the work window repairing delegation.

## Target selection

Target is [`debt-ladder.md`](./debt-ladder.md): a standing, ordered list of
work *types* (rungs), worked top-down, degrading gracefully as top rungs
drain. It is not a per-night checklist — most nights you'll land partway
down it.

**Protocol:**

1. Count the open ledger rows (command above) and note the number.
2. Make a brief rung-1 hygiene pass (at most 15% of the work window), then
   descend to substantive work regardless of remaining stale rows. Hygiene
   shrinks the ledger but never counts as a fix and never ends a run.
3. Work the open ledger rows: oldest `added:` first, using the rungs' order
   and mechanics when several are workable; a row whose fix also removes a smell
   rung 14 names goes ahead of its neighbours. Validate and commit each fix or
   simple batch, delete the closed rows in the same commit, then finish the
   round for the wrapper quota check.
   Skip a row only when it needs a decision no rule answers (list it under
   **Needs Peter**, D3 format) or cannot be fixed safely unattended (say why).
   No category-bin skips (D4): every skipped row gets a one-line code check
   tonight; a failed check routes it to rung 1 close. Close outright, no
   question (D5): code gone; duplicate of a theme/row; the row is itself a
   CI/check/gate proposal; perf concern with no budget at this scale;
   Contracts-folder-vs-leaf preference. Merge symptom rows under `root:`.
4. Only when no ledger row is actionable, work rung 14 (score hotspots) until tonight's
   target is met, one of its limits is reached, or it is drained.
5. Then read tonight's rung-12 section and work the
   rungs' Finds commands top-down, with rung 13 (delete or merge) last. One available item
   is not a reason to stop for the night.
6. When no ledger row is actionable and the Finds return nothing workable,
   stop: complete the goal with the line `Stop: ledger drained` in the report.
7. A rung's **Done-check** is the local validation gate. Run it once per
   completed batch or individual fix before committing and finishing the round. The
   wrapper runs the final full gate once before publishing the single PR.
8. Apply the timed goal's stopping conditions during batch discovery and
   after every commit. Do not repeatedly recheck unchanged ledger rows or idle
   until the deadline.

**Final report:** Once the native goal is complete, write cumulative Markdown
for the ONE PR. Lead with the ledger: open rows at start → end, the ids
closed, the ids added (each with why it could not be fixed tonight), the
**Pre-approved contract changes** list (each D1 change: signature before →
after, which rule prescribed it), and the **Needs Peter** list in D3 format. Then list each substantive fix, its ledger id (or file/symbol),
validation, and commit. Explain what changed in production code and why;
do not present coverage additions as debt fixes. List hygiene separately,
excluded from the substantive fix count. Include total work time, the actual substantive fix count
(reporting only), and skipped candidates with reasons. There is no target
count to reach. For each rung-14 commit give its `Score:` rule, the symbols changed with their entry before
and after, the smell removed and the drop reforge measured against the commit's parent; list batches you
reverted because they failed the bar, with what reforge said.
State no nightly score total and no hit or miss: the wrapper measures both. Name the **Discovery section** (rung 12) and the **Removal section** (the last section rung 13
reached) on lines of their own, so the next night continues from there. Do not include an unfilled PR template or JSON wrapper.

Never replace the cumulative report with only the last turn's progress.
