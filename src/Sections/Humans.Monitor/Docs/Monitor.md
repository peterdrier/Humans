<!-- freshness:triggers
  src/Sections/Humans.Monitor/**
  src/Humans.Web/Authorization/AuthorizationPolicyExtensions.cs
  src/Sections/Humans.Audit/Views/Audit/_Content.cshtml
  src/Humans.Web/Program.cs
-->
<!-- freshness:flag-on-change
  Monitor's reference set is its whole reason to exist — review the dependency list when any ProjectReference is added.
-->

# Monitor — Section Invariants

Monitor is the detective control over permission changes that Google's service
account did not make. It owns the scan and its triggers; Google owns its sync-log
pages and data.

## Concepts

- **Anomalous permission change** — a grant or revocation on a managed Drive folder made by
  someone other than the service account. Each is written through `IAuditLogService` as
  `GoogleAuditActions.AnomalousPermissionDetected`.
- **Time-window dedup** — a successful configured scan advances
  `DriveActivityMonitor:LastRunAt` through `ISettingsService`; an incomplete or stubbed scan
  does not.

## Actors & Roles

| Route | Policy |
|---|---|
| `POST /Monitor/CheckDriveActivity` | `AdminOnly` |

## Invariants

- Once started, the scan runs independently of the browser request.

- Monitor owns no tables, repository, migrations, resource set, or views.
- People-id resolution stays in `DriveActivityMonitorService`. Each scan owns its lookup
  dictionaries, caching an empty result after a failed Users lookup. Repeated or concurrent
  scans do not share resolution state.
  Directory-first fallback, raw ambiguous ids and cancellation behavior are unchanged.
- `DriveActivityMonitorService` calls other sections only through
  `IGoogleDriveActivityClient`, `ITeamResourceService`, `ISettingsService`,
  `IUserService`, and `IAuditLogService`.
- A service-account change, matched by email or `people/{client_id}`, is never anomalous.
- Scans read active linked Drive folders through `ITeamResourceService`, not Groups or individual Drive files. With no last-run marker, the lookback starts 24 hours before the scan; older activity is outside that initial window.
- Actor resolution tries the Google Directory connector, then Users' Google external-login keys, and retains an unresolved raw person id. Administrator and Google-system actors have explicit labels; `unknown actor` is used when no actor can be identified. The Google connector supplies the service account email and client id from its credentials; Monitor never reads the key itself.
- Each detected change writes `GoogleAuditActions.AnomalousPermissionDetected` against the linked Google resource id, describing actor and permission changes under the `DriveActivityMonitorJob` actor. The manual check uses the same scan and redirects to that action's Audit filter; the toolbar button is Admin-only while Board can read the audit log.

- The last-run marker uses the shared `ToIso8601` formatter and
  `DateFormattingExtensions.Iso8601InstantPattern` parser for seconds-precision UTC values.
  An invalid stored marker fails the scan: the scheduled job logs and rethrows the failure;
  manual requests propagate it. Only a missing marker starts the initial lookback window.
- The last-run marker advances only when every resource was queried and the connector is
  configured. Ordinary resource failures still audit anomalies from the incomplete run.
- Job cancellation propagates from a resource read and is checked between resources and
  before finalization. Cancellation before finalization starts no further resource reads
  and leaves the marker unchanged, so the next run re-reads the interrupted window.
  Once checkpoint finalization starts, it finishes the marker save and anomaly audit
  independently of shutdown. A cancellation from the detached checkpoint dependency remains
  a failure, with the original exception preserved. A dependency cancellation during resource
  reads while the job token remains live is handled as an ordinary resource failure.
- A requested job shutdown logs a warning without an exception and propagates cancellation;
  unexpected failures still log their exception and rethrow.
- When every resource query fails, the service throws so Hangfire records a failed run.
- The manual controller action lets that exception reach the error page, which logs it.

## Negative Access Rules

- A Volunteer **cannot** run the scan: `POST /Monitor/CheckDriveActivity` redirects them to `AccessDeniedPath` (policy on `MonitorController.CheckDriveActivity`, path set in `src/Humans.Web/Program.cs`).

## Triggers

- `DriveActivityMonitorJob` stays internal to the section; registration and scheduling use its runtime type through `ISectionJobs`.

- `DriveActivityMonitorJob` runs hourly.
- `POST /Monitor/CheckDriveActivity` runs the same scan from the Audit Log toolbar.

## Cross-Section Dependencies

| Section | Through |
|---|---|
| Google | `IGoogleDriveActivityClient`, `ITeamResourceService` |
| Audit | `IAuditLogService` (append path, declared in `src/Humans.Base/Audit/IAuditLogService.cs`) |
| Settings | `ISettingsService` |
| Users | `IUserService` |

Google sync history is shown at `/Google/Resource/{id}` and `/Google/Human/{id}` by
Google. Monitor's project references `Humans.Google` whole, because that
section's contracts are a `Contracts/` folder of its project; the call-site rule still limits
Monitor to the interfaces listed above.

## Architecture

**Owning services:** `DriveActivityMonitorService`
**Owned tables:** None — orchestrator over `IGoogleDriveActivityClient`, `ITeamResourceService`, `ISettingsService`, `IUserService`, `IAuditLogService`.
**Status:** (A) Migrated — table-less, no repository or cache.

### Internal scan interface

| Read interface | Methods | Notes |
|---|---:|---|
| `IDriveActivityMonitorService` | `CheckForAnomalousActivityAsync` | Internal to Monitor’s controller and job; no cross-section consumer |
