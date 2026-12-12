<!-- freshness:triggers
  src/Sections/Humans.Shifts/Services/VolunteerTrackingService.cs
  src/Sections/Humans.Shifts/Data/ShiftRepository.cs
  src/Sections/Humans.Shifts/Data/VolunteerTrackingRepository.cs
  src/Sections/Humans.Shifts/Controllers/VolunteerTrackingController.cs
  src/Sections/Humans.Shifts/Views/VolunteerTracking/**
  src/Sections/Humans.Shifts/Services/VolunteerTrackingExportService.cs
  src/Sections/Humans.Shifts/Models/VolunteerTrackingXlsxBuilder.cs
  src/Sections/Humans.Shifts/ViewComponents/ProfileShiftsViewComponent.cs
-->
<!-- freshness:flag-on-change
  Build cohorts, cell precedence, coordinator annotations, profile strip or export behavior changed.
-->

# Volunteer Tracking

The restricted `/Shifts/Dashboard/VolunteerTracking` page lets operators find build-schedule gaps and people who declared availability but have not booked build work. It also distinguishes a genuine gap from approved time off or a move to camp set-up.

## User Stories

### US-47.1: A Board member, Admin or Shifts Admin identifies a schedule gap
Scan the build heatmap and gap badges, hide rows without gaps or already marked for camp set-up, and inspect declared-but-unbooked volunteers separately. Open a cell to inspect its commitments and the available operator actions.

### US-47.2: An Admin or Shifts Admin marks the start of camp set-up
Record the day a volunteer joins camp set-up so subsequent days stop appearing as gaps. Move or clear that marker when plans change. Mark or clear an individual day off where the controls permit it, with an optional reason.

## Export and Profile Journeys

A Board member can inspect the heatmap. Board alone cannot change a marker or export it. An Admin or Shifts Admin can export a department, phase, sub-period or custom range. Submitting an incomplete or invalid date range returns a bad request without generating a workbook. Correct the range and try again.

On another human's profile, Admins, Shifts Admins and callers who can manage or approve shifts can see the build strip when data is available. The component omits it on one's own profile. The availability controls use the separate write policy.

## Functional Contract

[Shifts invariants](../Shifts.md#invariants) owns cohort membership, cell precedence, gaps, sort order and export semantics. Its [VolunteerBuildStatus reference](../Shifts.md#volunteerbuildstatus) owns marker/day-off persistence and write rules; [routing](../Shifts.md#routing) owns the read, export and mutation policies. The profile strip has its own projection and is not the tracking page's cohort filter.

## Related Features

- [Shift Management](shift-management.md)
- [Shift Signup Visibility](shift-signup-visibility.md) — browse visibility does not grant tracking access
- [Event Participation](../../../Humans.Tickets/Docs/features/event-participation.md)
