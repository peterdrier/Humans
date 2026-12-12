<!-- freshness:triggers
  src/Sections/*/Section.cs
  src/Sections/*/Jobs/*Job.cs
  src/Humans.Base/Interfaces/ISectionJobs.cs
  src/Humans.Base/Interfaces/ICronRunNow.cs
  src/Sections/Humans.Cron/**
-->
<!-- freshness:flag-on-change
  Job contribution, Cron's ownership of running jobs, or operator entry points may have changed. Job-specific behavior belongs to the owning section.
-->

# Background Jobs

Scheduled work syncs documents and external resources, sends reminders, maintains membership and performs retention or deletion. Sections own that work end to end; [Cron](../../../src/Sections/Humans.Cron/Docs/Cron.md) runs it, with no central list of job types.

## Operator journey

- Open `/Cron` for the live contributed-job catalog, descriptions, schedules and run history.
- Run a scheduled job by hand through Cron's Run now, or the owning section's manual action where one exists.
- Use section settings for optional schedules and sync modes. A scheduled job being present does not imply every external write is enabled; its owning service applies its settings.
- A failed run shows red on `/Cron` and is not retried before its next scheduled time.

## Contribution contract

An active section implements `ISectionJobs.Jobs(IServiceProvider)` and registers its own job dependencies. It contributes `RecurringJobDescriptor(Id, JobType, Cron, Description)`: a section-first ID, the resolvable job type, cron expression and Markdown description for `/Cron`. JobType may be an interface, as for Teams' system sync. A scheduled job's type is an `IRecurringJob`.

An empty cron means no schedule. A configured-off schedule stays listed that way, and one-off background work (ticket delivery, one Google group's sync, the demo world) is contributed the same way and started by its section through `ICronRunNow`, which runs a lambda on the job type as a run of that job. Nothing is stored before a run starts, so a restart drops runs still waiting.

## Functional owners

| Work | Canonical contract |
|---|---|
| Legal-document publication and consent reminders | [Consent](../../../src/Sections/Humans.Consent/Docs/Consent.md) |
| Consent suspension and account-deletion cascade | [Users](../../../src/Sections/Humans.Users/Docs/Users.md) |
| System-team eligibility and membership sync | [Teams](../../../src/Sections/Humans.Teams/Docs/Teams.md) |
| Workspace reconciliation, sync modes and outbox | [Google](../../../src/Sections/Humans.Google/Docs/Google.md) |
| Drive activity monitoring | [Monitor](../../../src/Sections/Humans.Monitor/Docs/Monitor.md) |
| Grant deadline reminders and delivery markers | [Preapprovals](../../../src/Sections/Humans.Preapprovals/Docs/Preapprovals.md) |
| Shared retention period and contributor pass | [Settings](../../../src/Sections/Humans.Settings/Docs/Settings.md) |

Other contributions are documented in their owning section and listed by `/Cron`. Current job code and its descriptor own schedules, metrics and failure boundaries.
