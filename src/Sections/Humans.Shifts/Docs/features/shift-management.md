<!-- freshness:triggers
  src/Sections/Humans.Shifts/Services/**
  src/Sections/Humans.Shifts/Controllers/ShiftsController.cs
  src/Sections/Humans.Shifts/Controllers/ShiftAdminController.cs
  src/Sections/Humans.Shifts/Controllers/ShiftCopyAdminController.cs
  src/Sections/Humans.Shifts/Views/ShiftCopyAdmin/**
  src/Sections/Humans.Shifts/Controllers/ShiftDashboardController.cs
  src/Sections/Humans.Shifts/Models/ShiftDashboardPageBuilder.cs
  src/Sections/Humans.Shifts/Views/ShiftDashboard/**
  src/Sections/Humans.Shifts/ViewComponents/DashboardShiftsViewComponent.cs
  src/Sections/Humans.Shifts/Views/Shared/Components/DashboardShifts/**
  src/Sections/Humans.Shifts/Domain/**
  src/Sections/Humans.Shifts/Contracts/ShiftsRoles.cs
-->
<!-- freshness:flag-on-change
  Shift setup, signup journeys, dashboard presentation or coordinator capabilities changed.
-->

# Shift Management

Shifts lets coordinators staff multi-day events and volunteers find work across Set-up, Event and Strike. The section owns rotas and signups; Settings owns the event calendar.

## User Stories

### US-25.1: Admin Configures Event
Configure the event calendar at `/Settings#event` and Shifts' browsing switch, sub-periods, volunteer cap and reminder timing at `/Settings#shifts`.

**Copy an earlier plan.** An Admin opens `/Shifts/Admin/Copy` and chooses an earlier source for the active event. The most recent event may be first in the list. The Admin must still select one. An invalid source or missing target leaves the plan untouched.

If one department already has a rota and another is starting from scratch, the first keeps its work. The second gets hidden rotas and eligible shifts, without signups. Check the report for skipped teams and out-of-period shifts. Inactive and system teams do not take part. Department managers check the dates and staffing before publishing. A failed notice leaves the copy in place. Check the saved plan before retrying.

### US-25.2: Coordinator Manages Rotas and Shifts
Create departmental rotas, choose their signup policy, priority and visibility, and enter individual or bulk shifts. Stage a hidden rota before opening it to volunteers, move it to another department, or remove it when deletion is allowed. Saved rota and shift changes, including deletion and bulk generation, leave service-owned audit entries whether made in web forms or MCP. Previews and generation that adds no shifts leave none.

### US-25.3: Volunteer Browses and Signs Up
Find work by department, phase, dates or tags, inspect staffing and participants, and toggle individual days without reloading the page. Use the onboarding shift step for a date-range signup. Receive conflict, capacity or access feedback without losing the displayed row.

### US-25.4: Coordinator Approves/Refuses Signups
Review a pending request and approve or refuse it. A coordinator can also assign a human directly or remove a confirmed assignment. For a range approval, read the outcome by day. Overlap warnings arrive **after the decision is saved**.

For example, Monday conflicts with another confirmed shift but has a free place. Tuesday has filled up. Approval confirms Monday with an overlap warning and refuses Tuesday. Check the saved dates and coordinate with the human about the clash. If every day has filled up, approval reports failure and all those requests are already refused. A notice failure leaves those decisions in place.

### US-25.5: Volunteer Manages Their Shifts
Review upcoming, pending and past commitments on `/Shifts/Mine` and bail from an individual signup or a shared range when allowed. The reusable signup card also shows commitments on the dashboard and authorized human-detail view.

A human trying to leave a Set-up shift after the early-entry deadline can be refused. Check that the commitment is still shown and contact a shift administrator. This restriction is separate from the capacity warning on a pending request.

### US-25.7: Guided Shift Discovery
A Volunteer with no upcoming confirmed or pending signups sees an introduction to the three phases and urgent work when browsing is open. Existing participants see their signup card and recommendations instead; off-season Volunteers see the season-wrapped note.

### US-25.8: Rota Tags and Volunteer Preferences
Coordinators label rotas with shared tags, reusing existing labels or creating one from the department page. Volunteers filter by tags, save preferred tags directly from browse, and recognize matching rotas by their star.

### US-25.6: Post-Event No-Show Tracking
After a shift ends, a coordinator records a confirmed participant's no-show so the participation history reflects what happened.

## Coordinator Dashboard

Use `/Shifts/Dashboard` to compare staffing across departments and phases, inspect pending work and coordinator activity, and view signup/login trends. Drill into a department or rota to find understaffed work. Additional reporting journeys are documented in [Volunteer Tracking](47-volunteer-tracking.md), [Post-Event Stats](post-event-stats.md) and [Workload Dashboard](workload-dashboard.md).

## Functional Contract

[Shifts invariants](../Shifts.md#invariants) owns signup transitions, enrollment and overlap rules, visibility, early-entry restrictions, urgency scoring, dashboard metrics and filters. The same document's [data model](../Shifts.md#data-model), [routing](../Shifts.md#routing) and [access rules](../Shifts.md#negative-access-rules) are authoritative; this spec does not maintain parallel inventories.

## Related Features

- [Day Filter](day-filter.md)
- [Department Coverage Pies](department-coverage-pies.md)
- [Shift Signup Visibility](shift-signup-visibility.md)
- [Shift Preference Wizard](shift-preference-wizard.md)
- [Email a Rota](email-a-rota.md)
- [Coordinator Roles](coordinator-roles.md)
