<!-- freshness:triggers
  src/Sections/Humans.Shifts/Services/ShiftManagementService.cs
  src/Sections/Humans.Shifts/Controllers/ShiftsController.cs
  src/Sections/Humans.Shifts/Models/ShiftBrowsePageBuilder.cs
  src/Sections/Humans.Shifts/Controllers/ShiftAdminController.cs
  src/Sections/Humans.Shifts/Views/Shared/_EventRotaRow.cshtml
  src/Sections/Humans.Shifts/Views/Shared/_BuildStrikeRotaTable.cshtml
-->
<!-- freshness:flag-on-change
  Browse signup-list access or signup display on browse/team-admin pages changed.
-->

# 26 — Shift Signup Visibility

Volunteers can see who else is joining a shift, and team coordinators can identify participants while managing their rotas. This is shipped behavior.

## User Stories

### US-1: See who signed up for Event shifts
Inspect the Signed Up column while browsing hourly Event shifts, including upcoming shifts. Distinguish confirmed volunteers from pending requests and open a participant's profile. Coordinators can also inspect participants on the team shift-management page.

### US-2: See who signed up for Build/Strike shifts
Inspect participants for each daily Build/Strike shift, including upcoming days, with wrapping avatar rows for larger groups.

## Functional Contract

[Shifts invariants — signup-list visibility](../Shifts.md#invariants) owns the current all-authenticated-viewers browse policy, team-admin authorization, included signup statuses and avatar presentation. Browse signup access does not grant hidden-rota or admin-only shift access. The temporary policy's status is documented there rather than repeated here.

## Related Features

- [Shift Management](shift-management.md)
- [Coordinator Roles](coordinator-roles.md)
- [Volunteer Tracking](47-volunteer-tracking.md) — a separate restricted reporting page
