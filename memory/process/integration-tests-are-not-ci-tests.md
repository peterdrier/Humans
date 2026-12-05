---
name: "`Humans.Integration.Tests` runs on PRs, on main and nightly, and a red run is owned"
description: `Humans.Integration.Tests` is opt-in (`HUMANS_INTEGRATION_TESTS=1`) and stays out of a default `dotnet test`, but `build.yml` runs it on every code PR, after each merge to main and nightly. A red run is work, never noise - fix the code or the test.
---

# `Humans.Integration.Tests` runs on PRs, on main and nightly, and a red run is owned

**Rule:** `tests/Humans.Integration.Tests/` boots the whole app in-process against a throwaway Postgres container. It needs Docker and nothing deployed. `build.yml` builds it once (`app-build`) and fans out across four parallel `integration` shards after each merge to main that changes the app, and once a night on main. PR pushes do not run it (they were most of the Actions minutes, and GitHub suspended Actions on the fork for overuse in December 2026); run it on a branch on request with `gh workflow run build.yml --ref <branch>`. On main the shards run beside the deploy, never in front of it, and a newer merge cancels the older merge's whole run, so a batch of merges is tested once, as a whole. When it is red, someone fixes it: the session that opened the PR, or for a run on main the one `nightly-red` issue the workflow opens or comments on. `e2e-qa.yml` (Playwright against QA) is nightly only, and opens the same kind of issue.

**Still opt-in locally:** unless `HUMANS_INTEGRATION_TESTS=1`, the csproj sets `IsTestProject=false`, so `dotnet test Humans.slnx` builds the project and runs nothing; `build.yml` filters it out as well. That keeps the default gate fast and Docker-free. It is not a statement that the suite does not matter.

**Why:** from 2026-09 to 2026-11 the rule here was the opposite: agents never ran or mentioned the suite, and no PR ran it. Every refactor left tests behind unseen, the nightly run was red for weeks with no owner, and 55 of 312 tests had drifted by the time anyone looked (Peter, 2026-11-12). None were flaky. A test nobody runs at the source of a change only records how far the app has moved.

**How to apply:**
- A red `integration (n/4)` run you started on your branch is yours, like any other red check; so is a red run on main your merge was part of. Reproduce it: start Docker, then `HUMANS_INTEGRATION_TESTS=1 dotnet test tests/Humans.Integration.Tests -v quiet --filter "FullyQualifiedName~<TestClass>"`.
- Set `HUMANS_INTEGRATION_TESTS=1` when you are fixing one of these tests, changing the suite, or working a `nightly-red` issue. Do not add it to the routine verification gate; CI runs the suite for you.
- Never skip, disable or weaken a test to get green. If the test found a real defect, fix the defect.
- Seed test data through the owning section's seeding verbs (`IEventSettingsSeeding`, `IShiftSeeding`, `ICampSeeding`), never by writing to its `DbContext`: sections cache their data, so a direct write is invisible to the app.
- A test that must gate a single section still belongs in `tests/Humans.<Section>.Tests/`; this project is for what needs the whole app.
- The split lives in `.github/scripts/integration-shard.py`. A new test class needs no registration.
