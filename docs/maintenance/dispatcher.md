# Maintenance dispatcher

The one scheduled task for Humans maintenance. It runs in the Humans project every 3 hours. It reads state, asks for a project thread per job that is due, and exits. Apart from tagging Codex, it does no work itself.

## Rules

- **Read, decide, exit.** No builds, no checkouts, no code reading.
- **Every job it starts runs unattended** and must never stall on a permission prompt: [`unattended-runs-never-prompt`](../../memory/process/unattended-runs-never-prompt.md).
- **Start a job** by asking the coordinator (`message_coordinator`) for a thread with exactly this text: `Start a thread titled "<Job> YYYY-MM-DD" with this instruction: follow docs/maintenance/<doc> as an unattended run.` The thread does the work on the project's default model.
- **Started today** means `list_threads` (since 00:00 Madrid today) shows a thread titled `<Job> YYYY-MM-DD` for today's date. Never start a job twice in one day, except Prod triage (step 3b); two ticks in a row must make the same decision.
- **Clean up after yourself.** Post nothing in the project unless something needs Peter. End with at most 5 summary lines, then archive this run's own session (`get_session` with no id, then `archive_session`).

All times are Europe/Madrid.

## 1. Tag Codex

Codex no longer reviews PRs on its own, so each PR gets one `@codex review` comment. For every open, non-draft PR not authored by Dependabot: if no comment contains `@codex review` and Codex has not reviewed it, comment `@codex review`. Never post it twice on one PR ([`pr-review-feedback-handling`](../../memory/process/pr-review-feedback-handling.md)).

## 2. Debt review

The Codex runner opens its `codex/daily-debt/<date>` PR only when its run has finished. Start **Debt review** (`debt-review/README.md`) when all of these hold:

- an open `codex/daily-debt/*` PR exists;
- it has no comment starting `## Debt review` and no commit with a `Review-round:` trailer (a review already owns it);
- no Debt review thread was started today.

## 3. Daily

At the first tick at or after 03:00, start **Issue drain** (`issue-drain.md`) unless it was started today.

## 3a. Weekly

At the first tick at or after 07:00 on Monday, start **Flaky tests** (`flaky-tests.md`) unless it was started today or a PR whose branch starts `flaky/` is open. It sits outside the rotation, so it may add a second maintenance PR that day.

## 3b. Every 6 hours

At the first tick at or after 01:00, 07:00, 13:00 and 19:00, start **Prod triage** (`prod-triage.md`), titled `Prod triage YYYY-MM-DD HH:00` with that slot's hour, unless a thread with that title exists.

## 4. Rotation

At most one maintenance PR a day. At the first tick at or after 07:00, look up today's entry and start it, unless it was started today or its prior work is still open (an open PR matching its branch prefix, or — for issue-only jobs — an open issue carrying its label). With prior work still open, skip the day (backpressure); nothing is queued.

| Day | Job | Doc | Backpressure check |
|-----|-----|-----|--------------------|
| Sunday | Dependency upgrades | `dependency-upgrades.md` | open PR branch starts `deps/weekly-` |
| Monday | Section doctor | `section-doctor/README.md` | open PR branch starts `section-doctor/` |
| Tuesday | Section doctor | `section-doctor/README.md` | open PR branch starts `section-doctor/` |
| Wednesday | Freshness sweep | `freshness-sweep/README.md` | open PR branch starts `freshness-sweep/` |
| Thursday | Section doctor | `section-doctor/README.md` | open PR branch starts `section-doctor/` |
| Friday | Section doctor | `section-doctor/README.md` | open PR branch starts `section-doctor/` |
| Saturday | Drift radar | `drift-radar.md` | open issue labeled `drift-radar` |
| First Saturday of the month | Reality check (instead of Drift radar) | `reality-check.md` | open PR branch starts `reality-check/` |

This table is the single source of truth for schedules; `docs/architecture/maintenance-log.md` has a row only for a job listed here or with its own scheduled task.

## 5. Questions for Peter

At the first tick at or after 07:00, start **Questions for Peter** (`questions-for-peter.md`) unless it was started today. Start it only when something is waiting: the lists in step 1 of that doc are not all empty. This thread is the one place Peter is asked things, so its doc, not this one, says when it speaks to him.

## Changing the schedule

Edit this doc. The dispatcher's scheduled task only says to follow it.
