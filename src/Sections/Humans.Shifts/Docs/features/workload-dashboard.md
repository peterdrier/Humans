<!-- freshness:triggers
  src/Sections/Humans.Shifts/Services/WorkloadService.cs
  src/Sections/Humans.Shifts/Services/Dtos/WorkloadReport.cs
  src/Sections/Humans.Shifts/Controllers/ShiftWorkloadAdminController.cs
  src/Sections/Humans.Shifts/Views/ShiftWorkloadAdmin/**
-->
<!-- freshness:flag-on-change
  Workload inclusion, shift and role-hour totals, display ordering or report access changed.
-->

# Workload Dashboard

At `/Shifts/Admin/Workload`, Admin, Board and ShiftsAdmin balance the active event by comparing people, departments and rotas. This combines scheduled shift work with current team-role estimates, so operators can spot heavy commitments and staffing gaps.

## User Stories

### US-WL.1: Admin Sees Per-Person Workload
Compare confirmed work and pending requests, with Year-round, Build, Event and Strike hours. Include people holding estimated role work even before the event has any shifts, and re-sort columns to inspect different workloads.

### US-WL.2: Admin Sees Per-Rota Coverage
Find rotas that need more people by comparing planned and filled slots/hours, coverage and pending requests. Include hidden rotas and admin-only shifts for this operational review.

### US-WL.3: Admin Sees Per-Department Roll-Up
Compare each owning team's planned and filled work, including role estimates, while keeping slot coverage specific to shifts. Include teams with role estimates even when they have no event shifts.

### US-WL.4: Shifts Admin Finds Ticket Holders Who Aren't Volunteering
Before and during the event, list the people holding a ticket who have no shift signup and no team role, with their email and whether they have arrived, so volunteer coordinators can reach them and match them to gaps. Camp roles don't count as volunteering. Board can read the workload report but not this contact list.

## Functional Contract

[Shifts invariants](../Shifts.md#invariants) owns shift/role inclusion, hour arithmetic, role-period mapping and default display ordering. [Routing](../Shifts.md#routing) owns the restricted endpoint. The report uses the active event and current role holders; it has no year filter or historical role-assignment projection.

## Related Features

- [Shift Management](shift-management.md)
- [Department Coverage Pies](department-coverage-pies.md) — a volunteer-facing view with different inclusion rules
