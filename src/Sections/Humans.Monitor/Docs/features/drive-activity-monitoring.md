<!-- freshness:triggers
  src/Sections/Humans.Monitor/Services/DriveActivityMonitorService.cs
  src/Sections/Humans.Monitor/Jobs/DriveActivityMonitorJob.cs
  src/Sections/Humans.Monitor/Section.cs
  src/Sections/Humans.Monitor/Controllers/MonitorController.cs
  src/Sections/Humans.Google/Services/Workspace/GoogleDriveActivityClient.cs
  src/Sections/Humans.Audit/Section.cs
  src/Sections/Humans.Audit/Controllers/AuditController.cs
  src/Sections/Humans.Audit/Views/Audit/Index.cshtml
  src/Sections/Humans.Audit/Views/Audit/_Content.cshtml
  src/Sections/Humans.Audit/Domain/AuditLogEntry.cs
-->
<!-- freshness:flag-on-change
  Drive Activity API integration, anomalous-permission detection, and audit-log filter UI — review when DriveActivityMonitorService, its job, or the audit-log views change.
-->

# F-13: Drive Activity Monitoring

Permission changes made outside Humans' service account need investigation. Monitor makes those changes visible through the audit trail; [Monitor.md](../Monitor.md) owns scan scope, checkpoints, identity resolution and failure handling. [Audit.md](../../../Humans.Audit/Docs/Audit.md) owns the log's display, filters and access.

## User Stories

### US-13.1: Detect external permission changes

As an operator, I want the hourly scan to record permission changes on managed Drive folders that were not initiated by the service account, so I can investigate the actor, resource and access change.

### US-13.2: Run a check on demand

As an Admin, I trigger Check Drive Activity Now from the audit toolbar and see its outcome in the filtered log, so I can investigate without waiting for the scheduled scan. Board readers can inspect the log without running the check.

### US-13.3: Review anomalous activity

As a Board member or Admin, I use the audit log's anomaly filter, count and highlighted entries to find external permission changes and inspect the recorded details.

## Related Features

[Google resource integration](../../../Humans.Google/Docs/features/google-integration.md) describes managed access and reconciliation. Group membership is reconciled there; it is outside this Drive-activity scan.
