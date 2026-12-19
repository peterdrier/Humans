# EarlyEntry — Authorization

| Controller | Scope | Roles | Source |
|---|---|---|---|
| `EarlyEntryRosterController` | Class | `Admin, Board, EarlyEntryAdmin, TeamsAdmin`, and any system role Admin ticks `EarlyEntry.View` or `EarlyEntry.Manage` onto | `EarlyEntryPolicies.Roster` — the system-wide permission `EarlyEntry.View` (`AdminRoles: [Board, EarlyEntryAdmin]`; Teams' `EarlyEntry.Manage`, held everywhere, includes it), checked by Permissions' `PermissionHandler` |
| `EarlyEntryRosterController` | `Xlsx` | `Admin, EarlyEntryAdmin` | `EarlyEntryPolicies.Manage` |
