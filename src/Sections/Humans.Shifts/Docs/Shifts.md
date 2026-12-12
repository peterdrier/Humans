<!-- freshness:triggers
  src/Sections/Humans.Shifts/**
  src/Humans.Base/Authorization/PolicyNames.cs
  src/Sections/Humans.Tickets.Contracts/ParticipationStatus.cs
  src/Sections/Humans.Teams.Contracts/ITeamService.cs
  src/Humans.Base/Users/IUserMerge.cs
-->
<!-- freshness:flag-on-change
  Shift signup state machine, capacity ceilings, range-block atomicity, voluntelling rules, and coordinator/manager scope — review when Shifts services/entities/controllers change.
-->

# Shifts — Section Invariants

Event shifts, rotas, signups, range blocks, event settings, general availability, per-event volunteer profiles.

The Admin dashboard shows the percentage of public shift slots filled to viewers with
department read access. No scheduled slots displays a dash. The department breakdown lives in Shifts.

## MCP planning

- `shifts` lists the active event calendar and coverage. Supply a team slug or id for its rotas, then a rota or shift id for staffing and event-local times. Needed counts sum each shift's shortfall against its minimum. Extra volunteers on one shift never offset another shift's shortfall.
- `managed=true` lists the teams whose shifts the caller manages, including those with no schedule. The department planning view includes empty and hidden rotas, practical instructions and admin-only shifts. Browse reads omit instructions. Coverage never includes volunteer identities.
- `shift_manage` adds or edits one rota or shift at a time. New rotas start hidden. Use `hidden=false` to publish. Rota fields include name, description, practical info (`info`), priority, period, signup policy and existing tags by name. Omitted values remain unchanged. Empty text clears optional text and an empty tag list clears tags.
- Individual shifts use `rota`, a local ISO date, minimum and maximum staffing, optional description and admin-only flag. Event shifts also use a local start (HH:mm) and decimal hours. Edits require the shift id. The tool refuses a maximum below confirmed attendance.
- `preview` and `generate` run the same generation checks for one daily slot from `date` through `end` inclusive. An existing Event start in the range blocks generation. Build, Strike and All use all-day staffing and skip populated dates. Preview reports the count without inserting rows or writing an audit entry.
- Writes use the existing management service and refresh the same caches. Each successful change records the caller and target under `ShiftPlanChanged`. No signup actions, assignments, moves or deletions are exposed.
- Tests cover visibility, target ownership, omitted fields and date conversion in `ShiftsMcpToolTests`, preview persistence in `ShiftManagementWriteGuardTests` and the OAuth gateway in `BackdoorPlanningMcpTests`.

## Concepts

- A **Rota** is a named container for shifts, belonging to a department or sub-team and an event. Each rota has a period (Build, Event, Strike, or All) that determines whether its shifts are all-day or time-slotted and the allowed day-offset range for new shifts.
- A **Shift** is a single work slot with a day offset, optional start time, duration, and maximum volunteer count.
- A **Shift Signup** links a human to a shift. Signups progress through states: Pending, Confirmed, Refused, Bailed, Cancelled, or NoShow.
- **Range Signups** link multiple shifts via a block ID (`SignupBlockId`). Operations on a range (sign-up, voluntell, bail, approve, refuse) apply to the entire block atomically.
- **Event Settings** is Shifts' per-event knobs row — global volunteer cap, reminder lead time, whether shift browsing is open to regular volunteers, and the build sub-period starts. The calendar (dates, timezone, early-entry capacity/allocation/close instant) and "which event is active" live in Settings (see Data Model).
- **General Availability** tracks per-human per-event day availability (one row per user per event; `AvailableDayOffsets` is a jsonb list of day offsets). Saving without an active event returns a localized 400 response and writes no availability.
- **Volunteer Event Profile** stores per-user shift-matching data: skills, quirks (working-style toggles like Sober Shift, Work In Shade, plus a single time preference), and languages. One-to-one with `User`. Dietary preference, allergies and intolerances live in Cantina (`cantina_dietary_profiles`, read via `ICantinaService`); medical conditions live on `Profile` (Users section; Shifts never reads them).
- **Rota Tags** (`shift_tags`) are labels applied to rotas (e.g., "Heavy lifting"). Volunteers save preferred tags via `VolunteerTagPreference`; matching rotas are starred on the browse page.
- **Voluntelling** is when an Admin, ShiftsAdmin, or department coordinator signs up a human for a shift on their behalf. Voluntold signups are auto-confirmed and recorded with `Enrolled = true` and `EnrolledByUserId`.
- **Event Participation** is a per-user, per-event record tracking declared event participation status, used cross-section (e.g., to gate "who hasn't bought a ticket" lists). Owned by Tickets since Users decomposition commit 13 (see [`Tickets.md`](../../Humans.Tickets/Docs/Tickets.md)); Shifts reads it through `ITicketService.GetAllParticipationsAsync` and does not write to it.
- **Shift Summary by Camp** is a read-only roll-up of confirmed-shift totals (hours + count) per human and pivoted per camp, viewable at three scopes (global / team-set / single rota). Pure read view over confirmed signups — no new tables, no writes. Built by `IShiftManagement.BuildSummaryAsync` (`ShiftSummary` DTO); gated by the `ShiftsPolicies.DepartmentRead` policy. `ShiftManagementService` directly owns scope resolution, human/camp enrichment and the complete camp pivot, using the shared department expansion. Human camp labels and active-camp zero rows share one camp snapshot for the requested event ID; another season in the same year cannot supply a label or zero row. The management entry point, campless bucket and cancellation are unchanged; no DI registration or public contract is added.
- A **department shift list** is a Google group per department for the active event, `{prefix}-{year}-shifts@nobodies.team` (`cantina-2026-shifts@`), holding everyone with a Confirmed signup on the department's rotas or its sub-teams' rotas; a department with rotas but nobody confirmed claims an empty list. The prefix is the department's own group prefix, else its slug. `ShiftGoogleGroupSource` claims it; Google's sync creates the group, posts follow the domain-wide group settings, and membership catches up on the hourly group reconcile. When Settings marks the event inactive nothing is claimed, so each list stays in Google frozen with its last members; deleting old lists is not built yet. Two departments whose names give one address both go unclaimed. The department's Shifts admin page shows the address in its "Email everyone in upcoming rotas" card (a sub-team's page shows its parent's list) when the page has rotas in the active event.

## Data Model

### EventSettings

Shifts' own per-event knobs, keyed by the `settings_events` id Settings mints: `IsShiftBrowsingOpen`, and the build sub-period starts `SubPeriodFirstCrewStart`, `SubPeriodSetupWeekStart`, `SubPeriodPreEventWeekStart`, `SubPeriodFinishingWeekendStart` (nullable). Edited at `/Settings#shifts` (peterdrier/Humans#1634).

**The table holds no calendar.** Settings (`ISettingsService`, `Humans.Settings.Contracts`) is the calendar's sole source of truth and owns "which cycle is active"; Shifts internals resolve the calendar per-rota via `Rota.EventSettingsId`, or the active id for active-event paths, through an internal `EventCalendarResolver`. The old calendar copies and `IsActive` were dropped in peterdrier/Humans#1761. A row here is created on demand: the first rota or knob edit against an event id Settings knows about creates its knobs row; `CreateRotaAsync`/`UpdateAsync` no longer enforce single-active (that invariant moved to Settings' `SaveEventSettingsAsync`).

The build period's four named sub-phases are Shifts-owned: the nullable `SubPeriod*Start` columns. `EventCalendarResolver` composes the existing `BurnSettingsInfo` from Settings' global dates and Shifts' sub-periods and browsing switch. Missing local values use Shifts' defaults (-25/-16/-9/-4); creating a knob row persists those defaults. Settings' DTO and calendar interface carry no sub-periods after production reported `shifts.build-sub-periods` done on 2026-11-03; its copy migration and fallback are retired. Offsets are inclusive starts; the next sub-period's start is the exclusive end; the knobs form requires `FirstCrew < Set-up week < Pre-event week < Finishing weekend < 0`. Build start remains Settings-owned and can move independently: days before the first crew start classify as no sub-period. `BuildSubPeriodClassifier` takes Shifts' `IBurnSettingsInfo`; absolute-time helpers take the global `IEventSettingsInfo`.

**Table:** `shift_event_settings`

Aggregate-local navs: `EventSettings.Rotas`.

### Rota

Shift container, belongs to department + event. Has `Period` (Build/Event/Strike/All), `Priority` (Normal/Important/Essential — feeds urgency scoring with weights 1×/3×/6×), `Policy` (Public/RequireApproval), optional `Description`, optional `PracticalInfo` (max 2000 chars, markdown), and `IsVisibleToVolunteers` (default true).

**Table:** `shift_rotas`

Aggregate-local navs: `Rota.Shifts`, `Rota.EventSettings`, `Rota.Tags`. Cross-domain nav to `Team` is stripped from the entity; `TeamId` is a bare Guid column with no FK constraint (nobodies-collective/Humans#992). Team display data resolves through `ITeamService`.

### Shift

Single work slot — `DayOffset + StartTime + Duration + IsAllDay`. Also: `MinVolunteers` (understaffed threshold for urgency scoring), `MaxVolunteers` (hard capacity ceiling), `AdminOnly` (hides shift from regular volunteers), `Description`. There is no `IsCancelled` column — deleting a rota or shift removes its signups, while `ShiftSignup.Cancel` is reserved for system cancellation paths that retain the shift.

**Table:** `shifts`

Aggregate-local navs: `Shift.Rota`, `Shift.ShiftSignups`.

### ShiftSignup

Links User to Shift with state machine (Pending/Confirmed/Refused/Bailed/Cancelled/NoShow), optional `SignupBlockId` for range signups, `Enrolled` flag (true for voluntell), `EnrolledByUserId`, `ReviewedByUserId`, `ReviewedAt`, and `StatusReason`. Allowed transitions enforced by entity methods (`Confirm`, `Refuse`, `Bail`, `MarkNoShow`, `Cancel`, `Remove`):

| From → To  | Confirmed | Refused | Bailed | NoShow | Cancelled |
|---|:-:|:-:|:-:|:-:|:-:|
| Pending    | Confirm | Refuse | Bail | — | Cancel (system) |
| Confirmed  | — | — | Bail | MarkNoShow | Remove (coordinator) / Cancel (system) |

Other transitions throw `InvalidOperationException`. `Cancel` is system-only (for example, account deletion) and skips reviewer attribution.

User-supplied refusal, bail and removal reasons (including range actions) must fit 1,000 characters. Overlong reasons are refused before any signup mutation, cache invalidation, audit or notification. Accepted reasons are stored and audited in full.

**Table:** `shift_signups`

Aggregate-local navs: `ShiftSignup.Shift`. Cross-domain navs to `User` (volunteer / enroller / reviewer) are **stripped from the entity** — `UserId` / `EnrolledByUserId` / `ReviewedByUserId` are bare Guid columns with no FK constraint (nobodies-collective/Humans#992). Display data resolves through `IUserService.GetUserInfosAsync`.

### GeneralAvailability

Per-user per-event day availability. `AvailableDayOffsets` stored as jsonb. Unique on `(UserId, EventSettingsId)`.

**Table:** `shift_general_availabilities`

`UserId` is a bare Guid column with no navigation property and no FK constraint.

<!-- wheat: docs/superpowers/plans/2026-05-27-coordinator-availability-on-profile.md §Deviations from spec -->
**Coordinator per-day writes:** `VolunteerTrackingService.SetDayAvailabilityAsync` accepts additions only for a known event calendar and an offset in `[BuildStartOffset, 0)`, matching the heatmap/build strip and day-off window. Invalid additions create no row, write no audit and invalidate no cache. Removing an existing offset remains allowed, including old entries outside that window; other availability offsets are preserved. Coordinator per-day add/remove forms require a non-empty member ID and a present day offset, and reject binding errors after actor resolution, before availability writes or audit entries; valid explicit offset `0` removals remain allowed.

### VolunteerBuildStatus

Coordinator camp-setup and day-off forms reject empty member IDs before creating tracking rows or audit entries. Internal results carry only consumed feedback; generation counts stay in messages, cleared days in persistence/audits, and first-signup boundaries in cell calculation.

Per-user per-event build-period coordination state. Drives the Volunteer Tracking sub-page (gap detection, "went to camp set-up" marker, day-off list). Tracks two orthogonal facts that the schedule itself cannot infer:

- `BarrioSetupStartDate` (nullable `LocalDate`) — the day a volunteer left scheduled rotas to join camp set-up. From this day onwards their row renders blue and gap detection stops flagging missing days.
- `SetByUserId` (nullable `Guid`) and `SetAt` (nullable `Instant`) — audit fields recording who last modified the camp-set-up marker and when, plus optional `Notes` free-text (max 500) from that coordinator. Cleared when the marker is cleared.
- `DayOffs` (jsonb `List<DayOffEntry>`: `DayOffset`, optional `Reason`, `MarkedByUserId`, `MarkedAt`) — sparse day-off annotations, one entry per day offset (relative to the event's gate opening date in Settings, all negative for build days) where the coordinator has acknowledged the volunteer is off-site. Day-off days render striped grey on the heatmap and are excluded from gap counts.
  Reasons are trimmed and capped at 200 UTF-16 units without splitting surrogate pairs; blank reasons remain null.

The GDPR `VolunteerBuildStatuses` export includes camp-setup dates, notes, change timestamps and day-off offsets/reasons/timestamps across all events and the requested human's merge identities, even without signups or availability. Other humans' rows are excluded. The erasure declaration names the slice; the existing tracking erasure deletes these rows.

**Table:** `shift_volunteer_build_statuses`

**Indices:** PK on `Id`; unique on `(UserId, EventSettingsId)` (one row per volunteer per event).

**FK rules:** Bare `Guid UserId` (no nav property — cross-section, per `memory/architecture/no-cross-section-ef-joins.md`). `EventSettingsId` is a same-section FK with cascade delete; deleting an event removes its build statuses.

**Write paths:**

- `VolunteerTrackingController` (Admin / ShiftsAdmin, gated by the `ShiftsPolicies.ManageVolunteers` policy) writes `BarrioSetupStartDate`, `Notes`, `SetByUserId`, `SetAt`, and individual `DayOffs` entries via `IVolunteerTrackingManagement.SetCampSetupAsync` / `ClearCampSetupAsync` / `SetDayOffAsync` / `ClearDayOffAsync`; the same controller's `SetAvailabilityDay` / `ClearAvailabilityDay` toggle one day on a volunteer's `GeneralAvailability` via `SetDayAvailabilityAsync`.

Self-service `/Shifts/Mine/Availability` saves require a known calendar and every selected offset in `[BuildStartOffset, StrikeEndOffset]`. Invalid selections return a localized 400 without replacing saved days, auditing or invalidating views. Valid saves persist sorted, distinct day offsets and audit their unique count with the volunteer as actor, using `VolunteerAvailabilitySet` for a non-empty selection and `VolunteerAvailabilityCleared` for an empty one. Coordinator day removal also handles duplicate offsets in retained rows, removing every copy of the selected day. The entry links the event and records the day count; existing timestamp-refresh and replacement behavior stays the same.

Camp-setup controls select build-window dates. The service refuses a date at/after gate opening or before the first eligible build signup when one exists. Setting/moving the marker removes stored day-offs on or after that date and audits each removal. Day-off writes require a build-window offset without a Confirmed/Pending eligible signup that day; re-marking replaces the offset's entry. The UI offers marking only on Gap cells, so it does not offer a new day-off inside camp set-up. Clearing an absent day-off performs no write or audit and shows informational feedback.

All mutations route through `IVolunteerTrackingRepository`, and `VolunteerTrackingService` itself emits `ShiftsAuditActions.VolunteerCampSetupSet` / `VolunteerCampSetupCleared` / `VolunteerDayOffMarked` / `VolunteerDayOffCleared` audit entries with subject type `nameof(VolunteerBuildStatus)`, and `VolunteerAvailabilitySet` / `VolunteerAvailabilityCleared` with subject type `nameof(GeneralAvailability)`.

### VolunteerEventProfile

Per-user shift-matching profile (1:1 with User) capturing `Skills`, `Quirks`, `Languages` (jsonb lists). Unique on `UserId`. It holds no dietary or medical data: food answers live in Cantina, medical conditions on `Profile` (Users).

**Table:** `shift_volunteer_event_profiles`

`UserId` is a bare Guid column with no navigation property and no FK constraint, so no DB-level cascade delete applies; account deletion goes through `CancelActiveSignupsForUserAsync` and the GDPR path.

### EventParticipation (owned by Tickets)

Event participation (`ticket_event_participations`) is owned by Tickets — see [`Tickets.md`](../../Humans.Tickets/Docs/Tickets.md) for field-level detail. Shifts reads it through `ITicketService.GetAllParticipationsAsync` (volunteer tracking's ticketed/attended cohort) and never writes it.

### Shift tag tables

- `shift_tags` — read/written by `ShiftManagementService` via `IShiftManagementRepository`. Many-to-many with rotas via the `shift_rota_tags` join table. Seeded with 8 initial values in `ShiftTagConfiguration`. Name column is unique (`IX_shift_tags_name_unique`).
- `shift_volunteer_tag_preferences` — read/written by `ShiftManagementService` via `IShiftManagementRepository`. Unique on `(UserId, ShiftTagId)`. Cross-domain `UserId` is a bare Guid column with no FK constraint (nobodies-collective/Humans#992); section-local FK to `ShiftTag`.

New-rota and rota-edit tag pickers disable their creation controls while saving. A refused, redirected or failed save shows operator feedback and retains the typed tag name and prior selection for retry; only a successful response selects the returned tag and clears the draft.

Both tables are listed in this doc's Architecture block.

### RotaPeriod

Explicit period set on a Rota. Drives creation UX (all-day vs time-slotted) and signup UX (date-range vs individual). Distinct from computed `ShiftPeriod`.

| Value | Int | Description |
|-------|-----|-------------|
| Build | 0 | Build period — all-day shifts, date-range signup |
| Event | 1 | Event period — time-slotted shifts, individual signup |
| Strike | 2 | Strike period — all-day shifts, date-range signup |
| All | 3 | Spans all periods — used by rotas whose shifts straddle build/event/strike boundaries |

Stored as string via `HasConversion<string>()`.

### BuildSubPeriod

Computed sub-classification of a Build-period shift, narrowed by the four day-offset boundaries on `EventSettings`. **NOT stored in DB** — derived per shift on read via `BuildSubPeriodClassifier.Classify(dayOffset, eventSettings)` (lives in `Humans.Shifts.Services`, pure mapping, no framework deps). Returns `null` for offsets outside the build window (≥ 0).

| Value | Int | Range |
|-------|-----|-------|
| FirstCrew | 0 | `FirstCrewStartOffset ≤ DayOffset < SetupWeekStartOffset` |
| SetupWeek | 1 | `SetupWeekStartOffset ≤ DayOffset < PreEventWeekStartOffset` |
| PreEventWeek | 2 | `PreEventWeekStartOffset ≤ DayOffset < FinishingWeekendStartOffset` |
| FinishingWeekend | 3 | `FinishingWeekendStartOffset ≤ DayOffset < 0` |

Used by the shift dashboard's set-up sub-filter to narrow per-day staffing data, urgency lists, coverage heatmap, etc. when the user drills from the Build period into a specific phase.

## Routing

These controllers serve this section, each with distinct URL scope and authorization:

| Controller | Base route | Auth |
|---|---|---|
| `ShiftsController` | `/Shifts` | `[Authorize]` (per-action for admin/settings) |
| `ShiftAdminController` | `/Teams/{slug}/Shifts` | `[Authorize]` + runtime department checks (`CanManageDepartmentAsync` / `CanApproveDepartmentAsync`, private to the controller: `Shifts.Manage` / `Shifts.Approve` on the team); the index also admits `ShiftsPolicies.Read` (Board) with both flags off, so Board reads every department's rotas and changes nothing |
| `ShiftDashboardController` | `/Shifts/Dashboard` | `[Authorize(Policy = ShiftsPolicies.DepartmentRead)]` |
| `VolunteerTrackingController` | `/Shifts/Dashboard/VolunteerTracking` | `[Authorize(Policy = ShiftsPolicies.Read)]` (per-action `ShiftsPolicies.Manage` for the export — Admin / ShiftsAdmin — and `ShiftsPolicies.ManageVolunteers` for mutating POSTs — Admin / ShiftsAdmin) |
| `ShiftWorkloadAdminController` | `/Shifts/Admin/Workload` | `[Authorize(Policy = ShiftsPolicies.Read)]` |
| `ShiftCopyAdminController` | `/Shifts/Admin/Copy` | `[Authorize(Policy = PolicyNames.AdminOnly)]` |
| `ShiftProfileController` | `/Shifts` | `[Authorize]` — two actions (`GET`/`POST /Shifts/ShiftInfo`) |

Selected routes:

| Route | Purpose |
|---|---|
| `GET /Shifts` | Browse shifts (department/date/period/tag filters) |
| `GET /Shifts/Mine` | Volunteer's own signups; range summaries reuse translated single-day/multi-day date-and-count templates in every supported culture |
| `POST /Shifts/ToggleDay` | Per-day instant signup/bail on the browse page (AJAX, returns the re-rendered row); if the active event has disappeared, redirects to browse via `204` + `X-Redirect` without mutating signups |
| `POST /Shifts/Bail` | Single bail |
| `POST /Shifts/BailRange` | Range bail (by SignupBlockId) |
| `POST /Shifts/Mine/Availability` | Save general availability |
| `POST /Shifts/Preferences/Tags` | Save volunteer tag preferences |
| `POST /Shifts/Settings` | Admin: saves the knobs (`IsShiftBrowsingOpen`, the build sub-period starts, each `-365 ≤ start`; audited as `ShiftSettingsUpdated` with the actor) for the active event, creating its Shifts row on demand if none exists yet; posted from `/Settings#shifts` (peterdrier/Humans#1634; the old `GET /Shifts/Settings` page is retired outright, no redirect) |
| `GET /Shifts/Summary` | Read-only Shift Summary by Camp — global scope (all teams) (`ShiftsPolicies.DepartmentRead` policy) |
| `GET /Shifts/Summary/{teamSlug}` | Shift Summary scoped to a team-set (the team + its non-promoted sub-teams) |
| `GET /Shifts/Summary/{teamSlug}/{rotaGuid:guid}` | Shift Summary scoped to a single rota |
| `GET /Teams/{slug}/Shifts` | Coordinator: rota/shift admin |
| `POST /Teams/{slug}/Shifts/Rotas` | Create rota |
| `POST /Teams/{slug}/Shifts/Rotas/{rotaId}` | Edit rota |
| `POST /Teams/{slug}/Shifts/Rotas/{rotaId}/ConfigureStaffing` | Bulk-configure all-day shift staffing |
| `POST /Teams/{slug}/Shifts/Rotas/{rotaId}/GenerateShifts` | Bulk-generate event shifts |
| `POST /Teams/{slug}/Shifts/Rotas/{rotaId}/ToggleVisibility` | Toggle `IsVisibleToVolunteers` |
| `POST /Teams/{slug}/Shifts/Rotas/{rotaId}/Move` | Move rota to different team |
| `POST /Teams/{slug}/Shifts/Rotas/{rotaId}/Delete` | Delete rota (404 unless the rota belongs to `{slug}`) |
| `GET/POST /Teams/{slug}/Shifts/Rotas/{rotaId}/Email` | Compose / send a coordinator message to everyone booked on one rota (optionally with each recipient's own shift list) |
| `POST /Teams/{slug}/Shifts/Shifts` | Create shift |
| `POST /Teams/{slug}/Shifts/Shifts/{shiftId}` | Edit shift |
| `POST /Teams/{slug}/Shifts/Shifts/{shiftId}/Delete` | Delete shift (404 unless the shift's rota belongs to `{slug}`) |
| `POST /Teams/{slug}/Shifts/BailRange` | Admin bail range |
| `POST /Teams/{slug}/Shifts/ApproveRange` | Approve range |
| `POST /Teams/{slug}/Shifts/RefuseRange` | Refuse range |
| `POST /Teams/{slug}/Shifts/Signups/{signupId}/Approve` | Approve signup |
| `POST /Teams/{slug}/Shifts/Signups/{signupId}/Refuse` | Refuse signup |
| `POST /Teams/{slug}/Shifts/Signups/{signupId}/NoShow` | Mark no-show |
| `POST /Teams/{slug}/Shifts/Signups/{signupId}/Remove` | Remove (coordinator unassign) |
| `GET /Teams/{slug}/Shifts/SearchVolunteers` | Volunteer search for voluntell |
| `POST /Teams/{slug}/Shifts/Voluntell` | Voluntell single shift |
| `POST /Teams/{slug}/Shifts/VoluntellRange` | Voluntell range |
| `GET /Teams/{slug}/Shifts/Tags/Search` | Tag autocomplete |
| `POST /Teams/{slug}/Shifts/Tags/Create` | Create new tag |
| `GET /Teams/{slug}/Shifts/Email` | Compose a team-wide coordinator message to everyone with an active signup across the team's selected rotas |
| `POST /Teams/{slug}/Shifts/Email` | Send the team-wide coordinator message, or (`intent=refresh`, or any send whose audience has not been previewed) re-preview the recipients for the posted audience selection |
| `GET /Shifts/Dashboard` | Cross-department coordinator dashboard |
| `GET /Shifts/Dashboard/PostEventStats` | Post-event stats: completion/no-show rates by department (`ShiftsPolicies.Read`) |
| `GET /Shifts/Dashboard/SearchVolunteers` | Dashboard volunteer search |
| `POST /Shifts/Dashboard/Voluntell` | Dashboard voluntell |
| `GET /Shifts/Dashboard/VolunteerTracking` | Build-week availability grid (`ShiftsPolicies.Read`) |
| `GET /Shifts/Dashboard/VolunteerTracking/ExportXlsx` | Grid export, burner names only (`ShiftsPolicies.Manage`) |
| `POST /Shifts/Dashboard/VolunteerTracking/{SetCampSetup,ClearCampSetup,SetDayOff,ClearDayOff,SetAvailabilityDay,ClearAvailabilityDay}` | Coordinator edits to a volunteer's build-week status and per-day availability (`ShiftsPolicies.ManageVolunteers`) |
| `GET /Shifts/Admin/Workload` | Per-person / per-department hour workload (`ShiftsPolicies.Read`) |
| `GET /Shifts/Admin/Copy` | Admin: pick an earlier event to copy rotas from (listed newest first; nothing is preselected, since an organisation running several events a year may copy from an older one); lists each rota-owning team's published-of-total rotas in the active event (nobodies-collective/Humans#1312) |
| `POST /Shifts/Admin/Copy` | Admin: copies the chosen event's rotas and shifts into the active event and re-renders the page with the result (teams copied, skipped, shifts left out) |
| `GET /Shifts/ShiftInfo` | Volunteer's own shift-matching profile (skills, quirks, languages, preferred shift tags); linked from `/Profile/Me/Edit` |
| `POST /Shifts/ShiftInfo` | Save shift-matching profile and tag preferences (`SetVolunteerTagPreferencesAsync`) |

The cross-source Early Entry roster (`/Shifts/Admin/EarlyEntry`) is `EarlyEntryRosterController` in `Humans.EarlyEntry`; Shifts only contributes to it through `IEarlyEntryProvider`.

## Actors & Roles

| Actor | Capabilities |
|-------|--------------|
| Any active human | Browse available shifts (when browsing is open or they have existing signups). Sign up for shifts (single or date-range for build/strike rotas). View own signups and schedule. Bail from own signups (single or whole range). Set general availability. Fill out volunteer event profile. Save preferred rota tags. **Currently** can also see who has signed up for any shift on `/Shifts` (temporary public-signup-list policy — see [feature 26](features/shift-signup-visibility.md)) |
| Department coordinator | Manage rotas and shifts for their department and all sub-teams. Approve, refuse, and bail signups. Voluntell humans (single or range) on their own department's shifts. Mark no-show. Remove confirmed signups. Manage rota tags. View volunteer event profiles. View the cross-department shift dashboard, but the coordinator-activity panel (ShiftsAdmin/Admin/Board) and the per-shift voluntell action (ShiftsAdmin/Admin) on it stay gated |
| Sub-team manager | Manage rotas and shifts for their sub-team only. Approve, refuse, and bail signups on their sub-team. Voluntell humans on their own sub-team's shifts. Cannot manage sibling sub-teams or the parent department. View the cross-department shift dashboard with the same privileged-panel restrictions as a department coordinator |
| ShiftsAdmin | All coordinator capabilities across all departments (rotas, shifts, signups, voluntell, no-show, remove). Move rotas between departments. Access the cross-department shift dashboard including the coordinator-activity panel and per-shift voluntell action |
| Admin | All ShiftsAdmin capabilities. Manage event settings (dates, timezone, early-entry capacity, barrios EE allocation, early-entry close, global volunteer cap, reminder lead time, shift browsing toggle) |
| Board | Read the shift dashboard, shift summaries, volunteer tracking, workload and post-event stats (`ShiftsPolicies.Read`, `ShiftsPolicies.DepartmentRead`). Voluntell, the volunteer-tracking export and every other write stay closed |

**Permissions.** Coordinator access is two permissions, declared on `Section` (`ShiftsPermissions`) and checked through `IPermissionService` on the rota's team:

- `Shifts.Manage`: create and edit rotas and shifts, email volunteers. Shifts Admin holds it on every team.
- `Shifts.Approve`: approve, refuse, bail and voluntell signups, mark no-shows; it also lifts the early-entry freeze and auto-confirms the holder's own signups. Shifts Admin holds it on every team.

A team's coordinator role holds both, and a holding reaches every sub-team below it, never a parent or sibling. A role can also hold just one, such as a "Cantina shift planner" with `Shifts.Manage` on Cantina. Holdings on inactive or system teams grant nothing, and nothing but Admin or a listed system role grants anything on an inactive team. Until the old team roles retire, holders of a team's old management role hold the coordinator role through Teams' temporary permission source; moved coordinators hold it through Roles. The pages that aren't about one team (dashboard, summary, browsing while closed, the restricted view, no-show history, and other sections' Camps compliance and profile sent messages) open to anyone holding either permission on any team (`IShiftService.CanManageOrApproveAnyShiftsAsync`). Notices to a rota's coordinators still go to the team's direct coordinators.

## Invariants

- Operator shift create/edit and event-slot forms carry MVC invariant-field metadata for fractional duration hours, including hidden all-day edit values. Added time slots carry their indexed duration key, and removing a slot renumbers that metadata with its field names. Dot-decimal hours bind unchanged in every supported culture; authorization, invalid-edit redisplay and service duration limits are unchanged.

- The internal `ShiftStaffingAggregation` owns dashboard slot totals, period totals and department/subgroup rows. Dashboard reads and post-event statistics share its parent-team grouping rule; repository reads, cache handling and display ordering remain with their existing owners.

- The department admin index reuses the complete team snapshot returned by department authorization when composing its page; it does not reload the same team by id. Its access decision and page controls share the same two permission checks.

- The services read the signed-in caller themselves through the internal `ShiftsCaller` (no actor parameter). Deleting a rota or shift needs `Shifts.Manage` on its department; approving, refusing, marking a no-show or removing a signup needs `Shifts.Approve` there; a bail needs the signup's owner or an approver; saving the event knobs needs Admin. Refusals throw `AccessDeniedException`. `IShiftService.CanManageOrApproveAnyShiftsAsync` and `IShiftManagement.CanApproveSignupsAsync` answer for the caller; the surviving account of a merged-away cookie is resolved by Permissions. The demo story's bail, refuse and rota delete use the `[InternalContract]` overloads that take the actor. Auto-confirm reads the volunteer's own approval right through `IPermissionLookup`, whoever enrols them.

- The section’s things-to-do contribution forwards caller cancellation through all data reads. Aborted reads propagate instead of being logged or converted into missing prompts.

- Browse-page phase filters accept only defined Build/Event/Strike values, case-insensitively and without duplicates. Invalid values, including undefined numbers, are ignored; an empty multi-phase selection may use the valid single-phase fallback.

- The shift-profile wizard serializes translated step labels, titles and subtitles as HTML-safe JSON so quotes, backslashes, line breaks and script delimiters cannot break navigation.

- Section-owned resource keys use `Shifts_` in all supported cultures, including dynamically selected wizard skill, time-preference and quirk labels; reflection-resolved `Enum_` keys retain their type-based names.

- Coordinator single-day availability add/remove routes share event/viewer resolution, bound-input validation and mutation dispatch; each route retains its ShiftsPolicies.ManageVolunteers policy and operation-specific success feedback.

- Post-event statistics include all visible, non-AdminOnly shifts in the event, even with no signups. Only Confirmed and NoShow signups form the outcome denominator; a shift with neither contributes to TotalShifts but not ShiftsWithData. Period comes from the shift day offset (negative = Build, through `EventEndOffset` = Event, later = Strike), independently of the rota's declared period. Each owning team's immediate parent, or itself without a parent, supplies the department bucket. The controller orders department names ordinally. Completion badges are green at ≥90%, amber at ≥75%, red below; overall, department and period displays show a dash when there is no outcome data. Department links lead to the team's shift-management page when a slug is available.
- `ShiftManagementService` directly owns the complete uncached post-event report, reusing the shared parent-team grouping. The management entry point, visibility filtering, confirmed/no-show counts, zero-signup shifts, period buckets, query order and cancellation are unchanged. Post-event overall, department and period rates share one calculation: no-show percentage is `100 × NoShow / (Confirmed + NoShow)`, rounded to the nearest whole percent away from zero at midpoints; completion is the clamped complement. Both rates are zero when there are no confirmed/no-show signups.

- Volunteer XLSX exports split work by event-local calendar day, using elapsed time between instants for daily and primary-team hour totals. The on-site totals count each exported human once on their displayed arrival day and each worked day; empty cells do not count. Repeated clock hours remain worked time; daylight-saving changes cannot remove a volunteer or distort team selection. Export and Early Entry range reads include every confirmed interval overlapping the requested local dates, including longer timed shifts starting more than a day earlier; an interval ending at the range start is excluded.
- Department filename slugs decompose Unicode and strip diacritics before shared slug normalization lowercases them. Composed and decomposed names produce the same lowercase ASCII slug; an empty slug falls back to `team`.

Operator build/strike staffing and event-shift generation reject malformed numeric binding with HTTP 400 before generating shifts. Valid default staffing values and event day zero retain their existing meaning.

- Department browse groups label all-phase rotas as “All phases”, using the shared localized phase labels rather than the event-only label.
- Browse department identity comes from the team grouping key; each rota's representative is the row with the minimum shift ID, independently of urgency or input order.
- `ShiftInfo` owns its internal time and period methods, delegating to the same resolvers as `Shift` so flattened rows and entities share all-day and timezone rules.

- Opt-outable email builders capture the recipient/template culture on `EmailMessage` before restoring their rendering scope; Email renders the shared unsubscribe footer in that culture.

- Shared table currency and number cells use the selected UI culture; numeric sort values stay invariant.


- The `ShiftSignups` GDPR export includes each signup’s UTC last-update timestamp, including system cancellations without a reviewer date.
- Department-page badges and names reuse the same loaded user dictionary.
- Browse reads return scored shifts without display ordering. The browse page and onboarding component order by urgency before grouping, preserving equal-score rota ties and equal-time shift ties; the gallery orders by date/time, then urgency. Urgent recommendations retain their service ordering for period-diverse top-N selection.
- Global rota search retains caller cancellation for both GUID lookups and text queries.

- Instant-toggle HTTP failures keep the existing shift and description rows, restore the button for retry, and show the localized network-error toast; only successful row fragments replace them.

- `GetShiftsSummaryAsync` accepts an optional token for its rota read, including summaries requested by the team page's shifts box.

- Dashboard and department volunteer-search boxes debounce independently per shift. Each edit clears the prior results and invalidates pending responses, so older results or errors cannot expose an outdated assignment choice. Range-voluntell searches apply the same isolation per rota input, clear its form’s selected identity immediately, and enable assignment only after picking a current result.

- A disabled Sign-Up button is a **hint, not the enforcement** — the service layer is what refuses. Where the section renders one (`_ShiftToggleButton.cshtml`, `_EventRotaRow.cshtml`, `_BuildStrikeRotaTable.cshtml`, `Shifts/Mine.cshtml`) it pairs `disabled` with `aria-disabled="true"` and a short localized `title`, because `disabled` alone drops the control out of keyboard tab order and leaves a screen-reader user with no way to discover *why* it is unavailable. These four views are the only `aria-disabled` sites in the app.
- Shift signup state machine (enforced by entity methods on `ShiftSignup`):
  - Pending → Confirm / Refuse / Bail / Cancel
  - Confirmed → Bail / MarkNoShow / Remove (Cancelled) / Cancel
  - All other transitions throw `InvalidOperationException` at the entity layer; `ShiftSignupService.MarkNoShowAsync` additionally guards for a non-Confirmed signup at the service layer and returns `SignupResult.Fail` rather than letting the entity throw. NoShow is post-shift only (`now >= shift.GetAbsoluteEnd(es)`). Cancel is system-only (for example, account deletion); deleting its rota or shift removes the signup instead.
- MaxVolunteers is a hard capacity ceiling. SignUp and Voluntell are blocked when the confirmed count reaches MaxVolunteers. Range signup confirmation notices count only newly saved signups, excluding skipped conflicts and full shifts. Range signups skip full shifts. Approve, refuse and bail act on a group: a range's block, or a single signup as a group of one, through one path each. Approving auto-refuses pending signups for shifts that have filled since the request was placed, a single signup included; an entirely full group returns a refusal after committing those refusals, without an approval notification.
- The department admin page resolves its initial URL fragment as an element ID. Unknown fragments and CSS punctuation cannot interrupt tag-control initialization; a known rota fragment still scrolls to its card.
- Tag creation reuses only a literal, case-insensitive name match. Tag autocomplete matches literal, case-insensitive name fragments; underscores, percent signs and backslashes are ordinary characters.
- Editing a rota or shift does not rewrite loaded child shifts, rotas, tag definitions, settings, or signups. Rota creation and edits save scalar fields and requested tag links together; a failed tag save cannot leave a created or partially edited rota. Null tag selections preserve existing links, empty selections clear them, and unknown tag ids are ignored.
- No-show history reads carry review timestamps without display ordering. The profile controller orders entries by review time descending; missing-event histories remain omitted.
- Rota visibility is controlled by `IsVisibleToVolunteers` (default: visible). Hidden rotas are only shown to privileged roles (Admin/ShiftsAdmin/dept coordinator). Browse and Mine queries pass `includeHidden = isPrivileged`. The Hidden pill rendered on hidden rotas is therefore admin-only by virtue of the server-side filter (no separate role check). Single and range self-signup also enforce hidden-rota restrictions at the service boundary, including direct day toggles and onboarding requests. Existing privileged/coordinator signup and bail paths remain available.
- Urgency score = remaining slots × priority weight × shift hours × understaffing multiplier × proximity boost. Remaining slots are floored at zero; priority weights are defined under Rota in the data model; understaffing doubles the score when confirmed signups are below the minimum. Hours use timed duration or the standard ten-hour all-day window. Proximity is `1 + 10 / (1 + max(0, days until absolute start))`. A fully staffed shift scores zero. Limited recommendations reserve one eligible Event and Strike shift before filling from the highest remaining scores; a smaller limit keeps the highest-scoring reserved shifts.
- The member dashboard shows the phase-discovery callout only to Volunteers while browsing is open and there is no Pending signup or Confirmed signup ending in the future in the active event. Otherwise existing participants see the signup card and urgent recommendations. Off-season Volunteers see a season-wrapped note instead of the callout and Shifts/Teams/Camps action cards.
- Shift cards on Home and Profile are level-two sections. Phases and signup groups sit one level below their card title. The standalone urgent list is a peer of the signup card.
- Member-dashboard urgent cards exclude `AdminOnly` shifts and hidden rotas before scoring/limiting, so restricted work cannot displace visible recommendations. Internal `ShiftUrgencyRanking` owns priority/proximity scoring and period-diverse selection; browse and urgency reads reuse it through the existing management entry points. Clock reads, all-day work duration, ordering and ties are unchanged. Query filtering and staffing aggregation retain their existing owners; no DI registration or public contract is added. Urgency scores use the standard ten-hour work window for all-day shifts, ignoring their stored duration placeholder. The protected operator dashboard explicitly includes both through the existing urgency read method.
- Signup-list visibility on `/Shifts` is currently public to all authenticated viewers (temporary policy — see [feature 26](features/shift-signup-visibility.md)). The browse partials (`_EventRotaTable`, `_BuildStrikeRotaTable`) render avatar chips for everyone; pending signups appear faded with a dashed border and the localized "Pending" label in the hover popover. `includeSignups` is unconditionally true so the column has data; privileged viewer flags independently control hidden rotas and admin-only shifts. A policy reversal would need both `ShowSignups` and the `IncludeSignups` browse flag changed together in `ShiftBrowsePageBuilder`. Signup display includes only Confirmed and Pending statuses; avatar chips link to profiles and wrap without truncation. User display data resolves through Users' public snapshot interface, with no cross-section entity navigation. Admin-side signup lists (`/Teams/{slug}/Shifts`) remain coordinator-gated via `IShiftManagement.CanApproveSignupsAsync`.
- `ShiftSignupService` directly owns enrollment selection and post-save notices alongside its transitions. The enrollment lock still covers duplicate, overlap, early-entry and capacity checks through persistence, and is released before audit and notices. Recipient-language fallback, canonical recipient deduplication, calendar/team enrichment and isolated delivery failures are unchanged. Teams remains lazy to preserve the constructor-cycle boundary; no helper service, interface or DI registration is added.
- Single/range owner bail outside the closed early-entry window needs no approval-capability lookup. Non-owners and closed-window overrides still require that lookup; authorization/refusal checks precede mutation, and post-bail audits, notices and coverage checks remain.
- Single/range self-signup reuse the approval capability read for browsing when available. A caller-supplied privileged flag is separate from the beneficiary's approval capability: RequireApproval still checks that capability, while Public needs no additional approval read.
- Single and range self-signup use the resolved active account for duplicate, overlap and capacity checks, new signups, and cache refreshes; a merge alias cannot create signups under the archived ID.
- Single and range voluntell resolve the selected human before duplicate, overlap or capacity checks. Missing and terminal accounts are refused without writes; merge aliases create signups and notices for the live survivor. On-behalf assignment still permits live non-Active accounts.
- Self-signup and voluntell run one enrollment path (single and range each). Voluntell is a privileged, auto-confirmed enrollment that skips conflicts, may target any non-deleted account, sets the enrollment flags and sends the assignment notices. Pending signups have no review stamp; confirmed signups use the acting user (or the beneficiary for self-signup).
- Voluntelling (admin/coordinator-initiated signup) creates a Confirmed `ShiftSignup` with `Enrolled = true` and records `EnrolledByUserId` / `ReviewedByUserId`. Range voluntell uses a shared `SignupBlockId` and skips shifts that are full, already booked or overlapping, listing the skipped days in the same localized warnings as range signup.
- Both coordinator-message routes require `ShiftsPermissions.Manage` on the routed team; per-rota GET and POST also require that the rota belongs to the routed team, otherwise 404. The compose form requires 1–4000 characters of Markdown and shows available recipients' burner names alphabetically. Both forms use the shared composer described in [Email](../../Humans.Email/Docs/Email.md#concepts); its draft preview/self-send does not render recipient-specific rota context. Actual dispatch uses `ShiftsEmails` with `MessageCategory.VolunteerUpdates`, handing each separately addressed message to Email's outbox. The coordinator's Markdown is sanitized; names, rota names and shift lines are HTML-encoded.
- Team-wide audience changes refresh the recipient preview with `intent=refresh`, retaining the draft without validating it; a refresh button supports no-JavaScript use. Send compares the posted `PreviewedAudience` against `TeamRotasAudienceFilter.Key`. A changed selection re-renders the audience with a notice instead of sending; it can be sent after that preview. The key covers selection settings, not a frozen recipient snapshot. No active signups in the selected scope or a missing sender refuses dispatch. Successful controller results report requested queue operations, not delivered emails.
- The team-wide coordinator message (`/Teams/{slug}/Shifts/Email`) targets distinct users holding a **Pending or Confirmed** signup on any shift in any of the team's rotas the compose form's audience selection admits. Default ("upcoming rotas only") keeps a rota with at least one shift not yet ended (`shift.GetAbsoluteEnd(eventSettings) > now` — end, not start); clearing it opens the whole active event and the Build/Event/Strike boxes then filter on `Rota.Period`, a `RotaPeriod.All` rota riding on any selected period. Those period boxes are hidden under "upcoming" and `TeamRotasAudienceFilter.Includes` ignores them there, so a hidden cleared box can never narrow an upcoming send. Each recipient gets exactly one email; `Reply-To` is the sending coordinator while `From` stays the shared address.
- Both coordinator-message previews and send paths exclude tombstoned or missing accounts and deduplicate merged aliases by the surviving user ID. A human receives one email containing their matching shifts across those aliases, with each shift listed once. Request counts are per resolved human.
- Coordinator dispatch audits keep at most 120 UTF-16 code units of the message plus an ellipsis, without splitting a Unicode surrogate pair. The email retains the full message. If the audit fails after at least one successful email request, the dispatch retains its success/count result and logs the failure at Critical with the sender, scope and request count; the diagnostic excludes message text. Failed email requests retain the existing per-recipient handling and all-failed refusal. An outbox cancellation exception with a live dispatch token is a failed recipient request: remaining recipients still run and the dispatch audit records the failure count. Cancellation of the dispatch token propagates; team preflight reads observe that same token.
- Both coordinator messages use the recipient's supported preferred language, falling back to English for blank, invalid or unsupported preferences.
- Both coordinator messages carry an **include-shifts** checkbox, on by default. Ticked, the body lists the recipient's own shifts (grouped by rota for the team-wide message). Cleared — the post-event thank-you case — the shift section is dropped lead-in and all, so no "your shifts are:" line is stranded over an empty list.
- Coordinator-message services pass zoned shift starts and all-day flags through internal requests. `ShiftsEmails` orders rota headings by name (ordinal, case-insensitive, then ordinal for ties), orders each list by absolute start, and formats it in the rota's timezone with the existing invariant ops-notice date/time patterns. Recipient selection and preview-name sorting retain their existing owners.
- Voluntell (single and range) is permitted on **past shifts** so coordinators can correct the rota retroactively; capacity ceiling and overlap checks still apply. Self-signup remains unavailable for past shifts (a browsing-window property, not a hard service guard). In the department admin view, past and future shifts are managed through the **same Manage control**: a unified panel listing confirmed humans with **Remove** (always), plus **Mark No-Show** and **Bail Range** only when the shift is past (post-shift corrections). Past shifts additionally list no-show/bailed humans as read-only history. The **Voluntell** control is available on all shifts.
- Range signups (build/strike rotas) create signups for every all-day shift in the date range under one `SignupBlockId`; conflicts and capacity are reported as warnings, not failures (provided at least one slot is available). The whole block is bailed/approved/refused atomically by `BailRangeAsync` / `ApproveRangeAsync` / `RefuseRangeAsync`.
- "Active event" has one home: Settings' `SaveEventSettingsAsync` enforces at-most-one-Active row. Shifts' knobs row carries no `IsActive` invariant of its own — `SaveKnobsAsync`/`CreateRotaAsync` no longer check or set it (nobodies-collective/Humans#1631). A knobs row is created on demand: the first rota or knob edit against an event id Settings knows about creates it.
- Shifts settings require explicit browsing, volunteer-cap and reminder fields before reading the active event or saving. Missing fields cannot close browsing, remove a cap or reset reminder timing. An explicitly blank cap still removes it; explicit false and zero remain valid.
- Rota create/edit forms require explicit priority, signup policy, and period. Omitted choices cannot reset existing settings; explicit zero-valued choices remain valid. Department and rota ownership checks precede form validation.
- Bulk staffing forms require each day row’s offset, minimum and maximum. Event generation requires both range endpoints, staffing limits, and every time slot’s start and duration. A missing value rejects the whole form before generation; a complete sibling row cannot be saved alone. Explicit day zero, zero minimum and midnight remain valid after department authorization.
- Shift create/edit forms require explicit day, start time, duration, minimum and maximum staffing before a write. Omission cannot move or resize a shift or replace staffing with initializer defaults. Midnight, day zero, zero minimum and the unchecked Admin checkbox remain valid; all-day edits post their hidden time and duration. Existing department and shift ownership checks run first.
- Rota period (Build, Event, Strike, All) determines the shift creation UX (all-day vs time-slotted) and signup UX (date-range vs individual). Day offsets entered in the create/edit shift form must fall within the rota's period range. The per-period windows are Build `[BuildStartOffset, -1]`, Event `[0, EventEndOffset]`, Strike `[EventEndOffset + 1, StrikeEndOffset]`, All `[BuildStartOffset, StrikeEndOffset]` — both edges inclusive. Bulk all-day staffing validates the entire day set against the same bounds before inserting any shifts, including All rotas. Coordinator range-voluntell offers this full window for All rotas, rather than only Strike dates.
- A rota may only be created on a non-system team (`SystemTeamType.None`) and only against a real Settings cycle (any status, not just active); both are rejected with an `InvalidOperationException` rather than a result object, because the create form cannot offer an invalid target.
- A rota may only be **moved** to a top-level department: the target must exist, have no `ParentTeamId`, not be a system team, and not already own the rota. Each rejection returns a `RotaMoveResult.Failure` with its own message and writes no audit entry.
- Shift create, update and both bulk-generation paths require `MinVolunteers ≥ 0`, `MaxVolunteers ≥ 1` and minimum ≤ maximum. Timed durations must be positive and finite; all-day durations remain ignored. Invalid inputs return an operator refusal before changing rows or generating any shifts.
- Bulk build/strike staffing generation is **additive**: day offsets that already have a shift on the rota are skipped rather than updated, so re-submitting the grid never clobbers existing staffing. When the same day appears twice in one submission the last entry wins.
- Shifts knows nothing about health data. Medical conditions are Users' (revealed, audited, on the member's profile page); food answers are Cantina's.
- When shift browsing is closed (`IsShiftBrowsingOpen = false`), regular volunteers can only see shifts if they already have signups (`hasSignups = true`). Coordinators and privileged roles can always browse. Sign-up and range sign-up are also gated by this flag.
- Dashboard paid-human counters, ticket-holder engagement/non-ticket classification and ticket-sales trends include only paid orders marked `TicketOrderInfo.IsCurrentEvent` by Tickets. Historical-event purchases never contribute, even when bought inside the displayed trend window; existing buyer deduplication and date-window rules remain unchanged.
- `ShiftManagementService` directly computes coordinator activity, overview and trend reports. Each result composes cached rota rows with the existing public Teams, Users and Tickets reads. Hierarchy roll-up, query order, sub-period filters, local-day bucketing and cancellation are unchanged. Parent closure and staffing aggregation remain pure `ShiftStaffingAggregation` calculations; inclusive day bounds remain on `BuildSubPeriodClassifier`. No DI registration or public contract is added.
- `ShiftManagementService` directly computes staffing snapshots, department coverage pies, daily staffing, coverage heatmaps, overall coverage and duration breakdowns from cached rota rows. Day-overlap/day-list projection, shared department selection, calendar/query order, visibility filters, team bucketing, slot caps, day boundaries and cancellation are unchanged.
- Aborted cold metric loads propagate cancellation without caching partial results.
- Day toggles reject HTTP redirects and retain the displayed row with localized failure feedback. Only the endpoint’s explicit `X-Redirect` header navigates; account-status pages cannot replace a shift row.
- No-show history reads carry caller cancellation through signup and event-calendar lookups.
- Signup creation and confirmation share an in-process gate across single, range, member and coordinator paths. Duplicate and capacity checks see prior committed enrollments; the gate is released after the save, before audits and notices.
- Early-entry freeze: after Settings' `EarlyEntryClose`, non-privileged humans cannot sign up for, range-sign-up to, bail from, or have approval issued on Build-period shifts. Admin/ShiftsAdmin/dept coordinators bypass the freeze.
- Voluntelling and signup overlap detection rejects a target shift whose absolute time range intersects any of the user's existing Confirmed signups. The check uses event-timezone-resolved absolute instants. Single and range signup use the same confirmed-only rule; Pending signups only reserve their exact shift against duplicate signup. Range signup and range voluntell also treat multiple selected all-day shifts on the same date as a conflict, skipping that date where conflict skipping applies. Range approval rechecks existing confirmed commitments and overlaps within the selected block, reporting the dates as warnings while retaining the same coordinator override as single approval.
- Individual shift create/edit and event-slot generation refuse durations outside NodaTime’s supported range before changing rows. Timed durations must remain positive and fit the existing whole-second storage without truncation; sub-second and fractional-second values are refusals. All-day create/edit still accept the ignored zero duration sentinel, but non-finite or unrepresentable values are refused before conversion. Operator forms use the existing result feedback.
- The same configurable shift writes refuse intervals whose absolute or event-local start/end falls outside years 0001–9999, using the shared shift time resolvers. Generated slots are checked before the batch save; a later invalid slot leaves no earlier slots behind. Positive multi-day shifts remain valid when their full interval fits the calendar.
- All-day shifts cover the standard work block **08:00–18:00** local time (`Shift.AllDayWindowStart` / `Shift.AllDayWindowEnd`). Patterns outside this window must be modeled as regular time-slotted shifts, not as `IsAllDay = true`. The window is computed at read time by `GetAbsoluteStart` / `GetAbsoluteEnd`; the `StartTime` and `Duration` columns on `IsAllDay` rows are don't-care and must never be used directly for overlap math or staffing calculations.
- All dashboard endpoints on `ShiftDashboardController` (and its analytics methods on `IShiftManagement`: `GetDashboardOverviewAsync`, `GetCoordinatorActivityAsync`, `GetDashboardTrendsAsync`, `GetCoverageHeatmapAsync`, `GetDailyDepartmentStaffingAsync`, `GetShiftDurationBreakdownAsync`, `GetPostEventStatsAsync`) sit behind the controller's `ShiftsPolicies.DepartmentRead` policy; `PostEventStats` narrows to `ShiftsPolicies.Read` (Admin/Board/ShiftsAdmin); `SearchVolunteers` and `Voluntell` narrow to `ShiftsPolicies.Manage` (Admin/ShiftsAdmin). The services themselves are auth-free per design rules.
- **Coordinator dashboard metric definitions** (authoritative; unit tests pin these):
  - **Shift inclusion filter** — a shift is included iff `!shift.AdminOnly` and `shift.Rota.IsVisibleToVolunteers`. Matches the public browse-surface definition.
  - Overview totals and department/subgroup rows share `ShiftStaffingAggregation.AggregateShifts` for filled-shift counts, capped filled slots and per-period staffing.
  - **Filled shift** — `COUNT(Confirmed signups) >= shift.MinVolunteers`. Pending signups are not counted toward filled.
  - **Ticket holder** — a `User` with at least one `TicketOrder` where `PaymentStatus = Paid` and `MatchedUserId = user.Id`. Multiple paid orders for the same user still count as one ticket holder.
  - **Engaged ticket holder** — a ticket holder with >=1 non-Cancelled `ShiftSignup` in the event (any status except Cancelled).
  - **Non-ticket signup** — a user with >=1 non-Cancelled `ShiftSignup` in the event AND zero paid `TicketOrder`s matched to them.
  - **Stale pending** — a `ShiftSignup` where `Status = Pending` and `CreatedAt < now - 3 days` and the shift belongs to the event. The 3-day threshold is hard-coded.
  - **Coordinator activity row inclusion** — a team appears iff it has >=1 pending signup on a shift in the event; the dashboard page builder sorts roots and subgroups by their subtree’s oldest coordinator `LastSignInAt` first (never/no coordinator first), ties broken by ordinal team name, and sorts each coordinator list oldest-first. The service supplies the hierarchy, login times and pending counts without display ordering.
- **Dashboard presentation:** overview shows capped filled slots against maximum slots, with period fill badges when no phase is selected (green at ≥80%, amber at ≥60%, red below) and a warning for stale pending requests. Ticket-holder, engagement and non-ticket values remain computed but the overview views currently replace them with Not available; the ticket-sales line is also hidden in the trends chart. This display switch is not an authorization boundary. Department totals equal their subgroups plus Direct; the display-ordering rule below owns their ordering. Expand a department for phase rows or its subgroups. The urgency accordion groups rota/department staffing and exposes assignment controls only under `ShiftsPolicies.Manage`; coordinator activity is visible only under `ShiftsPolicies.Read` and marks logins older than seven days or never as stale.
- Trends offer 7/30/90-day or All windows. The page builder loads the full series once; browser controls slice it without a round trip, with links as fallback. New-signup, paid current-event ticket-sale and last-login counts are bucketed by event-local date. DAU uses only each human's latest login, so historical buckets undercount; the login line is dashed and explains this limit. Daily staffing, duration breakdown and coverage heatmap panels appear for the applicable selected phases.
- The Community dashboard gives Board and Admin a count of signup records created for the active event across all statuses. It uses the last 28 complete UTC days and omits the series when no event is active.
- The dashboard filter has two mutually exclusive modes selected via the same UI: **period mode** (Set-up / Event / Strike with optional sub-period for Build) and **date-range mode** (start + end inputs). Picking a period auto-populates the date inputs as a visual cue but the server still uses period+sub-period as the filter. Manually editing a date clears the period+sub-period selection so the date range becomes the filter. The server defends the same mutex: when both period and dates arrive on a single request, period wins for filtering (dates round-trip back to the inputs but are not applied as bounds). End-date input enforces `min = startDate` so the user cannot pick an end date before the start. In date-range mode each bound is independent: supplying only a start date filters from that day onward and only an end date filters up to that day — a missing bound stays unbounded rather than collapsing the range to the single supplied day. An inverted range (start after end) is defensively swapped.
- Browse phase-card dates, Volunteer Tracking preset/whole-event ranges, and the dashboard build countdown share `ShiftFilterResolver.ResolvePeriodRange`. Build ends the day before gate opening; Event ends at `EventEndOffset`; Strike starts the following day and ends at `StrikeEndOffset`. Date endpoints are inclusive.
- All dashboard analytics methods on `IShiftManagement` accept an optional `BuildSubPeriod? subPeriod = null` parameter. When set, it narrows the filter to that sub-window using `BuildSubPeriodClassifier.BoundsFor`. Sub-period is meaningful only when `period == ShiftPeriod.Build` — calls with sub-period set against any other period are treated as if sub-period is null.
- `ShiftsDemoStory` (outside Production only) gives each demo department Build, Event and Strike rotas on the active event, and each demo subteam an Event rota, with shifts and a mix of confirmed, pending, bailed and refused signups from the demo cast. It never creates or changes the event or its settings; with no active event it skips. Retire bails the cast's confirmed signups and deletes the rota through `DeleteRotaAsync`, so a rota a tester signed up to is left behind.
- Signup status at creation is determined solely by the rota's `Policy`: Public rotas auto-confirm immediately, RequireApproval rotas park signups as Pending for coordinator review. A volunteer's admission/consent status does **not** affect this — a not-yet-admitted user (e.g. mid-`/OnboardingWidget`, consents unsigned) who signs up on a Public rota gets a Confirmed slot before finishing consents. Tracking down committed-but-unconsented volunteers is a business/coordinator concern handled out-of-band, not a signup-time gate.
- Department-filter rollup mirrors the pie bucketing across browse (`GetBrowseShiftsAsync`), urgency (`GetUrgentShiftsAsync`), and dashboard staffing (`GetStaffingSnapshotAsync`): filtering by a department returns rotas owned by the department itself **plus** rotas on its non-promoted sub-teams. Promoted sub-teams (`IsPromotedToDirectory = true`) have their own pie and filter separately. Resolution lives in `ShiftStaffingAggregation.ResolveDepartmentTeamIds`; the readers filter by the resulting flat team-id set, so the service layer is the only place that knows about the hierarchy.
- Rota-owning department options are ordered by name with ordinal comparison in the browse/dashboard page builders and volunteer-tracking controller. The gallery directly selects the minimum ordinal department name, then the minimum ordinal rota name, retaining the first supplied row on ties. Department rota ordering belongs to the admin page builder; the admin builder sorts before assembling pending signups. The dashboard builder orders daily staffing departments ordinally and heatmap rows by department then rota name, ignoring case. It also orders overview departments by ascending slot fill percentage then ordinal name, with direct subgroups first and remaining subgroups ordered by the same fill/name rules. The service supplies the team ids/names without display ordering; export services use them only as name lookups. Duration buckets are ordered all-day first, then by hours, in the dashboard builder. Browse, row-refresh, onboarding and gallery signup lists are ordered confirmed-first, then by name ignoring case with ordinal comparison, in `ShiftBrowseMapper`; the service returns those lists without display ordering.
- **Department coverage pies** (rendered above `/Shifts`, see [feature](features/department-coverage-pies.md)):
  - The filter hint remains visible and dismissible when browser storage is unavailable. Dismissal is remembered across visits when local storage works; otherwise it lasts for the current page.
  - Pie eligibility = `Team.IsInDirectory` (top-level department OR promoted sub-team). Non-promoted sub-team rotas roll up into their eligible immediate parent's pie; without that bucket the rota is dropped from pies.
  - `AdminOnly` shifts and rotas with `IsVisibleToVolunteers = false` contribute zero hours regardless of viewer privilege.
  - Requested hours = shift hours × `MaxVolunteers`; filled hours = shift hours × min(confirmed signups, `MaxVolunteers`), so a pie never exceeds 100 %. Other signup statuses contribute nothing. Only buckets with positive requested hours render.
  - The active browse date window (including a selected day) filters shifts by gate-opening date plus day offset, inclusively; department and tag choices do not narrow the pies. Tooltip and accessible label expose filled/requested hours. Clicking a pie toggles `departmentId`, preserving the date window; the selected pie is highlighted.
  - All-day shifts contribute the standard 08:00–18:00 window's duration per slot, never `Shift.Duration` directly.
  - Service (`IShiftManagement.GetDepartmentCoveragePiesAsync`) returns rows without display ordering; the "promoted sub-team next to its parent" display ordering (siblings alphabetically) is applied in `ShiftBrowsePageBuilder.OrderPiesGroupedByParent` (display ordering belongs in view-model assembly).
- Availability and tag-preference forms reject malformed bound lists with HTTP 400 and a Warning before replacing saved selections. Missing users still receive Challenge; an omitted list deliberately clears the selections.
- Shared volunteer-search scripts serialize URLs and labels as JavaScript-safe JSON, preserving translated accents, apostrophes and line breaks without HTML entity text. The member availability calendar’s selected-day counter preserves its localized label through the same JSON encoding.
- Daily staffing-hour charts count only the elapsed portion of each shift within that event-local calendar day, multiplied by its maximum volunteer slots and grouped by rota priority. Overnight shifts split across days without duplicating hours; daylight-saving days use their actual elapsed length. Daily slot and signup counts still include every overlapping shift. The staffing snapshot, department-by-day counts and coverage heatmap share the same strict overlap predicate over absolute shift times and event-local day boundaries; a shift ending exactly at a day’s start or starting at its end is excluded.
- Workload uses the active event's complete shift set, including hidden rotas and AdminOnly shifts. Per-person rows include Pending/Confirmed signups or current role holders with estimates: only Confirmed contributes shift hours, mapped by the shift's computed period. Each holder receives the full annual `EstimatedHours`, mapped by `RolePeriod` into Year-round/Build/Event/Strike; null estimates and roles on inactive teams contribute nothing. Role hours use current holders, without an event-year history. Per-rota rows require at least one shift; department rows group by the owning team itself, without parent rollup, and also include teams with role estimates. Role estimates add estimate × slot count to planned hours and estimate × assigned slots to filled hours, but never change shift slot counts or slot coverage. The controller defaults to people by total hours descending then ordinal name, rotas by ordinal team/rota name and departments by ordinal team name; the view supports column sorting. It holds no cache beyond the shared rota-row source.
- Volunteer Tracking reads build-window Confirmed/Pending signups on Build or All rotas for the active event. The main cohort excludes NotAttending declarations for the event. The unbooked cohort requires Ticketed/Attended participation, declared availability inside the build window and no eligible build signup; a Pending signup already moves the human to the main cohort. Participation is read through Tickets' public interface.
- Both tracking heatmaps span `[BuildStartOffset, 0)`. Main-cell precedence is camp set-up, outside the expected window, Confirmed, Pending, day off, then Gap. The expected window starts at the first eligible signup and ends at camp set-up or gate opening; all Gap cells count, including future days. The unbooked projection uses camp set-up first, then available dates before today as AvailableUnbooked, available dates today/later as AvailableExpected, otherwise NotAvailable. Only AvailableUnbooked counts as unbooked work. Main rows sort by gaps descending, last eligible signup offset ascending and burner name ignoring case; unbooked rows sort by unbooked count descending, first available date and the same name comparison. Filters may hide zero-gap rows, camp-setup rows or the unbooked section. Summary counts reflect the resulting displayed lists.
- The profile build strip is a separate single-user projection, not filtered by participation/cohort membership. Its cell precedence is camp set-up, signup, day off, expected-window gap, past declared availability, future/today declared availability, then Outside; each cell also retains its independent declared-available flag. `ShowAvailabilityControls` is true on this host and false on the tracking page. Profile authorization and audit rules remain as documented below.
- **Admin workload totals:** rota and department shift totals share the same calculation: confirmed slots are capped per shift, pending signups contribute only to the pending count, and all-day hours use the standard 08:00–18:00 window. Department role hours, from Teams' old roles still to move plus Roles' team roles on active teams (`IRoleService`), are folded in afterward, multiplying estimates by planned/filled slots in decimal arithmetic so integer intermediate products cannot wrap. People and departments with estimated role hours appear even before the active event has any shifts; their shift counts remain zero.
- **Browse-page day filter** (`?day=yyyy-MM-dd`, see [feature](features/day-filter.md)): a single-day selection overrides the phase-card and date-range filters and forces the flat rota list to rank by total remaining slots descending instead of urgency score, so fully-booked rotas sink to the bottom rather than being hidden. The day choice composes with department and tag filters; the urgency/department sort toggle is hidden while it is active. The dropdown defaults to All Days and auto-submits an ISO date, preserving bookmarks. Its chronologically ordered option list (`ShiftBrowsePageBuilder.BuildDayOptionsAsync`) comes from an unfiltered browse query with the same visibility flags, so it contains every browsable shift date and does not shrink with other filters. Labels combine the localized build sub-period (or Event/Strike) with weekday, day and month.
- Volunteer-tracking page, workbook export and Early Entry projection pass caller cancellation through their department-name reads. A cancelled department read aborts export construction before its audit entry.
- Volunteer-tracking workbook weekday and date headers use Base’s invariant formatters: English three-letter weekdays and `dd/MM/yyyy` dates, independent of the request UI culture.
- **Volunteer-tracking export colours are derived, never stored.** `TeamPalette.ColorFor(teamId)` indexes a fixed 20-entry palette by the first four bytes of `SHA256(teamId.ToString("D"))`; there is deliberately no `Team.HexColor` column and no migration behind it. The `"D"` Guid format is load-bearing — an Id-formatting change would re-colour every team. Changing the palette's length **or** order re-maps existing teams too, so exports taken either side of such a change are not colour-comparable. Two teams landing on the same colour is accepted; row grouping keeps them distinct.

Invalid rota and shift edits redisplay the team shift page without saving. Only the submitted editor opens with its attempted values and validation errors; other editors retain their persisted values.

- **Member dashboard off season:** when the active event settings carry `IsOffSeason`, `DashboardShiftsViewComponent` treats shift browsing as closed and replaces the "Get involved" callout and the Shifts/Teams/Camps tri-card row with a one-line "season wrapped" note for Volunteers.
- **Member dashboard shift card:** while shift browsing is open, a pending signup or a confirmed signup ending after now in the active event selects the signup card. The host computes only that presence flag from `IShiftView`; `ShiftSignupsViewComponent` renders signup details. Its admin header pairs the localized signup title with the subject rendered through Human by ID; callers cannot override the name. Self mode retains the generic localized title. Past-signup status badges on My Shifts and the signup card use the site UI language in all supported cultures. The volunteer signup card also localizes its title, bucket headings, counts, all-day labels and remaining-history count. My Shifts and the signup card reuse the localized unknown-team label when a team lookup has no result.

- **Copying an event's rotas** (`CopyEventRotasAsync`, nobodies-collective/Humans#1312): copies every source rota of an active, non-system team into the active event with its name, description, practical info, priority, policy, period and tags, and every shift with its day offset, start time, duration, all-day flag, min/max volunteers, admin-only flag and description. Copies start with `IsVisibleToVolunteers = false`. A team that already has any rota in the active event is skipped, so a re-run only fills missed teams and never overwrites a lead's work. A shift whose day falls outside its rota's period in the active event is left out and reported. Signups, signup blocks, availability, day-offs and camp set-up markers are never copied. A missing Shifts knob row for the active event is created with the source's build sub-period starts; an existing row is untouched and `IsShiftBrowsingOpen` is never copied. Refused, with nothing written, when there is no active event, the source is unknown, or the source does not open before the active event. The Shifts dashboard shows Admins a reminder linking to the copy page while the active event has no rotas.

## Negative Access Rules

- Self-signup, including all-day ranges and onboarding, requires an existing `UserState.Active` account. Privileged/conflict flags do not bypass account eligibility. Named Active humans may still sign up before consent completion; explicit admin-on-behalf Voluntell paths retain their own authorization.
- Missing dietary info never blocks a signup (nobodies-collective/Humans#2104): no Sign-Up button is disabled for it and no signup path consults Cantina.
- Cantina's advisory dietary-missing banner (the `IShiftsPageBanner` slot) suppresses operational failures so the Shifts page renders.

- Regular humans **cannot** manage rotas or shifts. They can only browse and sign up.
- Coordinator range assignment requires both day offsets and rejects missing or malformed
  values with 400 after department authorization and rota ownership checks, before enrollment.
  Explicit day zero remains valid input.
- Range signup and assignment localize missing rota, empty range, already-assigned range, fully conflicting range, fully booked range and restricted-range rejections in all supported cultures. Multi-day signup also localizes duplicate-day and time-conflict summaries, partially full shift and early-entry warnings, and the nothing-to-add result.
- Duplicate signup, missing shift, closed browsing, restricted shift, closed early-entry signup and full-shift rejections use the localized Shifts resources across their single, range and coordinator assignment call sites. Single-shift time conflicts (including the missing-team label) and advisory early-entry-capacity warnings also use those resources; capacity warnings identify the day and do not block signup.
- Regular humans **cannot** approve, refuse, or bail other humans' signups. Single bail refuses Refused, Cancelled and NoShow signups with localized feedback instead of attempting an invalid transition; their recorded history is unchanged. Single and range bail rejections (including early-entry closure) use the localized Shifts resources, as do shared signup-not-found and missing-calendar errors; the signup modal uses the shared localized close label.
- Regular humans **cannot** voluntell other humans.
- Regular humans (no team coordinator / management role anywhere) **cannot** see the cross-department shift dashboard.
- Department coordinators / sub-team managers **cannot** see the dashboard's coordinator-activity panel or trigger the per-shift voluntell action — the coordinator-activity panel stays on `ShiftsPolicies.Read` (Admin / Board / ShiftsAdmin) and the voluntell action on `ShiftsPolicies.Manage` (Admin / ShiftsAdmin). The page entry is on the wider `ShiftsPolicies.DepartmentRead` policy.
- Department coordinators **cannot** manage rotas or approve signups outside their own department.
- Sub-team managers **cannot** manage rotas or approve signups outside their own sub-team (not siblings, not parent department).
- Only Admins can copy a past event's rotas (`/Shifts/Admin/Copy`); ShiftsAdmin, Board, coordinators and volunteers are refused. Anyone who can manage a team's shifts can still publish its copied rotas with the visibility toggle.
- Settings saves resolve the current account through Users before event reads. Merged sessions audit the surviving account; missing accounts receive Challenge. Actor lookup cancellation propagates before any write or audit.

## Triggers

- Coordinator staffing-period, shift generation/creation, rota-move, rota-deletion and range-bail guardrail rejections return results and remain Warning logs with their identifiers and reason, without exception stacks. Build/strike dates outside their period return a refusal before any insertion. Unexpected staffing, shift-creation and rota-move dependency exceptions propagate instead of being displayed as guardrail feedback.

- Personal calendar feed summaries localize the Pending marker through the existing Shifts resource set; authored rota and department names remain unchanged.
- Coordinator coverage-gap inbox prompts group recipients by supported saved language, falling back to English when the preference is unavailable or unsupported. Titles, descriptions, action labels and calendar dates use that language in all supported cultures. A dispatch failure for one language group does not block the remaining groups; saved signup outcomes remain unchanged. Notice delivery carries the live recipient ID from the same lookup as the saved language; merged aliases cannot strand new inbox rows on archived accounts. Grouped recipients are deduplicated by that live ID.
- Every signup state change writes an audit log entry. Routine signup activity sends no coordinator inbox alert; `ShiftSignupChange` is retired. Action set: `ShiftsAuditActions.ShiftSignup{Created,Confirmed,Refused,Voluntold,Bailed,Cancelled,NoShow,Reassigned}`. `ShiftSignupCreated` fires on every self-signup (Pending or Confirmed) so the creation moment is always traceable. Single and range signup creation audits honor an explicitly supplied actor, defaulting to the volunteer when absent; the related user remains the volunteer. `ShiftSignupConfirmed` fires only on the later Pending → Confirmed transition by an approver. `ShiftSignupReassigned` fires once per account-merge fold (re-FK of signups from source to target).
- Approving or refusing a signup (single or range) sends the volunteer a `ShiftSignupReviewed` informational notification in their saved language, linking to `/Shifts/Mine`: one per review, naming the shift's date (weekday, month and day in the volunteer's language) for a single signup and the count for a range. A refusal carries the coordinator's reason as its body; a pending signup auto-refused because its shift filled carries a localized "shift filled up" body, even when the rest of its range was approved. No notice is sent when the reviewer is the volunteer, when every reviewed shift has already ended, or when the event calendar is missing. Best-effort like `ShiftAssigned`: failures are logged and never roll back the review.
- Voluntelling additionally fires a `ShiftAssigned` informational notification to the assigned volunteer (best-effort; failures logged but do not roll back the signup). Single-shift and range notices share dispatch and failure handling, with failures logged against the recipient and first signup ID. They use the volunteer’s saved supported language, with English fallback for missing/unsupported language or lookup failures; a single-shift notice names the shift's date in the volunteer's language; one-shift ranges use a singular message and the action reuses the localized browse-shifts label. This volunteer-facing notification is **suppressed for past shifts**: a single-shift voluntell skips it when the shift has ended (`shift.GetAbsoluteEnd(es) <= now`); a range voluntell skips its single aggregate notification when *every* assigned shift is already past. The audit entry is always emitted regardless of shift timing.
- When cancellation first drops an upcoming shift below `MinVolunteers`, a `ShiftCoverageGap` prompt (priority High, keyed by shift ID) goes to eligible department coordinators. The title names the rota and date in the coordinator’s language. Further losses in the same gap do not renew it. Refilling, deleting the shift or rota, or ending the gap through a staffing edit resolves it. Started shifts supply neither prompts nor work. Pending withdrawals send no coordinator alert. Live coverage work remains available even if delivery fails, and new coordinators inherit the queue without replayed alerts.
- Range signup, range voluntell, range bail, range approve, and range refuse all use a shared `SignupBlockId` and operate on the entire block atomically (with per-shift filtering for capacity/conflicts on creation paths).
- Copying an event's rotas writes one `ShiftsAuditActions.ShiftsCopiedFromEvent` entry per team copied (entity = the team, actor = the Admin, with rota and shift counts and both event names), then sends each copied team's coordinators a `ShiftsReady` informational notice in their saved language, linking to `/Teams/{slug}/Shifts`. A notice failure for one team is logged and never undoes the copy or blocks the other teams.
- Moving a rota to a different team writes an `ShiftsAuditActions.RotaMovedToTeam` log entry and updates `Rota.TeamId` via a targeted update (only `TeamId` + `UpdatedAt` are marked modified).
- Sending the team-wide coordinator message writes one `ShiftsAuditActions.CoordinatorTeamRotasMessageSent` entry per dispatch — not one per recipient. Both per-rota and team-wide audit entries and operator success messages report successful send requests, not queued or delivered emails: Email may suppress an opted-out recipient without throwing.
- `GET /Shifts/Dashboard/VolunteerTracking/ExportXlsx` requires a resolved actor and records `VolunteerTrackingExported` after its model is built, including empty exports. The event, date range, department filter and emitted human-row count are audited, without names or schedule details in the audit description. Burner names and schedules leave the system in the existing workbook, so the hard export-audit rule applies; the workbook still contains no legal names or emails. Early Entry provider reads do not generate workbook-export audits.
- Workbook export rejects query-binding errors, malformed or incomplete custom dates, and unrepresentable timezone-converted bounds with HTTP 400 and a Warning before building export data. A selected period/sub-period ignores explicit date text; omitted dates retain the whole-event default, and reversed valid dates are normalized.
- The workbook builder orders departments by total confirmed team hours descending, then name (ordinal, case-insensitive), and people by first shift day ascending, then playa name with the same comparer. The export service retains those facts on internal models without display sorting; primary-team and daily colour-winner selection remain service-owned.
- Deleting a rota or shift is rejected if any signup is in Confirmed state. Deleting an allowed rota or shift removes all of its signups together with it; it does not create cancelled historical signup rows for a removed shift. Each removed Pending request records `ShiftSignupCancelled` with the coordinator actor and requesting user after the cascade commits. Already-closed signup history is not recorded as a new cancellation.
- Signup merge updates volunteer, enrolled-by and reviewed-by references together in one save, including actor references on other humans' signups. Existing survivor signups win ownership collisions. The merge audit counts touched/dropped rows once; the rota cache reloads every rota afterwards. Review timestamps, statuses and reasons are preserved.
- When an account merge accepts, the section's `IUserMerge` implementations re-FK its user-keyed rows from source to target: `ShiftSignupService` moves `ShiftSignup` rows (volunteer / enrolled-by / reviewed-by references), `ShiftManagementService` moves `VolunteerEventProfile` + `VolunteerTagPreference` (with conflict resolution since both are `(UserId)`-unique), `VolunteerTrackingService` moves `GeneralAvailability` and `VolunteerBuildStatus` (source-only rows move; the survivor's row wins when both accounts have one for an event). Called only by `AccountMergeService.MergeAsync` (Users section) through the `IUserMerge` fan-out, via `CachingShiftService`, which runs the keyed inner merges and reloads every rota.

- Rota names in notices may outgrow the 200-character title limit. Shifts sends full copy to Notifications, which bounds stored previews by Unicode character, preserving the full title and existing detail in the body; short notice copy is unchanged.

## Cross-Section Dependencies

### Inbound — the public contract (`Contracts/`)

Everything outside the section reaches Shifts through the public types in its `Contracts/`
folder (namespace `Humans.Shifts.Contracts`), never through `IShiftManagement` / `IShiftSignupService` (both
declared `internal`; they serve the section's own call sites by inheriting the contract). `IShiftSeeding` and
`IShiftSignupSeeding` sit in the same folder but are `internal`: only the section's demo story and the integration tests use them.

| Contract interface | What it carries |
|---|---|
| `IShiftService` | Pure reads with an external caller — whether someone manages or approves shifts anywhere, department lookups, browse shifts, rota search, and one rota by id. |
| `IShiftSignups` | Sign up, sign up a range. |
| `IShiftView` | Per-user projections (issue #720), with signups from the rota cache. |

Everything else on the two full interfaces — rota and shift CRUD, bulk generation, the
coordinator dashboard's aggregates, the coverage heatmap, post-event stats, the
approve/refuse/no-show review surface — has no caller outside the
section and is not in `Contracts/`. The active-burn read (`IBurnSettingsService` → `BurnSettingsInfo`), volunteer
profiles, the build strip, no-show history and the staffing snapshot are section-internal too.

**Team page parts.** Shifts fills Teams' `ITeamShiftsParts` slot (declared in `Teams.Contracts`). `Box` is the
shifts card on a team page: slots filled, humans signed up and pending signups over the team and its sub-teams in
the active event, plus a Manage Shifts link for a department manager by role or a coordinator of the team. Teams
shows it only to signed-in members with a profile, on non-system teams. `AdminRowCell` is the pending-signups cell of
the admin team list, counting a signup range once and linking to the team's shift admin page for Board and Admin.

**Profile parts.** Shifts fills two Users slots through `IUserPart`: on another member's profile
(`UserPartSlots.Profile`), a card with their signups, build strip and no-show history, shown only to a
coordinator or a privileged signup approver and never on one's own profile; on the admin human-detail page
(`UserPartSlots.AdminDetail`), their signups.

### Outbound

- **Audit actions:** declared on `ShiftsAuditActions` (`src/Sections/Humans.Shifts/ShiftsAuditActions.cs`), one `AuditActionDefinition` each, written through `IAuditLogService`: `ShiftSignupConfirmed`, `ShiftSignupRefused`, `ShiftSignupVoluntold`, `ShiftSignupBailed`, `ShiftSignupNoShow`, `ShiftSignupCancelled`, `RotaMovedToTeam`, `ShiftSignupCreated`, `ShiftSignupReassigned`, `VolunteerCampSetupSet`, `VolunteerCampSetupCleared`, `VolunteerDayOffMarked`, `VolunteerDayOffCleared`, `CoordinatorRotaMessageSent`, `CoordinatorTeamRotasMessageSent`, `VolunteerAvailabilitySet`, `VolunteerAvailabilityCleared`, `VolunteerTrackingExported`, `ShiftSettingsUpdated`.
- **Search (contributor):** Shifts' `Section` is an `ISearchContributor` — the `Shift` category (`Shifts_Search_Category`, weight 30) maps `IShiftService.SearchAsync(query, int.MaxValue)` rota hits to `SearchHit`s. `/Search` renders every rota hit through this section's own public `<vc:shifts-search-result key>`, which reads the rota via `IShiftService.GetRotaAsync` (per-rota cache) and stitches the owning team's name itself. `RotaSearchHit` is `(RotaId, Name, Score)` — Search passes the id and no display fields (nobodies-collective/Humans#1062). `GetRotaAsync` applies no visibility filter: the id came from a filtered search and the destination page enforces access (nobodies-collective/Humans#985). Shifts does not depend on Search.
- **Teams:** `ITeamService` — rotas belong to a department or sub-team. Used for `GetTeamsAsync`, `GetTeamAsync`, `GetTeamBySlugAsync`.
- **Roles:** `IRoleService.GetRolesAsync` — team roles' estimated hours in the workload report.
- **Permissions:** `IPermissionService` — `HasAsync` and `GetOwnersAsync` for `Shifts.Manage` and `Shifts.Approve`; Shifts declares both through `ISectionPermissions`.
- **Users:** `IUserService` — `GetUserInfosAsync` resolves display data (name, profile picture) for signup rows now that `ShiftSignup.User` nav is stripped. Also used by the dashboard activity computation and the volunteer search builder.
- **Auth:** `ISystemRoleService` (lazy-resolved) — role checks for `Admin`, `ShiftsAdmin` from `HasActiveRoleAsync`.
- **Tickets:** `ITicketService` — used by the coordinator dashboard to compute ticket-buyer cross-references from `TicketOrderInfo`; `GetAllParticipationsAsync` gives volunteer tracking each living user's participation status for the active event.
- **Audit Log:** `IAuditLogService` (append path, in Base) — every signup state change and rota move emits an audit entry.
- **Notifications:** `INotificationEmitter` — personal volunteer assignment/review outcomes and coordinator coverage prompts; `INotificationMeterContributor` supplies live upcoming gaps. No direct email-outbox dependency from this section. Its sources are declared in `ShiftsNotificationSources` (`src/Sections/Humans.Shifts/ShiftsNotificationSources.cs`), one `NotificationSourceDefinition` each: `ShiftCoverageGap` (actionable, to dept coordinators: confirmed count drops below min); `ShiftSignupChange` (retired); `ShiftAssigned` (informational, to the volunteer: coordinator voluntells a shift).
- **GDPR:** `CachingShiftService` is the `IUserDataContributor`, delegating to `ShiftSignupService` (export of signups, volunteer event profile, general availability, tag preferences) and `CancelActiveSignupsForUserAsync` (deletion).
- **iCal feed:** `ShiftSignupService` implements `Humans.Calendar.Contracts.ICalendarFeedContributor` (`Humans.Shifts` references `Humans.Calendar` for the contributor interface) — contributes the user's Confirmed and Pending shift signups (with rota/team name, shift description, and practical info) to the personal iCal feed assembled by `IICalFeedService`. Only active commitments (Confirmed + Pending) are exported; Cancelled/Bailed/NoShow history is excluded. Shifts is a **contributor only**: the subscription card, the feed URL and the token rotation live on `/Calendar` (Calendar owns the feed end to end), and no Shifts page renders them.
- **Cantina:** fills the `IShiftsPageBanner` slot (in `Contracts/`) with its dietary banner, rendered above `/Shifts` and `/Shifts/Mine` through `_PageBanners`. Shifts holds no reference to Cantina; the banner decides for itself whether to show and reads `HasQualifyingCantinaSignupAsync` from Shifts. Shifts pages show no dietary badges. Dietary info never gates a signup.
- **Users (account merge):** `CachingShiftService` is the section's `IUserMerge`, running the keyed inner merges of `ShiftManagementService`, `ShiftSignupService` and `VolunteerTrackingService`; `AccountMergeService.MergeAsync` fans out to it to re-FK Shifts-owned user-scoped rows from source to target (see Triggers).
- **Settings:** `ISettingsService` (`Humans.Settings.Contracts`) — the calendar authority as of nobodies-collective/Humans#1630, and "active event" authority as of nobodies-collective/Humans#1631. Internal `EventCalendarResolver` wraps it (memoized per request) and resolves the calendar by `Rota.EventSettingsId` via `GetEventSettingsByIdAsync`, or `GetActiveEventSettings` for active-event paths. There is no local fallback when the calendar can't be resolved. The resolver composes a `BurnSettingsInfo` with this section's build sub-period starts and browsing switch; the existing `IBurnSettingsService` resolves to the same scoped resolver, without a forwarding adapter or second repository read.
- **Early Entry contributor:** `VolunteerTrackingExportService` implements `IEarlyEntryProvider` — derives EE grants (earliest confirmed build-shift day − 1, source = that shift's team) for the cross-source EE roster. EarlyEntry reads this live on every call, so no signup, shift edit or rota move signals it.
- **Onboarding early-entry eligibility:** `GetBrowseShiftsAsync` computes `UrgentShiftInfo.EarlyEntrySignupsClosed` for each rota team using the cutoff and `CanApproveSignupsAsync` for `ShiftBrowseQuery.ViewerUserId`. An omitted viewer gets no exemption. The onboarding rota controls use this fact; signup writes retain their own enforcement.
- **Google (department shift lists):** Shifts implements Google's `IGoogleGroupMembershipSource` (`ShiftGoogleGroupSource`) alongside Teams, Camps, Workgroups and Governance, returning user ids only. It reads the rota cache, `ITeamService` for department prefixes and slugs, and Settings' active event.
- **Onboarding (downstream consumer):** Shifts fills Onboarding's `IOnboardingShiftsStep` slot with `OnboardingShiftsListViewComponent` (the rota tables are Shifts' presentation). The slot's args are plain ids, so Shifts references only the `Humans.Onboarding.Contracts` leaf; the name gate on `/Shifts` uses this section's own `Shifts_NameRequiredBeforeShifts` copy and redirects to the onboarding widget by route.

## Architecture

**Owning services:** `ShiftManagementService`, `ShiftSignupService`, `VolunteerTrackingService`, `EventCalendarResolver` (section-internal implementation of `IBurnSettingsService` — composes the Settings calendar and Shifts knobs in one scoped cache), `WorkloadService` (read-only aggregations, no DbSet writes)
**Owned tables:** `shift_rotas`, `shifts`, `shift_signups`, `shift_event_settings` (per-event knobs only — see Data Model), `shift_general_availabilities`, `shift_volunteer_event_profiles`, `shift_volunteer_build_statuses`, `shift_tags`, `shift_volunteer_tag_preferences`, `shift_rota_tags` (join table). `ticket_event_participations` is owned by Tickets (see Data Model); Shifts only reads it via `ITicketService`.
**Status:** (A) Fully migrated. The services live in `Humans.Shifts.Services` and route through `IShiftManagementRepository` / `IVolunteerTrackingRepository`. Cross-section links on Shifts-owned entities are bare Guid columns: no navigation property, no FK constraint.

- Services live in `src/Sections/Humans.Shifts/Services/` (`Humans.Shifts.Services`) and never import `Microsoft.EntityFrameworkCore`.
- `IShiftManagementRepository`, `IVolunteerTrackingRepository` (impls in `src/Sections/Humans.Shifts/Data/`) are the only code paths touching this section's tables via `DbContext`.
- **Own DbContext:** every owned table lives in `ShiftsDbContext` (`src/Sections/Humans.Shifts/Data/ShiftsDbContext.cs`); both repositories take `IDbContextFactory<ShiftsDbContext>`. Migrations under `Data/Migrations/` against `__EFMigrationsHistory_Shifts`, baselined by `20260810220204_BaselineShifts`. `ShiftsDbContext` declares no `EventParticipation` DbSet — that table is Tickets'.
- **Caching:**
  - **Rota cache (`CachingShiftService`).** Singleton `TrackedCache<Guid, ShiftAdminRota>` holding every rota with its shifts and signups across all events, served through internal `IShiftRotaRows`. It decorates every Shifts write interface; the inner services are keyed-only (`shift-inner`), so nothing writes around it. After each write, in `finally`, it takes one section-wide lock, reloads the touched rotas (found from the cached rows before they are replaced) and stores them; a missing rota is dropped. User-wide writes, merge, erasure and event deletion reload every rota. Warmup holds the same lock, so a refresh never lands mid-warmup. A failed reload empties the cache, and the next read warms it again. Knob, browsing-switch, profile and tag writes change no cached rows and only pass through. Browse and urgent-shift reads (the browse page, onboarding, the member dashboard cards and the gallery) filter these cached rows instead of querying the database, as do user-view signups (My Shifts, signup cards), the coordinator page's rota list, the rota, shift and signup ownership checks (`GetRotaAsync`, `GetShiftByIdAsync`, `GetTeamProbeAsync`), and the staffing reports (dashboard overview, trends and post-event stats, coverage, coordinator activity, the by-camp summary, the shifts summary pending counts per team), workload, the rota and team-rota coordinator emails and the rota recipient list.
  - `ShiftManagementService` holds no cache. Its permission checks read `IPermissionService`, which works from Teams' and Roles' in-RAM models. Dashboard figures (overview, coordinator activity, trends, coverage) are computed from the cached rota rows on every request. `VolunteerTrackingService` uses no cache.
  - **User views (`IShiftView`)** — nobodies-collective/Humans#720. `CachingShiftService` serves `IShiftView` and the section-internal `IShiftRowView`, delegating user views to a keyed Scoped `ShiftViewService`. A user view's signups (with their shift and rota) come from the rota cache, filtered to the active event, so they are never staler than that cache; profile, tag preferences and availability are a fixed number of bulk reads per call and are not cached. User views are keyed by user id and omit build status, which tracking and GDPR read separately. Nothing else is cached, so writes and Settings saves have nothing to evict. Per-user signup, tag-preference and availability reads on the browse/mine pages, the volunteer search builder, the Agent snapshot and the shift-profile page all go through `IShiftView`; `IShiftSignupService.GetByUserAsync` / `GetTeamProbeAsync` are the remaining per-user reads not on it (see `health.md` §5).
- **No cross-domain navs:** `Rota.Team`, `ShiftSignup.User` / `EnrolledByUser` / `ReviewedByUser`, `VolunteerEventProfile.User`, `VolunteerTagPreference.User`, `GeneralAvailability.User` do not exist. Display stitching routes through `IUserService.GetUserInfosAsync` and `ITeamService.GetTeamsAsync`.
- **Cross-section calls:** `ITeamService`, `IUserService`, `ISystemRoleService` (lazy), `ITicketService` (lazy, dashboard only), `IAuditLogService`, `INotificationEmitter`.
- **Architecture tests:** `tests/Humans.Shifts.Tests/Architecture/ShiftManagementArchitectureTests.cs`, `ShiftViewArchitectureTests.cs`.
- The preference wizard persists skills, quirks and languages on `VolunteerEventProfile`; preferred rota tags use the separate tag-preference write. Skills are Bartending, First Aid, Driving, Sound, Electrical, Construction, Cooking, Art, DJ and Other; languages are English, Spanish, German, French, Italian, Portuguese, Catalan and Other. Other text is stored with the `Other:` prefix. Existing unrecognized stored values survive edits.
- Optional time preference is one of Early Bird, Night Owl, All Day or No Preference, stored in `Quirks` alongside Sober Shift, Work In Shade, Quiet Work, Physical Work OK and No Heights. Loading extracts the time choice separately; saving replaces the previous time choice. A null choice leaves no time value, whereas No Preference is an explicit saved choice. Food and medical fields are not part of this form; Cantina and Users own them respectively.
- Shift-preference free-text skill/language fields accept at most 200 characters, matching their inputs. Invalid form submissions return the entered wizard with localized validation errors before creating or changing the profile.
- Shift-preference option labels and time descriptions use section resources; language names reuse `ToDisplayLanguageName` and Other uses `Common_Other`. Other free-text visibility follows the checkbox value, independent of its translated label. Submitted skill, quirk and language values retain their existing English vocabulary, including `Other:` free text.
- **Resource set:** `ShiftsResource.{resx,es,ca,de,fr,it,nl}` at the project root — every `Shifts_` key no other section's view binds (including the `Shifts_ShiftDash_`, `Shifts_VolTrack_`, `Shifts_ShiftInfo_`, `Shifts_EmailRota_`, `Shifts_EmailTeamRotas_`, `Shifts_GetInvolved_` and `Shifts_Dashboard_` families), the `Shifts_Summary_` keys of the team page's shifts card, and the `Shifts_Email_*` copy for the two coordinator messages `ShiftsEmails` builds (peterdrier/Humans#1651). Views bind it as `Localizer` and `SharedResource` as `SharedLocalizer` in `Views/_ViewImports.cshtml`; `ShiftsResource.cs`'s remarks name every key that stays in `SharedResource` and the renderer that pins it there — each is a reference cycle, since `Humans.Shifts` already references `Humans.Teams`. `ShiftsPageRenderTests` (`Humans.Integration.Tests`, a PR check) asserts no raw key reaches the HTML, in English and in Spanish.

### Repository surface

- **Volunteer tracking owner.** `VolunteerTrackingService` directly owns the coordinator heatmap and personal build-strip projections alongside audited availability, camp-setup and day-off mutations and merge reassignment. It constructs no reporting helper or forwarding layer. Participation filtering, cohort membership, each projection’s distinct cell precedence and gap counts, read order, repository ownership, cancellation and DI registration are unchanged.

- **Signup personal-data owner.** `ShiftSignupService` directly owns per-user signup summaries, no-show history, personal calendar items and the signup, profile, availability, build-status and tag-preference export slices alongside erasure and signup transitions. Historical team/event names, retained build statuses across merged identities, calendar inclusion/status labels, history ordering, slice keys, lazy Teams resolution and cancellation are unchanged.
- **`IShiftManagementRepository`** (impl: `ShiftRepository`) — owns `shift_rotas`, `shifts`, `shift_event_settings`, `shift_tags`, `shift_volunteer_tag_preferences`, `shift_rota_tags`, `shift_volunteer_event_profiles`, and `shift_signups`. Signup state-machine reads/writes are declared on the signup-focused partial (`IShiftManagementRepository.cs`) of this single interface. The signup partial also carries the Build-period gap/export reads `GetEligibleBuildSignupsAsync` and `GetConfirmedShiftsInRangeAsync`, which `VolunteerTrackingService` and `VolunteerTrackingExportService` use. The GDPR contributor's `shift_volunteer_event_profiles` read is `GetVolunteerProfilesAsync`.
  - Aggregate-local navs: `Rota.Shifts`, `Rota.EventSettings`, `Rota.Tags`, `Shift.Rota`, `Shift.ShiftSignups` (read-side, capacity counts), `EventSettings.Rotas`, `ShiftSignup.Shift` (read-only projection chain).
- **`IVolunteerTrackingRepository`** (impl: `VolunteerTrackingRepository`) — owns `shift_general_availabilities` and `shift_volunteer_build_statuses` and **only** those two tables; each Shifts table has exactly one repository owner.

### Touch-and-clean guidance

- Do not add new `.Include(r => r.Team)` or `.Include(... => ... .User)` chains on Shifts-owned entities — cross-domain navs are stripped; resolve via `ITeamService` / `IUserService` by id.
- Do not add caches to `ShiftManagementService`; dashboard figures come from the rota cache. Coordinator-team ids stay uncached here; Teams already holds them in RAM.
- If you add a new table to this section, add it to this doc's Architecture block **in the same commit**.

## Issue queue

`Section` also declares this queue’s Area-label resource key and page-path aliases; Issues discovers both with the queue.

Shifts owns the `Shifts` issue queue: it implements `IIssueQueueOwner` (Issues' `Contracts/`
folder) on its `Section` entry point, declaring the queue key and the roles that handle
issues filed against it — plus `Admin`, which handles every queue. Issues
discovers the declaration through DI and holds no list of sections; dropping the seam
sends this section's stored issues to the Admin-only queue.

Range bail returns untranslated refusal keys for missing event calendar, unauthorized actors and closed Early Entry. Member and department-admin callers translate these keys and log expected refusals without exception objects. Dependency faults propagate and are never displayed as refusal feedback; empty blocks remain idempotent successes. Successful mutation, audit and notifications are unchanged.

Event deletion reloads the whole rota cache after the repository cascade attempt, including uncertain completion. Admin authorization remains before the mutation.

Account-deletion signup cancellation, signup reassignment on account merge, and bulk signup deletion reload the whole rota cache afterwards; bulk deletion authorizes the admin before reading or writing signups.

- Rota and shift deletion return resource-key refusals for missing records or confirmed signups, warning without an exception before any cascade delete. Department coordinators receive refusal counts and successful deletion feedback in all supported cultures. Dependency faults propagate instead of becoming refusal text; department ownership/authorization gates, confirmed-signup protection and existing cascade/cache behavior remain.

- Global text search selects the highest-scoring matches before applying its result limit, with ordinal case-insensitive name and ID tie-breakers. Existing visibility and event-scope rules still apply; GUID queries retain direct lookup.

- Volunteer tag preference replacement refuses the entire selection if any tag id is unknown, preserving existing preferences. Both forms display a localized refusal; the shift-info form checks this before changing profile fields. Empty selections still clear preferences, and repeated valid ids remain deduplicated.

`ShiftManagementService` directly owns urgent/general browse assembly, department resolution, shared shift/rota projection and coordinator/approval queries for per-rota early-entry eligibility. Role precedence, parent-team coordination, lazy dependencies, date/period filtering, urgency ranking, signup disclosure and cancellation are unchanged. The existing decorator continues to supply cached rota rows and refresh them after writes; no public contract or DI registration is added.

Management writes reload their touched rotas in the rota cache after every persistence attempt, including uncertain completion. Volunteer tag/profile writes change no cached rows. Validation refusals remain before the write boundary, and original failures propagate.

Volunteer-tracking availability, camp setup, day-off and reassignment writes touch no cache: user views are read fresh. Original persistence failures propagate.

Signup persistence attempts reload the touched rotas in the rota cache, including uncertain completion. Audit and notices remain after a successful save. Bulk cancellation, deletion, merge and erasure reload every rota. Refusals remain before persistence.

`ShiftManagementService` directly owns tag lookup/creation, volunteer tag-preference replacement, profile reads/writes and profile/tag reassignment. Unknown-tag refusal, trimming, timestamp/copy behavior and cancellation are unchanged.

`ShiftManagementService` directly owns single-shift and rota deletion, including confirmed-signup refusal and pending-signup cancellation audits. Read/refusal order, cascade calls and audit attribution are unchanged. Event-wide cleanup retains its separate admin authorization.

`ShiftManagementService` directly owns build/strike and event-slot generation plus individual shift creation and updates, with shared staffing, duration, period and absolute-time validation. Calendar resolution, additive build/strike behavior, all-day sentinels, batch validation before insertion and view invalidation after persistence attempts are unchanged.

`ShiftManagementService` directly owns knob reads/writes, browsing-switch writes and shared on-demand settings-row creation, including default build sub-periods. Rota creation reuses that row-creation policy directly. Calendar composition remains read-only in `EventCalendarResolver`; audit attribution, cancellation and public contracts are unchanged.

`ShiftManagementService` directly owns both rota-creation entry points, rota updates and team moves, retaining lazy Teams resolution. Team/calendar guards, tag handling, targeted team-assignment writes, move audit attribution and rota invalidation after persistence attempts are unchanged. It constructs no management helper services and adds no interface or DI registration.
