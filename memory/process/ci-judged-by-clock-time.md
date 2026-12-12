---
name: CI changes are judged by clock time to production
description: "Changing the CI workflow or what runs on a merge: the measure is clock time from merge to production. Work beside the deploy is fine; work that lengthens it is not."
---

Judge any change to the build or deploy by one number: the clock time from merge to the change being live. A job that runs in parallel and that the deploy does not wait on costs nothing. A job the deploy waits on, or that makes a waited-on job slower, is probably a no.

**Why:** Peter, 2026-12-02, on running the slow tests on main after each merge: "I care about clock time to get things out to production. If this doesn't slow anything down and it's running in parallel, sure. If this is going to add to the clock time of getting a release out, then probably not."

**How to apply:** Before proposing a workflow change, say which jobs the deploy `needs` and whether your change touches that chain. This narrows [`no-new-ci-checks`](no-new-ci-checks.md) and does not lift it: a new gate still needs Peter.
