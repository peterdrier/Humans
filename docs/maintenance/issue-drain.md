# Issue drain

Daily unattended pass over the open issues, here and in the fork-era backlog (`--repo peterdrier/Humans`) while it lasts. Read CLAUDE.md and AGENTS.md first and follow them: Peter merges, PRs go to `origin/main`, migrations and DB state are never hand-edited, and a destructive migration drop needs Peter's approval per drop. Never stall on a permission prompt: [`unattended-runs-never-prompt`](../../memory/process/unattended-runs-never-prompt.md).

1. **Pick.** List the open issues (not PRs). N = max(3, ceil(10% of open)). Skip tracker issues (a standing report that a run rewrites, such as the localization coverage sweep), and skip issues labeled `question`: the morning thread ([`questions-for-peter.md`](questions-for-peter.md)) owns those until Peter answers. Pick N, preferring bugs with evidence of real user impact, then the oldest. If none qualify, say so and stop.
2. **Vet each one** with the `vet` skill if it's available. Otherwise judge it on whether it is still true, a real requirement, plausible at this scale (Peter is the only admin, so multi-admin races are not real), backed by evidence, worth the cost, and not a dupe. Verify against the code, never the issue's own claims.
   Selection and triage do not authorize implementation. Before branching, coding or dispatch, apply [issue-fetch-protocol](../../memory/process/issue-fetch-protocol.md). Carry the qualified issue, original author, current body, every comment and approval evidence into the brief. Peter or Daniel passes the author gate. Skip third-party implementation without specific approval and route the missing decision via the card process.
3. **Act on the disposition:**
   - Already fixed, or an exact dupe: close it with a comment citing the commit or the surviving issue.
   - Invalid or implausible: close it with a comment naming the factor that failed. Ask Peter only when closing it would drop something he asked for.
   - Fix: if the ask is well defined, fix it right, whatever its size ([`work-size-never-needs-peter`](../../memory/process/work-size-never-needs-peter.md)), with a test and open the authorized PR. Use `Fixes <owner>/Humans#NNN` only for complete work. Link partial work without a closing verb. Fixes that belong together share one PR ([`fewer-larger-prs`](../../memory/process/fewer-larger-prs.md)). At most N PRs per run.
   - Needs Peter's judgment: leave one card and add `question`, following [`questions-for-peter`](../../memory/process/questions-for-peter.md). The card's checks come first: most things that look like a question are not one.
   - Feature or epic: comment recommending a move to nobodies-collective/Humans, add `question`, and don't move it yourself.
   - A click or a look only Peter can do: the same card and label, saying exactly what to click or look at.

   End every GitHub comment with the Claude Code attribution footer.
4. **Report** in at most 10 lines: each issue, its disposition and a link, with no questions in it: those are on the issues.
5. **Update your row** in `docs/architecture/maintenance-log.md` (Last Run, Next Due, one-line note). The bump rides a fix PR if the run opened one; otherwise skip it.
