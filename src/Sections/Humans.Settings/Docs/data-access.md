# Settings — Data Access

## Settings

Folder: `src/Sections/Humans.Settings/Services/`. **DbContext:**
`SettingsDbContext`. `Repository`
(`src/Sections/Humans.Settings/Data/Repository.cs`, implements
`ISettingsRepository`) injects `IDbContextFactory<SettingsDbContext>`
directly. Owns the `settings_system_values` key/value table and `settings_events`, so
consuming sections route through `ISettingsService` instead of touching the
tables from their own repository.

Every table this section owns is named `settings_*` — except `settings_system_values`,
which predates the convention and keeps its name.

### Service (Scoped), behind CachingSettingsService (Singleton)

Repository: `ISettingsRepository` (Singleton over
`IDbContextFactory<SettingsDbContext>`). `CachingSettingsService` serves every
read from one in-memory snapshot and passes every write to `Service` (see below).

The event writes (`SaveEventSettingsAsync`, `ActivateEventSettingsAsync`,
`SaveTimeZoneAsync`) are deliberately **not** on `ISettingsService`: nothing
outside Settings writes them. Each writes one `IAuditLogService` entry
(`SettingsAuditActions.EventSettingsUpdated`) naming the actor. Why the key/value
`SetValueAsync` does stay on the cross-section interface: see `ISettingsService`.

| Table | R/W |
|-------|-----|
| `settings_system_values` | R/W (`GetValueAsync` / `SetValueAsync`, by key; `GetTimeZoneIdAsync` on the cross-section interface and `SaveTimeZoneAsync` on `ISettingsWriteService` for `Event:TimeZoneId`) |
| `settings_events` | R/W (`GetActiveEventSettings` / `GetEventSettingsByIdAsync` / `GetAllEventSettingsAsync` on the cross-section interface; `SaveEventSettingsAsync`, `ActivateEventSettingsAsync` on `ISettingsWriteService`; `CreateActiveEventAsync` on `IEventSettingsSeeding`) |

The table's row rules (one active row, ordered windows, early-entry range,
representable dates, no overlaps) are service-enforced, never DB constraints
(`memory/architecture/db-enforcement-minimal.md`); [`Settings.md`](Settings.md)
states them.

### CachingSettingsService (Singleton, decorator of `ISettingsWriteService`)

No repository. `TrackedCache<int, SettingsSnapshot>` (`Settings.Events`, one row, warmed on startup
as a hosted service) over the keyed inner `Service` (`"settings-inner"`), resolved in a fresh scope
per call. The snapshot holds every `settings_events` row, the timezone id and all key/value pairs, so
`GetValueAsync`, `GetAllValuesAsync`, `GetTimeZoneIdAsync`, `GetRetentionDaysAsync` and the event
reads never reach the database; `GetActiveEventSettings` and `IOrgTimeZone.Zone` read it
synchronously. `Service` calls `ReloadAsync` after each write to replace the snapshot. One instance,
reached through `ISettingsService` for everyone outside the section, the section-internal
`ISettingsWriteService` for the section's own controller and view component, `IEventSettingsSeeding`
for `Humans.Development`'s dashboard seeder, `IOrgTimeZone`, and `ICacheStats`.

Key/value consumers today: `EmailOutboxService` (`IsEmailSendingPaused`),
`DriveActivityMonitorService` (`DriveActivityMonitor:LastRunAt`) and
`WorkgroupDriveFolders` (`Workgroups:RootDriveFolderId`, legacy read fallback
only); well-known keys live in `SettingKeys`.

Shifts resolves the calendar through `EventCalendarResolver`, which wraps this
section's `ISettingsService`. The build window is `[BuildStartOffset, 0)`; its
sub-periods are Shifts' own (`BuildSubPeriod`).
