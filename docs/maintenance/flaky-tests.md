# Flaky tests

Weekly unattended hunt for tests that both passed and failed on the same commit, with a fix for the worst one. The [maintenance dispatcher](dispatcher.md) starts it; anyone can run it by hand: "follow docs/maintenance/flaky-tests.md". Read CLAUDE.md and AGENTS.md first and follow them. Never merge, never force-push, never stall on a prompt ([`unattended-runs-never-prompt`](../../memory/process/unattended-runs-never-prompt.md)).

## Rules

- **Never skip, quarantine or loosen a test.** A flaky test is fixed at its cause or tracked in an issue (Peter's hard rules: no surgical fixes). Retries, longer timeouts and `Skip` are not fixes.
- **One standing tracker.** The report lives in the body of one open issue labeled `flaky-tests`, titled `Flaky test tracker`, rewritten in place each run. Create it (and the label) only if none is open. Never file a per-run report issue.

## Steps

1. **Collect runs.** Workflow runs on `main` from the last 7 days that run tests: Deploy QA (`deploy-qa.yml`, its Build and Test job, or the Proxmox Worker run it names), Integration (`integration.yml`) and E2E (`e2e.yml`). Include every attempt: a run with `run_attempt > 1` was re-run on the same commit. Page with `per_page=100&page=N`, never `--paginate`.
2. **Find failures.** For each failed test job, read its log (`gh api repos/{owner}/{repo}/actions/jobs/{id}/logs`) for the test runner's `Failed <test>` lines, or its `test-results` TRX artifact while it is kept (5 days). Record test name, file, commit SHA, run and attempt links, the failure message, and the job's duration.
3. **Classify.** A test is flaky when it failed on a commit where it also passed: another attempt of the same run, or another run on the same SHA. A failure with no pass on its SHA is a real break, not a flake; leave it out. Infrastructure failures before tests ran (a runner lost, an action download refused) are not test flakes; count them in one line.
4. **Rank** by flake rate (failures ÷ runs of that test on the week's flaky SHAs), then by time lost (summed duration of the failed attempts that were re-run).
5. **Compare** with the tracker's current body: mark each test new this week or seen before, and list last week's tests that did not flake again.
6. **Fix the top one.** Read the test and the code it exercises; name the likely cause (race, unawaited task, time or order dependence, shared static state, real network or clock). Branch `flaky/<short-name>` off `origin/main`, fix the cause, and run that test at least 20 times in a loop with `-v quiet` (`dotnet test tests/Humans.<Section>.Tests -v quiet --filter "FullyQualifiedName~<Test>"`), all green. Open a PR titled `fix(flaky): <test name>` with the root cause, the evidence runs and the loop result. Tend it under the normal steward rules. If no safe fix is clear, open no PR: file an issue `Flaky: <test name>` with the evidence and suspected cause, labeled `bug` and its `section:<name>`, and link it from the tracker.
7. **Rewrite the tracker** body: runs scanned, a ranked table (test, file, flake rate, time lost, new or repeat), then for the top 5 the failure pattern and one failing and one passing run on the same SHA, then the fix PR or issue link.
8. **Report** in the thread in at most 5 lines: the tracker link, the PR or issue, and the count of flaky tests. With none found, say so with the number of test runs scanned.
9. **Update your row** in `docs/architecture/maintenance-log.md` in the fix PR when there is one; otherwise skip it.
