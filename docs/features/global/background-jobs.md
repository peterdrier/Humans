<!-- freshness:triggers
  src/Humans.Web/Extensions/RecurringJobExtensions.cs
  src/Humans.Web/Program.cs
  src/Sections/*/Section.cs
  src/Sections/*/Jobs/*Job.cs
  src/Humans.Base/Interfaces/ISectionJobs.cs
  src/Humans.Base/Interfaces/CronJobIds.cs
  src/Sections/Humans.Cron/**
-->
<!-- freshness:flag-on-change
  Job contribution, scheduler ownership, startup registration/sweeping or operator entry points may have changed. Job-specific behavior belongs to the owning section.
-->

# Background Jobs

Scheduled work syncs documents and external resources, sends reminders, maintains membership and performs retention or deletion. Sections own that work end to end; Shell composes their schedules without a central list of job types.

## Operator journey

- Open `/Cron` for the live contributed-job catalog, descriptions, schedules and scheduler assignment. It includes jobs still run by Hangfire as well as jobs migrated to Cron.
- Inspect or run Cron-owned jobs through Cron's authorized controls. For jobs still owned by Hangfire, use `/hangfire` or the owning section's manual action where one exists.
- Use section settings for optional schedules and sync modes. A scheduled job being present does not imply every external write is enabled; its owning service applies its settings.
- Diagnose a failed run through its scheduler and owning section. There is no single retry or failure policy common to both schedulers.

## Contribution contract

An active section implements `ISectionJobs.Jobs(IServiceProvider)` and registers its own job dependencies. It contributes `RecurringJobDescriptor(Id, JobType, Cron, Description)`: a section-first ID, the resolvable job type, cron expression and Markdown description for `/Cron`. JobType may be an interface, as for Teams' system sync; its entry point is `ExecuteAsync(CancellationToken)`. Shell's scheduling expression invokes that entry point with CancellationToken.None; scheduler execution supplies its own runtime cancellation behavior.

The contribution is the source of truth for both scheduling and stale-job removal. Read current descriptors rather than keeping a second schedule inventory here. An empty cron means configured off: the descriptor stays in the contributed set, but its stored Hangfire schedule is removed. Opt-in schedules can therefore be turned off without deleting their contribution.

## Scheduler handoff and registration

[Cron](../../../src/Sections/Humans.Cron/Docs/Cron.md) owns the replacement scheduler, run records, manual-run authorization, catch-up and shutdown behavior. `CronJobIds` selects its migrated jobs; Hangfire runs the remaining contributions. Every startup removes the migrated IDs from Hangfire individually so they cannot keep running in both schedulers, even when another registration fails.

`Program.cs` configures Hangfire storage and its dashboard, optionally starts its server (`Hangfire:ServerEnabled`, default true), then calls `UseHumansRecurringJobs`. The health check requires an available server only when that server is enabled. [Admin Shell](../../sections/admin-shell.md) owns dashboard access, including the Development exception.

`UseHumansRecurringJobs` resolves the current host's IRecurringJobManager and JobStorage, rather than process-global statics. It registers each remaining nonempty schedule independently. Registration errors are logged without aborting startup; a failed registration is retried on a later restart.

Only after every registration succeeds does startup remove stored schedules absent from the contributed set. If one fails, the sweep is skipped so it cannot remove an older working schedule. Sweep failures are logged and do not stop startup.

Changing a job ID creates its new schedule and leaves the old one for that sweep; deleting a contribution likewise lets startup remove its old schedule. Jobs re-register on boot. No Hangfire compatibility shim, type remap or migration is needed for moved or renamed job types.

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

Other contributions are documented in their owning section and listed by `/Cron`. Current job code and its descriptor own schedules, retries, metrics and failure boundaries; generic sample jobs or illustrative metric names are not runtime contracts.
