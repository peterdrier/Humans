<!-- freshness:triggers
  src/Humans.Web/Extensions/RecurringJobExtensions.cs
  src/Sections/*/Section.cs
  src/Sections/*/Jobs/*Job.cs
  src/Humans.Base/Interfaces/ISectionJobs.cs
  src/Humans.Base/Interfaces/CronJobIds.cs
-->
<!-- freshness:flag-on-change
  Job catalog, schedules, sync-mode gating, and per-job process descriptions — review whenever a job is added, removed, renamed, or has its schedule/behavior changed.
-->

# Background Jobs

## Business Context

Several system operations need to run automatically without user interaction: syncing legal documents from GitHub, sending compliance reminders, enforcing membership rules, and maintaining system team membership. Two schedulers run them while Hangfire is being replaced: the Cron section (`/Cron`, [`Cron.md`](../../../src/Sections/Humans.Cron/Docs/Cron.md)) runs the job ids listed in `CronJobIds`, and Hangfire runs every other job. Each job runs in exactly one of them. Jobs move to Cron in batches; the last batch deletes Hangfire.

## Job Overview

| Job | Schedule | Purpose |
|-----|----------|---------|
| SyncLegalDocumentsJob | Daily 4 AM | Sync docs from GitHub |
| SendReConsentReminderJob | Daily | Remind about missing consents |
| SuspendNonCompliantMembersJob | Daily 4:30 AM | Enforce compliance deadlines |
| ProcessAccountDeletionsJob | Daily | Process account deletion requests |
| TermRenewalReminderJob | Weekly (Mon 5:00 AM) | Notify humans with approaching Colaborador/Asociado term expiry |
| MembershipTierExpiryJob | Daily 00:05 UTC | Downgrade Colaborador/Asociado tiers whose term lapsed (to another in-term tier, else Volunteer), one `TierDowngraded` audit each |
| AssemblyVoteLapseJob | Hourly | Close assembly votes past their announced deadline and send the T-24h ballot reminder to unvoted roster members |
| ProcessEmailOutboxJob | Frequent | Send emails queued in the outbox table |
| CleanupEmailOutboxJob | Weekly (Sun 3:00 AM) (Cron) | `email-outbox-cleanup`: delete sent outbox messages older than 120 days (`Email:OutboxRetentionDays`) |
| ProcessGoogleSyncOutboxJob | Frequent | Process Google sync outbox (add/remove from Groups and Drive) |
| TicketSyncJob | Every 15 min (configurable) | Sync ticket orders from the ticket vendor; skipped while the scheduled sync is turned off on `/Settings#tickets` |
| TicketCheckoutReconcileJob | Every 5 minutes | `tickets-checkout-reconcile`: reconcile open checkout orders whose webhook never arrived |
| TicketReconJob | Daily 4:30 AM | `tickets-checkout-recon`: read-only financial check of every ticketing platform in use against Humans' orders; mails what is out of balance to the ticketing team |
| TicketResaleRefundJob | Daily 7:00 PM UTC | `tickets-resale-refund-batch`: refund each holder whose ticket sold in resale once the buyer's order has held; one audit row per event |
| TicketEventErasureJob | Daily 5:00 AM | `tickets-event-erasure`: erase each event's personal data at its ticketing platform once the post-event hold has passed |
| TicketingBudgetSyncJob | Daily 4:30 AM | Materialize weekly ticket actuals into budget line items |
| SendSurveyReminderJob | Daily 9:00 AM | Send 7-day reminder to survey invitees who haven't responded |
| CleanupNotificationsJob | Daily 4:30 AM (Cron) | `notifications-cleanup`: delete resolved (>7 days), stale informational (>30 days), and retired-source unresolved notifications |
| CleanupIssuesJob | Daily 5:00 AM (Cron) | `issues-cleanup`: Purge issues that entered a terminal state (Resolved/WontFix/Duplicate) at least 6 months ago, plus their screenshot directories |
| SystemTeamSyncJob | Hourly | Sync system team membership + Google permissions |
| GoogleResourceReconciliationJob | Daily 3:00 AM | Full Google resource reconciliation |
| DriveActivityMonitorJob | Hourly | Check Drive Activity API for anomalous permission changes |
| HoldedExpenseOutboxJob | Every 5 minutes | Drain the Holded expense outbox: push approved expense reports to Holded as purchase documents |
| HoldedSyncJob | Daily 3:00 AM | `holded-sync` (Holded): the full purchase-document pull (the mirror Finance attributes to budget categories), then a trailing 45-day sweep of the full daybook ledger — every account, not just creditors — followed by per-account reconciliation (full-history backfill only on a cold cache or via the on-demand `POST /Holded/FullSync`) |
| StripeMirrorSyncJob | Daily 3:30 AM | `stripe-mirror-sync` (Stripe): sweep the Stripe accounts into the local mirror; skips with an info log when no key is configured, fails when any account's sweep fails |
| PleoSyncJob | Daily 3:15 AM | `pleo-sync` (Pleo): full sweep of Pleo entries, chart, cardholders and balance into the mirror; skips with an info log when `PLEO_API_KEY`/`PLEO_COMPANY_ID` are unset |
| ExpenseReconJob | Daily 3:30 AM | `expense-recon` (Finance): after the doc sync and the ledger sweep, recompute the expense-report vs Holded reconciliation report from the local mirrors and log its problem and warning totals (the report itself is `/Finance/ExpenseRecon`) |
| RetentionPeriodJob | Daily 3:40 AM (Cron) | `settings-retention-period` (Settings): asks every `IRetentionPeriodContributor` (temporary audit entries, camp polygon history, gate scans, Google sync log, Holded API calls) to delete rows older than the app-wide retention period (`/Settings#retention`, default 365 days), and audits each count |
| AgentConversationRetentionJob | Daily 3:15 AM (Cron) | `agent-conversation-retention`: purge agent conversations past the retention window |
| BackdoorOAuthPruneJob | Daily 3:40 AM (Cron) | `backdoor-oauth-prune` (Backdoor): delete expired, spent and revoked sign-in tokens and connections that no longer work |
| MailerLiteAudienceSyncJob | Opt-in; no default schedule | Sync all MailerLite audiences. Always contributed, scheduled only when `MailerLite:AudienceSyncCron` is set to a cron expression; the setting ships empty, so by default syncing is on demand via the `/MailerLite/Admin` "Push Now" button |
| WorkgroupRhythmJob | Daily 6:00 AM | Workgroups' daily reporting-rhythm pass (design §13) |
| PreapprovalRemindersJob | Daily 5:00 AM | `preapprovals-reminders`: 14-day and 3-day claim-deadline reminders to Open pre-approval holders, each recorded once per `(grant, kind, deadline)` in `preapproval_sent_reminders`; never changes a grant |
| CronRunsPruneJob | Daily 3:50 AM (Cron) | `cron-runs-prune` (Cron): delete Cron's run history older than 90 days |
| SepaBankBookingJob | Every 2 hours at :17 | `sepa-bank-booking`: the SEPA bank-line sweep — book the transfers whose Sabadell line has landed and retry pending reconciles |

> **Note:** `SystemTeamSyncJob` and `GoogleResourceReconciliationJob` were historically disabled by default because they modify Google Shared Drive and Group permissions; both are now registered as normal scheduled jobs (`teams-system-sync` hourly, `google-resource-reconciliation` daily at 03:00) in `RecurringJobExtensions.UseHumansRecurringJobs`. `GoogleResourceReconciliationJob` still no-ops per service when that service's sync mode is `None` (configured at `/Settings#google-sync`). The manual "Sync Now" button at `/Google/Sync` remains available for on-demand runs. `SendAdminDailyDigestJob` / `SendBoardDailyDigestJob` have been retired and their job types no longer exist; deleting a job needs no cleanup step, because startup removes every stored Hangfire schedule that is not in the roll-call.

## Job Details

### SyncLegalDocumentsJob

**Purpose**: Keep legal documents synchronized with the canonical GitHub repository.

**Schedule**: Daily at 4:00 AM

**Process**:
```
1. Connect to GitHub API
2. For each configured document path:
   a. Fetch current commit SHA
   b. Compare with stored SHA
   c. If different:
      - Parse document content (ES/EN)
      - Create new DocumentVersion
      - Update LegalDocument.CurrentCommitSha
3. For each new version of a required document:
   a. Notify the active members of the document's team (a re-consent notice
      when the version requires re-consent, a published notice when the
      document is new), grouped by preferred language
   b. Email each of those members once, listing every required document
      they still have to sign
   c. Log summary of updates and notifications
```

**Triggers**:
- New document versions requiring re-consent
- Notifications to the document's team members, linking to `/Consent`
- Status changes for non-compliant members

**Error Handling**:
- GitHub API failures: Retry with backoff
- Parse failures: Log and skip, alert admin
- Partial sync: Continue with remaining docs
- A failed notification dispatch is logged and does not fail the sync

---

### SendReConsentReminderJob

**Purpose**: Notify members who have missing required consents before enforcement deadlines.

**Schedule**: Daily at 4:00 AM (30 minutes before `SuspendNonCompliantMembersJob`)

**Process**:
```
1. Get all users with active roles
2. For each user:
   a. Check for missing required consents
   b. If missing and reminder not sent recently:
      - Calculate days until deadline
      - Select appropriate email template
      - Queue email notification
      - Update last reminder timestamp
3. Log reminder summary
```

**Reminder Timeline**:
```
Day 0:  Document updated (or user becomes active)
Day 1:  First reminder: "Action required"
Day 7:  Second reminder: "One week remaining"
Day 14: Final warning: "Urgent action needed"
Day 30: Suspension (handled by SuspendJob)
```

**Email Content**:
- List of documents needing consent
- Direct links to consent pages
- Deadline date
- Consequences of non-compliance

---

### SuspendNonCompliantMembersJob

**Purpose**: Automatically set members to Inactive status and revoke access when they exceed the consent grace period.

**Schedule**: Daily at 4:30 AM

**Process**:
```
1. Get all users with:
   - Active role assignments
   - Missing required consents
   - Grace period exceeded (e.g. >7 days since update)
2. For each user:
   a. Send suspension notice email
   b. Explicitly revoke access to all Google Drive folders and Groups
   c. Log action with reason
3. Generate compliance report
```

**Safeguards**:
- Only affects users with active roles (not already None)
- Never automatically sets IsSuspended (admin-only)
- Logs all actions for audit
- Access automatically restored by ConsentController when signed

---

### ProcessAccountDeletionsJob

**Purpose**: Anonymize accounts where the 30-day GDPR deletion grace period has expired.

**Schedule**: Daily

**Process**:
```
1. Find users where DeletionScheduledFor <= now
2. Skip (and push the deletion date out to the post-event hold) any user who has
   taken a ticket since the request, whose event's hold has not yet passed; audited
3. For each remaining user, oldest merge-chain id first and the survivor last:
   a. Run the GDPR Article 17 erasure fan-out (IGdprService.EraseForUserAsync) —
      every section with user-scoped data erases or anonymizes its own tables;
      see GDPR Data Export for the contributor roster and per-section retention
   b. Audit log: AccountAnonymized (subject is the user id only — the audit log
      survives erasure, so the entry never names the human)
   c. Send a confirmation email to the original address (DoNotPersist — no outbox row)
4. A contributor failure aborts that user's cascade; the deletion markers stay set
   so the whole cascade retries the next day. One user's failure does not stop the run.
```

**Google deprovisioning**: Not handled by this job. Team membership endings (part of the fan-out) are picked up by the normal sync jobs (`SystemTeamSyncJob` / `GoogleResourceReconciliationJob`), which remove the corresponding Google Group memberships and Shared Drive permissions. This keeps deprovisioning on the same code path as any other team departure.

**Preserved for audit trail**: what each section keeps after erasure — and its lawful basis — is declared per contributor in [GDPR Data Export](gdpr-export.md#right-to-deletion-article-17), the single source of truth. Append-only entities (consent records, audit log, and similar) are never deleted; foreign keys are nulled or re-pointed at the anonymized user.

See [Profiles — Account Deletion](../../../src/Sections/Humans.Users/Docs/features/profiles.md#account-deletion-right-to-erasure) for the full user-facing workflow.

---

### SystemTeamSyncJob

**Purpose**: Maintain automatic membership for the three system teams based on eligibility criteria. Also syncs Google Shared Drive and Group permissions for each membership change.

**Schedule**: Hourly (Hangfire recurring job `teams-system-sync`). Can also be triggered manually via the "Sync System Teams" button on the Google overview page (`/Google`).

**Inline Triggers**: After the name-only access switch, the consent-write and CC-clear paths no longer fire a per-user Volunteers sync — admission is reconciled by the scheduled `SyncVolunteersTeamAsync` pass (eventually consistent), and access never depended on Volunteers membership. `SyncVolunteersMembershipForUserAsync(userId)` (single-user, no effect on other members) remains available and is still triggered by per-user lifecycle events (e.g. role/lead changes via the other system-team paths).

**Process**:
```
1. SyncVolunteersTeamAsync()
   - Eligible: HasRequiredNameFields (legal name entered), !IsSuspended, not rejected (Consent's review), with all required Volunteers-team consents — i.e. NAME + CONSENTS
   - Add: New eligible users
   - Remove: Users who lost eligibility (suspended, rejected, or consent lapsed)
   - (The Consent review's Status and IsApproved are CC audit annotations; not consulted)

2. SyncCoordinatorsTeamAsync()
   - Eligible: Users who are Coordinator of any user-created team + Coordinators-team consents
   - Add: New coordinators
   - Remove: Users who are no longer coordinator anywhere

3. For each membership change:
   - Update Google resource permissions
   - Log change for audit
```

**System Teams**:
| Team | Eligibility Criteria |
|------|---------------------|
| Volunteers | HasRequiredNameFields AND !IsSuspended AND !review.IsRejected AND HasAllRequiredConsentsForTeam(Volunteers) — name + consents (ConsentCheckStatus/IsApproved not consulted) |
| Coordinators | TeamMember.Role = Coordinator (non-system teams) AND HasAllRequiredConsentsForTeam(Coordinators) |
| Board | RoleAssignment.RoleName = "Board" AND active AND HasAllRequiredConsentsForTeam(Board) |

**Single-User Sync**: `SyncVolunteersMembershipForUserAsync(userId)` evaluates one user against the Volunteers team criteria and adds or removes them without affecting other members. After the name-only access switch the consent-submit and CC-clear paths no longer call it, so Volunteers admission is reconciled by the scheduled `SyncVolunteersTeamAsync` pass (eventually consistent); app access never depended on Volunteers membership. The per-user method remains available for lifecycle events that route through `SyncMembershipForUserAsync`.

---

### GoogleResourceReconciliationJob

**Purpose**: Full reconciliation of all Google resources (Shared Drive folders + Groups) with the expected state from the database. Reads per-service sync mode from the `google_sync_service_settings` table to determine what actions to take.

**Schedule**: Daily at 3:00 AM (Hangfire recurring job `google-resource-reconciliation`)

**Process**:
```
1. Skip the run without Google credentials.
2. Reconcile Drive claims through IGoogleDriveSync.ReconcileAllAsync(Execute).
3. Reconcile Group claims through IGoogleGroupSync.ReconcileAllAsync(Execute).
   Each owner applies its stored SyncMode and reports per-resource errors.
4. Update Drive folder paths and enforce inherited-access restrictions.
5. Check Group settings and remediate reported drift.
   Phases isolate failures and report one accumulated summary; shutdown propagates
   after reporting the outcomes already recorded.
```

**Sync modes** (configured at `/Settings#google-sync` by Admin users):
| Mode | Behavior |
|------|----------|
| `None` | Job skips this service entirely |
| `AddOnly` | Only adds missing members — never removes |
| `AddAndRemove` | Full sync: adds missing + removes extra members |

**Group settings drift check + auto-remediation**: After membership reconciliation, the job checks all active Google Groups for settings drift (e.g., someone changed WhoCanPost in Google Admin). When drift is found, settings are automatically reapplied via `RemediateGroupSettingsAsync` and each remediation is audit-logged. Per-group remediation failures are logged but do not abort the check phase. Respects the GoogleGroups sync mode: skipped entirely if set to None.

> Runs on its normal daily schedule; use manual "Sync Now" at `/Google/Sync` for an immediate run, or configure per-service sync modes at `/Settings#google-sync`.

## Hangfire Configuration

### Registration (Program.cs)

`Program.cs` only configures the Hangfire server itself — storage and the dashboard — and calls `app.UseHumansRecurringJobs()` at startup:

```csharp
builder.Services.AddHangfire((sp, config) => config
    .SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
    .UseSimpleAssemblyNameTypeSerializer()
    .UseRecommendedSerializerSettings()
    .UsePostgreSqlStorage(options =>
        options.UseNpgsqlConnection(connectionString)));

builder.Services.AddHangfireServer();
// ...
app.UseHumansRecurringJobs();
```

There is no central roll-call and no `AddScoped<...Job>()` list in `Program.cs`. Each section implements `ISectionJobs.Jobs(IServiceProvider)`, yielding a `RecurringJobDescriptor(Id, JobType, Cron)` per job it owns — job types are DI-registered by that section's own `Section.cs`, not by Shell. `RecurringJobExtensions.ContributedJobs` discovers every `ISectionJobs` implementation and flattens their descriptors into the one set Shell schedules and sweeps:

```csharp
// src/Sections/Humans.Consent/Section.cs
public sealed class Section : SectionBase, ISectionJobs
{
    // Register(...) elsewhere in the file

    IEnumerable<RecurringJobDescriptor> ISectionJobs.Jobs(IServiceProvider services)
    {
        yield return new RecurringJobDescriptor(
            "consent-reconsent-reminders", typeof(SendReConsentReminderJob), "0 4 * * *");
        yield return new RecurringJobDescriptor(
            "consent-legal-document-sync", typeof(SyncLegalDocumentsJob), "0 4 * * *");
    }
}
```

Job ids are section-first (`consent-legal-document-sync`, `issues-cleanup`, `tickets-vendor-sync`) so the owning section is obvious from the id alone. Ids are stored in Hangfire and must never change — a rename is a new job plus a swept-away old one.

Startup skips every id in `CronJobIds` (and removes any stored Hangfire schedule for it, so a moved job never runs twice), schedules every other contributed job, and then deletes any stored Hangfire schedule whose id is not in the contributed set (skipped if any job failed to register, since a stale entry might be the only working copy of a schedule that couldn't be rewritten). Renaming or deleting a job therefore needs nothing beyond editing its section's `ISectionJobs.Jobs` — the old entry goes away on the next boot, taking its dashboard history with it. An opt-in job (empty `Cron`) keeps its place in the contributed set even when its schedule is switched off, so turning one off never gets it swept away; `RecurringJob.RemoveIfExists` drops any stored schedule left from when it was on.

### Dashboard
- URL: `/hangfire`
- Authorization: Admin and Board (`HangfireAuthorizationFilter`); read-only for everyone but Admin
- Features: Job status, retry failed jobs, trigger manual runs

## Job Implementation Pattern

All jobs follow this pattern:
```csharp
public class ExampleJob
{
    private readonly ILogger<ExampleJob> _logger;
    private readonly IClock _clock;
    // ... dependencies

    public async Task ExecuteAsync(CancellationToken ct = default)
    {
        _logger.LogInformation("Starting job at {Time}",
            _clock.GetCurrentInstant());

        try
        {
            // Job logic here
            await DoWorkAsync(ct);

            _logger.LogInformation("Completed job successfully");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in job");
            throw; // Let Hangfire handle retry
        }
    }
}
```

## Error Handling & Retries

### Hangfire Automatic Retries
- Default: 10 retries with exponential backoff
- Visible in dashboard with error details
- Failed jobs moved to "Failed" queue after all retries

### Custom Retry Logic
```csharp
[AutomaticRetry(Attempts = 3)]
public async Task ExecuteAsync(...)
{
    // Job with custom retry count
}
```

### Error Notification
- Critical job failures logged to Serilog
- Can be routed to Slack/email via Serilog sinks
- Dashboard shows failed job details

## Monitoring

### Metrics (via OpenTelemetry)
- `hangfire_jobs_processed_total` - Counter by job type
- `hangfire_jobs_failed_total` - Counter by job type
- `hangfire_job_duration_seconds` - Histogram

### Health Check
```csharp
builder.Services.AddHealthChecks()
    .AddHangfire(options =>
        options.MinimumAvailableServers = 1,
        name: "hangfire");
```

### Alerts
- No Hangfire server available
- Job failure rate > threshold
- Queue backlog growing

## Testing Jobs

### Unit Testing
```csharp
[Fact]
public async Task SyncJob_ShouldAddNewMembers()
{
    // Arrange: Mock dependencies
    var dbContext = CreateTestDbContext();
    var job = new SystemTeamSyncJob(dbContext, ...);

    // Act
    await job.SyncVolunteersTeamAsync();

    // Assert
    var team = await dbContext.Teams
        .Include(t => t.Members)
        .FirstAsync(t => t.SystemTeamType == SystemTeamType.Volunteers);
    Assert.Contains(team.Members, m => m.UserId == expectedUserId);
}
```

### Manual Trigger
Via Hangfire dashboard or:
```csharp
BackgroundJob.Enqueue<SystemTeamSyncJob>(
    job => job.ExecuteAsync(CancellationToken.None));
```

## Related Features

- [Legal Documents & Consent](../../../src/Sections/Humans.Consent/Docs/features/legal-documents-consent.md) - Document sync job
- [Volunteer Status](../../../src/Sections/Humans.Onboarding/Docs/features/volunteer-status.md) - Compliance jobs
- [Teams](../../../src/Sections/Humans.Teams/Docs/features/Teams-feature.md) - System team sync
- [Google](../../../src/Sections/Humans.Google/Docs/features/google-integration.md) - Resource provisioning job
- [Drive Activity Monitoring](../../../src/Sections/Humans.Monitor/Docs/features/drive-activity-monitoring.md) - Anomalous permission detection
