<!-- freshness:triggers
  src/Sections/Humans.Calendar/**
-->
<!-- freshness:flag-on-change
  Calendar entities, recurrence/timezone handling, audit-log-based accountability, or v1 scope boundary may have shifted.
-->

# Community Calendar

## Business Context

Nobodies Collective teams coordinate through meetings, workshops, and gatherings. Currently, events are scattered across team Drive folders and chat messages, making it hard for the whole community to discover what's happening. A centralized calendar gives all authenticated humans visibility into team-organized events and helps coordinators and admin see the full calendar landscape across the organization.

## Scope — Slice 1 (v1)

- Month view (`/Calendar`), list view (`/Calendar/List` — same month window, flat list), and agenda (upcoming events) view (`/Calendar/Agenda`); switched via the `_CalendarViewPills` partial
- Contributor source labels use the viewer's UI culture in month, list, team, and agenda views, including tooltips; feed source identifiers are unchanged.
- Team-filtered view — `?teamId` narrows month/list/agenda to one team, plus a per-team page at `/Calendar/Team/{teamId}` (see US-39.2: no picker UI ships)
- Single and recurring events (RFC 5545 recurrence rules)
- Cancel or override individual occurrences without deleting the entire series
- Team-owned events; any authenticated human can create, edit, or delete events for any team
- Changes captured in the audit log (who / when / what) rather than gated by upfront authorization
- NodaTime and IANA timezone-aware recurrence expansion (occurrences expand in their configured timezone and render in the viewer's browser-reported timezone, falling back to the org time zone setting)

## Out of Scope — Post-v1 Slices

The following are explicitly deferred to future slices:

- **Audience scoping** (private events, visibility rules per team)
- **An `.ics` subscription feed of the community calendar.** The shipped `/api/ical` feed is the personal one and emits none of these events.
- **Public view** (anonymous/unauthenticated calendar)
- **Personal calendar digest and notifications** ("your upcoming events" email)
- **RSVP and attendance tracking**
- **Event categories, colors, custom fields**

## Module Aggregation

`ICalendarFeedContributor.GetPublicItemsForWindowAsync` lets another section feed the
month grid, list, and agenda with its own public items, merged in memory with
`calendar_events` occurrences and marked by `Source`. Shifts and Events implement
the method but return an empty list — nothing public to contribute yet; Workgroups
returns the public meetings of its active workgroups, and Governance every announced
General Assembly.
Contributor items carry no team, so they only appear on the unfiltered
(`?teamId` absent) calendar; a team-filtered view or the per-team page shows
Calendar's own events only. The personal iCal feed (`GetCalendarItemsForUserAsync`)
is a separate call on the same interface and is unaffected.

## User Stories

### US-39.1: Browse Community Calendar (Month View)
**As an** authenticated human
**I want to** view the community calendar in a month view
**So that** I can see what events are happening across all teams

**Acceptance Criteria:**
- Calendar grid shows a full month with events listed on their dates
- Events show team name, title, and start time
- Click event to see full details (description, time range, recurrence info)
- Month navigation (prev/next, goto date)
- Today is visually highlighted

### US-39.2: Filter Calendar by Team
**As an** authenticated human
**I want to** filter the calendar to show events from specific teams
**So that** I can focus on teams I care about

**Acceptance Criteria:**
- Single-team filter via the `?teamId` query parameter, plus a per-team page at `/Calendar/Team/{teamId}`
- No `teamId` shows all events

**Not shipped** (the original criteria; kept as the open remainder of this story): a filter widget in any view, multi-team select, and filter persistence across requests.

### US-39.3: Create Team Event
**As an** authenticated human
**I want to** create an event on any team's calendar
**So that** the whole community knows about a meeting or workshop

**Acceptance Criteria:**
- Form with: title, description (optional), team (pre-selected if viewing team), date/time, timezone
- Support single event or recurring via a friendly picker (repeats daily/weekly/monthly/yearly, every N, weekdays, monthly day or nth weekday, ends never/on date/after N); "Custom" exposes the raw RRULE for anything else, and existing rules the picker cannot represent open as Custom
- Custom rules reject zero or out-of-range BYDAY ordinals before saving; valid ordinal weekdays span ±1–53.
- Save creates the event and redirects to event details
- Required fields: title, team, start date/time
- Required, length and URL validation messages use the current culture in all supported languages.

**Not shipped:** the recurrence preview of the next 5 occurrences on the create form. Occurrences are only listed after the event exists, on its detail page.

### US-39.4: Edit or Delete Team Event
**As an** authenticated human
**I want to** edit or delete an event on any team's calendar
**So that** I can fix mistakes or remove cancelled events

**Acceptance Criteria:**
- Edit button visible on every event detail page (no role gate)
- Edit form prefilled with current values
- Can change title, description, date/time, recurrence, owning team
- Shortening or changing recurrence removes obsolete occurrences even if their text or end was edited. Only occurrences moved to a different start/date remain independently positioned; repeating the original start does not count as a move.
- Delete button with confirmation
- After save/delete, redirect to calendar view
- Every change recorded in the audit log (actor + timestamp)

### US-39.5: Cancel or Override Event Occurrence
**As an** authenticated human
**I want to** cancel a single occurrence of a recurring event or change its time without affecting the whole series
**So that** I can reschedule or cancel a single meeting without deleting all future occurrences

**Acceptance Criteria:**
- On a recurring event, show "Manage Occurrences" or similar UI
- List the next 5 upcoming occurrences
- Per-occurrence actions: cancel, reschedule (change time/title)
- Cancelled occurrence is hidden from calendar view
- Rescheduled occurrence shows new time; recurrence rule unchanged
- Timed overrides reject an end before the effective start without replacing an existing exception. An omitted start uses the original occurrence; an omitted end retains the series duration. Equal start/end remains valid.
- Changes recorded in `CalendarEventException` table

## Data Model

### CalendarEvent
```
CalendarEvent
├── Id: Guid
├── OwningTeamId: Guid (bare cross-section reference to Team, no DB FK)
├── CreatedByUserId: Guid (bare cross-section reference to User, no DB FK)
├── Title: string (required, 200)
├── Description: string? (4000)
├── Location: string? (500)
├── LocationUrl: string? (2000)
├── StartUtc: Instant? (required for timed events)
├── EndUtc: Instant? (required iff IsAllDay = false)
├── StartDate: LocalDate? (all-day inclusive start)
├── EndDateExclusive: LocalDate? (all-day exclusive end)
├── RecurrenceUntilDate: LocalDate? (all-day recurrence bound)
├── IsAllDay: bool (default false)
├── RecurrenceRule: string? (RFC 5545 RRULE, e.g., "FREQ=WEEKLY;BYDAY=MO")
├── RecurrenceTimezone: string? (IANA timezone, e.g., "Europe/Madrid")
├── RecurrenceUntilUtc: Instant? (denormalized UNTIL from RRULE, for indexing)
├── CreatedAt: Instant
├── UpdatedAt: Instant
├── DeletedAt: Instant? (soft-delete)
└── Navigation: Exceptions
```

### CalendarEventException
```
CalendarEventException
├── Id: Guid
├── EventId: Guid (FK → CalendarEvent, cascade-delete)
├── OriginalOccurrenceStartUtc: Instant? (timed occurrence identity)
├── OriginalOccurrenceDate: LocalDate? (all-day occurrence identity)
├── OverrideStartDate: LocalDate?
├── OverrideEndDateExclusive: LocalDate?
├── IsCancelled: bool (true = skip this occurrence in calendar view)
├── OverrideTitle: string? (200; null = use parent event title)
├── OverrideDescription: string? (4000)
├── OverrideStartUtc: Instant? (null = use recurrence result)
├── OverrideEndUtc: Instant? (null = use recurrence result)
├── OverrideLocation: string? (500)
├── OverrideLocationUrl: string? (2000)
├── CreatedByUserId: Guid (bare cross-section reference to User, no DB FK)
├── CreatedAt: Instant
├── UpdatedAt: Instant
└── Navigation: Event
```

Timed and all-day overrides require representable original and effective ranges, including inherited duration. Timed form fields whose timezone conversion exceeds the instant range return localized validation feedback before saving. Series edits reject a duration that would invalidate an active override.

The occurrence editor keeps text overrides optional, enforces these stored length limits and URL syntax before saving, and displays validation errors in all supported cultures.

Timed identities are unique on `(EventId, OriginalOccurrenceStartUtc)`; date identities are unique on `(EventId, OriginalOccurrenceDate)`. `Validate()` requires the row to either cancel the occurrence or override at least one field. A query filter mirrors the parent event's soft-delete so exceptions of deleted events are never returned.

## Authorization

The calendar is intentionally open: any authenticated human can create, edit, delete, cancel, or override any event. The controller requires `[Authorize]` (authentication only, no role or resource gate). Accountability lives in the audit log:

- Every mutation (create, update, delete, occurrence cancel, occurrence override) writes an `AuditLogEntry` via `IAuditLogService` with the actor's user ID.
- The event detail page renders the full audit history via the shared `AuditLog` view component, with an inline "Created {date} · Last updated {date}" line above it.
- The owning team is recorded on each audit entry as its `targetId` so audit queries can filter by team.

No resource-based authorization handler, no `CalendarEditor` policy. If upfront gates become needed later (e.g., to restrict deletion), add them via the standard `IAuthorizationService` pattern used by Teams / Camps / Budget.

## Timezones & DST

Every timed recurring event is tied to an IANA timezone (e.g., `"Europe/Madrid"`, `"Europe/Berlin"`). When expanding occurrences (e.g., a weekly 19:00 meeting):

1. Recurrence rule is expanded in the event's configured timezone using `Ical.Net`
2. Each occurrence start/end is calculated in that timezone, respecting DST transitions
3. Occurrences are stored/queried in UTC (`StartUtc`, `EndUtc`)
4. Window reads use the viewer zone for all-day date bounds and mixed-source display ordering. Rendering converts back with `NodaTime`, server-side, into the viewer's zone (`CalendarController.GetViewerZone`): the browser-reported session timezone when it is a valid IANA id, otherwise the org time zone setting (`IOrgTimeZone`). The zone is labelled on the page. Its picker disables further changes while saving, reloads on success, and restores the displayed zone with a localized error if saving fails.

This ensures a recurring "19:00 weekly on Monday" stays at 19:00 local time even when daylight saving changes occur.

All-day events carry only `LocalDate` ranges, including their recurrence bounds and override identities. Create/edit forms require a representable following date for the inclusive end; 9999-12-31 is refused as a localized date-range error. Expansion preserves calendar-day duration across DST; views never convert these dates into viewer timezones. The occurrence editor accepts dates only, and the service rejects times. Its inclusive end and any preserved-duration end must remain representable; refusal uses the localized occurrence-range error without saving an exception. Existing instant-based all-day rows are projected to dates using their original zone (Madrid for one-off events); ordinary saves write dates. A series with saved exceptions retains its timed/all-day type.

## Related Features

- [Calendar section invariants](../Calendar.md) — current data model, routing, and architecture status (`CalendarDbContext` owns the `calendar_*` tables, and `CachingCalendarService` decorates the read path)
- [Teams & Working Groups](../../../Humans.Teams/Docs/features/Teams-feature.md) — Calendar events are owned by teams; the team reference is recorded on every audit entry for team-scoped audit filtering

## GDPR export

The section’s existing contributor exports events and occurrence exceptions authored by the account or its merged identities, including soft-deleted records. Exception authorship is independent of the parent event’s creator. Shared calendar records survive creator erasure by Peter’s ruling (peterdrier/Humans#2860); feed credentials are deleted.
