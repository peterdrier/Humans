# Shifts — Authorization

| Controller | Scope | Roles | Source |
|---|---|---|---|
| `ShiftsController` | Class | `[Authorize]` (authenticated) | — |
| `ShiftsController.ToggleDay` | Action | `[Authorize]` inherited (`[HttpPost("ToggleDay")]`, `[ValidateAntiForgeryToken]`) | — (self-service day-rota toggle; the name gate short-circuits) |
| `ShiftsController.Summary` / `SummaryTeam` / `SummaryRota` | Action | `Admin, Board, ShiftsAdmin` OR any team manager/coordinator | `ShiftsPolicies.DepartmentRead` (read-only Shift Summary by Camp at `/Shifts/Summary`) |
| `ShiftsController.Settings` (POST; the read side is the `/Settings#shifts` tab) | Action | `Admin` | `PolicyNames.AdminOnly` |
| `ShiftCopyAdminController` | Class | `Admin` | `PolicyNames.AdminOnly` for GET and POST `/Shifts/Admin/Copy` |
| `ShiftAdminController` | Class | `[Authorize]` (authenticated) | Coordinator checks at runtime via `HumansTeamControllerBase` |
| `ShiftAdminController.Index` | In-method | Department managers and approvers, or `ShiftsPolicies.Read` (Board) read-only | `ShiftsPolicies.Read` as a read-only fallback |
| `ShiftAdminController.MoveRota` | Action | `Admin, ShiftsAdmin` | `ShiftsPolicies.ManageVolunteers` |
| `ShiftDashboardController` | Class | `Admin, Board, ShiftsAdmin` OR any team manager/coordinator (custom handler) | `ShiftsPolicies.DepartmentRead` |
| `ShiftDashboardController.PostEventStats` | Action | `Admin, Board, ShiftsAdmin` | `ShiftsPolicies.Read` |
| `ShiftDashboardController.SearchVolunteers` | Action | `Admin, ShiftsAdmin` | `ShiftsPolicies.Manage` |
| `ShiftDashboardController.Voluntell` | Action | `Admin, ShiftsAdmin` | `ShiftsPolicies.Manage` |
| `ShiftWorkloadAdminController` | Class | `Admin, Board, ShiftsAdmin` | `ShiftsPolicies.Read` |
| `VolunteerTrackingController` | Class | `Admin, Board, ShiftsAdmin` | `ShiftsPolicies.Read`; `ExportXlsx` carries `ShiftsPolicies.Manage` (`Admin, ShiftsAdmin`) |
| `VolunteerTrackingController.SetCampSetup` / `ClearCampSetup` / `SetDayOff` / `ClearDayOff` / `SetAvailabilityDay` / `ClearAvailabilityDay` | Action | `Admin, ShiftsAdmin` | `ShiftsPolicies.ManageVolunteers` |
| `ShiftProfileController` (`[Route("Shifts")]`) | Class | `[Authorize]` (authenticated) | — (`ShiftInfo` GET/POST, the self-service shift-info panel embedded on the profile page) |

`EarlyEntryRosterController` lives in `Humans.EarlyEntry` — see that section's authorization doc.

## MCP

`ShiftsManagerPolicy` uses `ShiftsManagerHandler` for `ShiftsManagerRequirement` in [the policy source](../Authorization/ShiftsManagerPolicy.cs). Discovery requires a user id and `Shifts.Manage` on at least one non-system team. The target checks below still apply.

- `shifts` uses the browse name and opening gates, including the existing-signup exception. Browsers with any shift manage or approve permission see the same restricted rows as in the browser. Practical instructions and empty rotas require the department planning view, available with that team's manage or approve permission or `ShiftsPolicies.Read`.
- `shift_manage` is discoverable with `Shifts.Manage` on a non-system team. Every call checks that permission against the selected non-system team, then resolves the rota inside that team and active event and any shift inside the rota. Board or approval rights alone never authorize writes.

## Resource-Based Authorization Handler

| Handler | Requirement | Resource | Path |
|---|---|---|---|
| `IsAnyTeamManagerOrCoordinatorHandler` | `IsAnyTeamManagerOrCoordinatorRequirement` | none (role claims, then `IShiftService.CanManageOrApproveAnyShiftsAsync` for the caller) | `Authorization/IsAnyTeamManagerOrCoordinatorHandler.cs` (registered in the section's own `Section.cs` DI; backs `ShiftsPolicies.DepartmentRead`) |
