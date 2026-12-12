# Copy last event's rotas and shifts into the new event

> **Historical proposal · checked 2026-12-12.** The [Admin copy page](../../../src/Sections/Humans.Shifts/Controllers/ShiftCopyAdminController.cs) requires a source choice. See [Shifts](../../../src/Sections/Humans.Shifts/Docs/Shifts.md) for current exclusions and publication.

Issue: nobodies-collective/Humans#1312

## Why

Every year department leads rebuild their rotas and shifts by hand once the new event is active, though most
departments run nearly the same rotas each year. An Admin should be able to carry last year's work over in one
action, so leads start from a draft and only adjust.

## Goals

- An Admin copies every department's rotas and shifts from a past event into the active event in one action.
- Copies land on the matching days of the new event and start hidden from volunteers.
- Each affected team's coordinators get a "your shifts are ready" notice.
- Leads, Shifts admins and Admins publish rotas with the existing Show toggle.
- Admins can see which departments have published, so they know who to nudge.

## Non-goals

- Tracking whether shifts are filled — the staffing dashboard covers that.
- Copying anything about people: signups, availability, day-offs, volunteer profiles, tag preferences.
- Automatic copy when the event is activated (rejected; see Approaches).
- Opening shift browsing — that stays a separate Admin switch.

## Anti-goals

- Overwriting work a lead already did in the new event.
- Volunteers seeing copied rotas before a lead publishes them.
- A copy that leaves no trace in the audit log.

## How it works today

- `Rota` belongs to an event (`EventSettingsId`) and a team (`TeamId`); fields: `Name`, `Description`, `Priority`,
  `Policy`, `Period`, `PracticalInfo`, `IsVisibleToVolunteers`, plus many-to-many `Tags` (global `ShiftTag` rows).
- `Shift` stores `DayOffset` relative to gate opening, plus `StartTime`, `Duration`, `IsAllDay`, `MinVolunteers`,
  `MaxVolunteers`, `AdminOnly`, `Description`. Offsets make the copy date-relative for free.
- Shifts' per-event knob row (`EventSettings`, keyed by the Settings event id) holds `IsShiftBrowsingOpen` and the four
  `SubPeriod*Start` offsets. It is created on demand with defaults.
- `ISettingsService.GetAllEventSettingsAsync` lists every event; `EventCalendarResolver` resolves a calendar by id.
- All rotas for all events sit in the singleton rota cache (`CachingShiftService` / `IShiftRotaRows`). Writes through the
  decorated management interface refresh the touched rotas.
- `ShiftSignupService.SendCoordinatorNoticeAsync` sends a per-culture inbox notice to a team's members with
  `TeamMemberRole.Coordinator`, linking to `/Shifts?departmentId={teamId}`.
- `POST /Teams/{slug}/Shifts/Rotas/{rotaId}/ToggleVisibility` already lets coordinators, ShiftsAdmin and Admin
  publish a rota.

## Approaches

1. **Copy step inside Shifts (chosen).** A new method on the internal management service reads the source event's rotas
   from the cache and writes the copies in one repository save; a new admin page drives it. Exact copy, one audit entry
   per department, no schema change, no new public contract.
2. **Loop the existing generators per rota.** Rejected: generators rebuild regular patterns, so hand-edited shifts are
   lost, and each call audits separately.
3. **Spreadsheet export/import.** Rejected: far more to build, and leads would edit offline instead of on the Shifts pages
   they already use.
4. **Auto-copy on event activation.** Rejected by the user: activating the wrong event or before dates are final would
   copy at the wrong moment, and activation belongs to Settings, which would have to call into Shifts.

## Design

### Trigger and page

- New page `GET /Shifts/Admin/Copy`, Admin only, linked from the Shifts admin area.
- While the active event has no rotas, the Shifts admin pages show a reminder linking to it.
- The page offers a source-event picker (earlier events, newest first, nothing preselected: an organisation running
  two events a year copies the fall event from last fall, not from the spring) and a **Copy** button
  (`POST /Shifts/Admin/Copy`).
- After a copy, the page shows the result: departments copied with rota/shift counts, departments skipped and why, and
  every shift left out (department, rota, day).
- The page always lists each team that has rotas in the active event with "N of M rotas published".
- Admin-only page: no localization keys (`localization-admin-exempt`).

### What is copied

Per source rota whose team is active and has **no rotas yet** in the target event:

- A new rota in the target event, same team, copying `Name`, `Description`, `Priority`, `Policy`, `Period`,
  `PracticalInfo` and `Tags`; `IsVisibleToVolunteers = false`.
- Each shift with `Id` new, same `DayOffset`, `StartTime`, `Duration`, `IsAllDay`, `MinVolunteers`, `MaxVolunteers`,
  `AdminOnly`, `Description`.
- A shift whose day falls outside its rota's period in the target event (`GetRotaDayOffsetBounds`: Build = build start
  to -1, Event = 0 to event end, Strike = event end + 1 to strike end) is left out and reported. Event length is not
  expected to change between years; this only guards the case where it does (user's decision). Copying it anyway was
  rejected because the shift couldn't be edited in place; moving it to the nearest valid day was rejected as a silent
  change.
- If the target event has no Shifts knob row yet, it is created with the source's four sub-period starts; an existing
  row is left alone. `IsShiftBrowsingOpen` is never copied.

Never copied: signups, signup blocks, availability, day-offs, camp set-up markers, anything per person.

### Re-runs

A team that already has any rota in the target event is skipped and reported as "already has rotas". A second click only
fills teams that were missed; a lead's own work is never overwritten. No "copied from" column is stored.

### Notice

After the save, each team that received rotas gets one notice to its coordinators through the existing coordinator
notice path: a new source `ShiftsCopied` (VolunteerUpdates, Shifts inbox group), title "Your shifts for {event} are
ready to review", body asking them to adjust and publish, action to the team's management page `/Teams/{slug}/Shifts`
(where the Show toggle lives). The existing private helper hard-codes `/Shifts?departmentId=`, so it gains an action-URL
parameter and becomes reachable from the copy step (designer's call). The copy is user-facing, so
the resource keys go into all 7 cultures. A notice failure is logged and does not undo the copy.

### Audit

One `ShiftsCopiedFromEvent` entry per team copied, actor = the Admin, naming source and target events with rota and
shift counts. Added to `AuditActionNameStabilityTests`.

### Authorization

Copy page and POST: Admin only, per the issue. ShiftsAdmin, Board, coordinators and volunteers are refused; pinned in
`EndpointAuthorizationTests`.

### Docs, demo, tests

- `Docs/Shifts.md`: route, invariants (hidden copies, skip rule, out-of-window drop, no personal data), notice, audit.
- Demo story: none needed beyond existing rotas, unless the builder finds the reminder unreachable in demo data.
- Tests in `tests/Humans.Shifts.Tests`: offsets preserved; copies hidden; tags copied; signups not copied; inactive
  team skipped; team with rotas skipped; shift outside its rota's period dropped and reported; knob row created only when missing;
  audit and notice per team; endpoint policy.

## Left to the builder

- Exact names of the method, input/result records and view model.
- Where the reminder sits on the Shifts admin pages.
- Whether the write goes through one new repository method or reuses existing add paths, as long as it is one save.
