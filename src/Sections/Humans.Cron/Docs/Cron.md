<!-- freshness:triggers
  src/Sections/Humans.Cron/**
  src/Humans.Base/Interfaces/ICronRunNow.cs
-->
<!-- freshness:flag-on-change
  Jobs with no schedule (ICronRunNow), the overlap rule, the catch-up rule, and the 90-day run history.
-->

# Cron — Section Invariants

Runs the recurring jobs sections contribute through `ISectionJobs`, on their cron schedules, and keeps 90 days of
runs for `/Cron`. It also runs the one-off work sections start through `ICronRunNow`, each piece contributed as a job
with no schedule (design: peterdrier/Humans#2807).

## Concepts

- **Job**: one `RecurringJobDescriptor(Id, JobType, Cron, Description)` a section contributes. Cron reads the list once
  at start-up. The description is a short Markdown explainer shown on `/Cron`.
- **Schedule**: a five-field cron expression in UTC, parsed with Cronos. Empty means no schedule: the job runs only when
  its section starts it.
- **Run**: one execution of a job, started by its schedule, by catch-up after downtime, or by Run now.
- **Job state**: Scheduled, Off ("No schedule"), or Broken (a scheduled job whose type is not an `IRecurringJob`, or
  whose cron does not parse).
- **Cadence**: from a job's runs in the coming week, in org time: Often (more than 7 runs), Daily (one run every day)
  or Weekly (some days). A job with no schedule, or one running less than weekly, has none and shows only under All
  jobs.

## Data Model (`CronDbContext`, history `__EFMigrationsHistory_Cron`)

| Table | Content |
|---|---|
| `cron_runs` | id, job id, trigger (Schedule / CatchUp / RunNow), started at, finished at, result (Running / Succeeded / Failed / Skipped / Interrupted), error type |

The error type is the exception's type name only: exception messages can carry emails and stay in the logs. No
personal data, so no GDPR contributor. Sentinel table: `cron_runs`.

## Routing

- `/Cron` — every contributed job: status, schedule, next run, last run, and Run now for each `IRecurringJob`. Each
  job's description unfolds under its id.
- `/Cron?tab=Daily|Weekly|Often` — agenda views of every scheduled job: daily jobs by time of
  day, weekly jobs by day then time, often jobs with how often they run.
- `/Cron/{id}` — one job and its last 100 runs.
- `POST /Cron/{id}/RunNow` — starts an `IRecurringJob` now, unless it is already running.
- MCP `cron` (`Mcp/CronTool.cs`) — every job in one compact row: state, cron, when it runs in org time ("daily
  04:50", "Mon,Thu 06:15", "every 10 minutes"), last run in UTC ("not yet" before Cron first runs it), its result and
  seconds taken, and failed or interrupted runs in the last 7 days (0 when none). No descriptions.
- MCP `cron_job` — one job with its description, next run and up to 100 runs newest first, or only its failed or
  interrupted runs from the 90 days kept.

Admin page: English only, no localization keys. Linked from the admin nav as "Cron".

## Actors & Roles

| Actor | Capabilities |
|-------|--------------|
| Admin | Read both pages and the MCP tools; Run now. |
| Board | Read both pages and the MCP tools. |
| Any other human | Nothing. |

## Invariants

- One run per job at a time, guarded in process (one server). A scheduled tick that finds its job running is recorded
  as Skipped; a Run now that finds it running does nothing and says so.
- A job that fell due while the app was down runs once at start-up (CatchUp). A job that has never run waits for its
  schedule.
- A run still marked Running at start-up is marked Interrupted: the process it ran in died.
- On shutdown, runs in flight are waited for; a job that stops on the shutdown signal is recorded as Interrupted.
- A failed run is recorded as Failed with its exception type and shows red on `/Cron`. It is not retried before its
  next scheduled time.
- Every run is the system caller named after its job class, never the person who asked for it: a Run now does not
  carry the admin's request into the job.
- Every Run now on `/Cron` writes a `CronJobRunByHand` audit entry naming the admin and the run (a job can delete
  members' data).
- Sections start their own jobs through `ICronRunNow` (Email's urgent mail, the Tickets sync buttons, ticket delivery,
  one Google group's sync, the demo world): the same lock, recorded as a RunNow run. One asked for while the job is
  running waits for it, in memory only: a restart drops what was waiting. `RunAfter` waits a delay first (Google's
  15-minute group sync retry), also in memory only.
- `cron-runs-prune` (daily 03:50 UTC) deletes runs that started more than 90 days ago.
- `Cron:SchedulerEnabled` (default true) turns the schedule off; test hosts turn it off. Run now still works.
- A bad cron or an unresolvable job type is shown Broken on the page; it never stops the app.

## Negative Access Rules

- Board cannot press Run now (`AdminOnly` on the POST; the button is hidden).
- No other role reaches either page or sees the MCP tools (`BoardOrAdmin` on `CronTool`).
- The MCP tools only read: Run now stays on the page.

## Triggers

- Each job's cron schedule; start-up catch-up; Run now.

## Cross-Section Dependencies

- Reads `ISectionJobs` from every section (DI singletons) and resolves each job type from DI. Calls nothing else.

## Architecture

- `CronService` (`ICronService`, internal) starts Run now and audits it, and is the only caller of `ICronRepository`, which owns `cron_runs`.
- `CronJobs` (singleton): the contributed jobs and their state. `CronRunner` (singleton): the per-job lock, one DI
  scope per run, and the run record. `CronScheduler` (hosted, only when the schedule is on): the clock loop and the
  start-up catch-up.
- `cron` health check: unhealthy when the schedule is on and its loop has stopped.
- Public contract: `ICronRunNow` in Base, beside `ISectionJobs`; `CronRunNow` implements it.
