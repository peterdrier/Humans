# EarlyEntry — Authorization

| Controller | Scope | Roles | Source |
|---|---|---|---|
| `EarlyEntryRosterController` | Class | `Admin, Board, EarlyEntryAdmin`, and any system role Admin ticks `EarlyEntry.Roster` onto | `EarlyEntryPolicies.Roster` — the system-wide permission `EarlyEntry.Roster` (`AdminRoles: [Board, EarlyEntryAdmin]`), checked by Permissions' `PermissionHandler` |
| `EarlyEntryRosterController` | `Xlsx` | `Admin, EarlyEntryAdmin` | `EarlyEntryPolicies.Manage` |
