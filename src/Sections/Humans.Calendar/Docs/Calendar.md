<!-- freshness:triggers
  src/Sections/Humans.Calendar/**
  tests/Humans.Calendar.Tests/**
-->
<!-- freshness:flag-on-change
  Calendar event/recurrence rules, soft-delete, audit-log triggers, and open-edit authorization model — review when Calendar service/entities/controller change. The Architecture section names specific tests: review when the test project changes.
-->

# Calendar — Section Invariants

Community calendar: one-off and recurring events per team, with per-occurrence overrides/cancellations. Spec: [`src/Sections/Humans.Calendar/Docs/features/community-calendar.md`](features/community-calendar.md).

Bulk cache warmups publish through the shared mutation guard. A refresh, deletion, eviction or clear overlapping the load discards the partial attempt and reloads the full snapshot and derived indexes before a read can treat the cache as warmed.

## Concepts

Detail pages and edit forms read the cached `CalendarEventInfo` snapshot through `ICalendarQueries.GetEventInfoAsync`; no separate detail projection is built.

- **CalendarEvent** — a single scheduled event or recurring event series belonging to a team. Can be a one-time event or repeat according to an RFC 5545 recurrence rule.
- **CalendarEventException** — a per-occurrence override or cancellation for a recurring event. Allows changing title, time, or marking a specific occurrence as cancelled without deleting the entire series.
- **Personal iCal feed** — a per-user subscribable `VCALENDAR` of that user's dated commitments, assembled by `ICalFeedService` fanning out over `ICalendarFeedContributor.GetCalendarItemsForUserAsync`. Calendar owns the whole feature: the subscription card below the month grid on `/Calendar`, the feed token in its own `calendar_feed_tokens` table (minted only by the card's create button — a POST; viewing `/Calendar` never mints — and rotated from the card), and the anonymous `.ics` endpoint. Contributing sections only implement the interface. Separate concept from `CalendarEvent`: the feed contains no calendar events at all, only Shifts' signups, Events' favourited entries, Workgroups' meetings and announced General Assemblies. Design: [`2026-06-09-ical-feed-design.md`](2026-06-09-ical-feed-design.md).
- Window reads use the route’s resolved viewer zone for all-day date bounds and prefiltering. The controller orders merged Calendar/contributor occurrences by viewer-local date, then instant, including before selecting an event’s next five occurrences. Expansion and composition do not sort for display. Timed recurrence still expands in the event’s configured zone; all-day dates remain floating. Day views retain per-day sorting after expanding spanning events across rows.
- **Community calendar contributions** — `ICalendarFeedContributor.GetPublicItemsForWindowAsync` feeds the same contributor items into the community calendar's month grid, day list, and agenda, merged in memory with `calendar_events` occurrences and marked by `Source`. Workgroup and Governance source labels are localized in all supported cultures across grid tooltips/badges, agenda, list, and team views; machine source identifiers stay unchanged, and unknown contributor labels fall back to their source text. Separate fan-out call from the personal feed above; a section can implement one, both, or neither. Design: `src/Sections/Humans.Workgroups/Docs/2026-09-10-workgroups-section-design.md` §8.

## Data Model

### CalendarEvent

A community-calendar event belonging to a team. May be a single event or a recurring series defined by an RFC 5545 `RRULE` expanded against an IANA timezone (default `Europe/Madrid`). Soft-deleted via `DeletedAt` with a global EF query filter.

**Table:** `calendar_events`

| Property | Type | Notes |
|----------|------|-------|
| Id | Guid | PK |
| Title | string (200) | Required |
| Description | string (4000) | Optional |
| Location | string (500) | Optional |
| LocationUrl | string (2000) | Optional |
| OwningTeamId | Guid | Bare cross-section Guid column — no FK constraint, no nav (`memory/architecture/no-cross-section-ef-joins.md`). Team display names are stitched in memory via `ITeamService.GetTeamsAsync` (§6b). |
| StartUtc | Instant? | Required for timed events; null on date-based all-day writes |
| EndUtc | Instant? | Required for timed events; null on date-based all-day writes |
| StartDate | LocalDate? | First all-day date, inclusive |
| EndDateExclusive | LocalDate? | All-day end date, exclusive |
| RecurrenceUntilDate | LocalDate? | All-day recurrence upper date bound; null for open-ended or legacy rows |
| IsAllDay | bool | All-day event |
| RecurrenceRule | string (500)? | RFC 5545 RRULE (no `RRULE:` prefix). Null = single event |
| RecurrenceTimezone | string (100)? | IANA TZ for timed recurrences; all-day recurrence is date-only |
| RecurrenceUntilUtc | Instant? | Denormalised UNTIL — the "rule reaches window" prefilter reads it |
| CreatedByUserId | Guid | Bare cross-section Guid column — no FK constraint, no nav |
| CreatedAt | Instant | |
| UpdatedAt | Instant | |
| DeletedAt | Instant? | Soft delete; global query filter excludes non-null |

**Indexes:** `(OwningTeamId, StartUtc)`, `(StartUtc, RecurrenceUntilUtc)`.

**Aggregate-local navs:** `CalendarEvent.Exceptions`.

### CalendarEventException

Per-occurrence override or cancellation for a recurring `CalendarEvent`. Cascade-deletes with the parent event. Inherits the parent's soft-delete via a global EF query filter (`ex => ex.Event.DeletedAt == null`) — exception rows are excluded from all queries when their parent event is soft-deleted, matching `CalendarEvent`'s `DeletedAt` filter.

**Table:** `calendar_event_exceptions`

| Property | Type | Notes |
|----------|------|-------|
| Id | Guid | PK |
| EventId | Guid | FK → CalendarEvent (`OnDelete: Cascade`) |
| OriginalOccurrenceStartUtc | Instant? | Unmodified timed occurrence start |
| OriginalOccurrenceDate | LocalDate? | Unmodified all-day occurrence date |
| OverrideStartDate | LocalDate? | All-day replacement start |
| OverrideEndDateExclusive | LocalDate? | All-day replacement exclusive end |
| IsCancelled | bool | If true, occurrence is dropped during expansion |
| OverrideStartUtc | Instant? | |
| OverrideEndUtc | Instant? | |
| OverrideTitle | string (200)? | |
| OverrideDescription | string (4000)? | |
| OverrideLocation | string (500)? | |
| OverrideLocationUrl | string (2000)? | |
| CreatedByUserId | Guid | Bare cross-section Guid column — no FK constraint, no nav |
| CreatedAt | Instant | |
| UpdatedAt | Instant | |

**Indexes:** unique `(EventId, OriginalOccurrenceStartUtc)` for timed identities and unique `(EventId, OriginalOccurrenceDate)` for all-day identities.

### CalendarFeedToken

The credential in a member's personal iCal subscription URL. One row per member, created when they press the feed card's create button on `/Calendar` and absent until then. Unrelated to `CalendarEvent` — the feed carries no calendar events at all.

**Table:** `calendar_feed_tokens`

| Property | Type | Notes |
|----------|------|-------|
| UserId | Guid | PK. Bare cross-section Guid column — no FK constraint, no nav |
| Token | Guid | The secret; rotating it revokes every URL handed out so far |

**Indexes:** none beyond the PK — validation is a lookup by `UserId` plus a compare (the uid is in the URL), never a lookup by token.

## Routing

All calendar-event routes are under `[Route("Calendar")]` on `CalendarController`. The personal
iCal feed is a separate `[Route("api/ical")]` on `ICalFeedApiController`
(`GET /api/ical/{userId:guid}/{token:guid}.ics`).

The MCP tool `my_calendar` (`Mcp/MyCalendarTool.cs`, any signed-in member) returns the caller's own feed items for the next 1 to 90 days through `IICalFeedService`, the same items as their `.ics`, so it shows nothing the feed does not.

| Method | Route | Action |
|--------|-------|--------|
| GET | `/Calendar` | Month grid (`Index`); `?year`, `?month`, `?teamId` |
| POST | `/Calendar/Ical/Create` | Mint the viewer's `CalendarFeedToken` if they have none, then return to the grid (CSRF-protected) |
| POST | `/Calendar/Ical/Regenerate` | Rotate the viewer's `CalendarFeedToken`, invalidating the old feed URL (CSRF-protected) |
| GET | `/Calendar/List` | One row per day of the same month window |
| GET | `/Calendar/Agenda` | Upcoming-events agenda; `?from`, `?to`, `?teamId` (defaults: today → today+60d) |
| GET | `/Calendar/Team/{teamId:guid}` | Per-team, one row per day (same shape as `/Calendar/List`, not the grid); `?year`, `?month` |
| GET | `/Calendar/Event/{id:guid}` | Event detail + next 5 upcoming occurrences |
| GET/POST | `/Calendar/Event/Create` | Create form; `?teamId` pre-selects team |
| GET/POST | `/Calendar/Event/{id:guid}/Edit` | Edit form |
| POST | `/Calendar/Event/{id:guid}/Delete` | Soft-delete (CSRF-protected) |
| GET/POST | `/Calendar/Event/{id:guid}/Occurrence/{originalStartUtc}/Edit` | Override a single occurrence |
| POST | `/Calendar/Event/{id:guid}/Occurrence/{originalStartUtc}/Cancel` | Cancel a single occurrence |

## Actors & Roles

| Actor | Capabilities |
|-------|--------------|
| Any authenticated human | View all calendar events (month grid, day-per-row list, agenda, and the per-team list; the `?teamId` query parameter narrows the first three, though no view renders a picker for it). Create, edit, delete events on any team. Cancel or override single occurrences of recurring events. All changes recorded in the audit log |
| Admin | Same as any authenticated human. No additional calendar-specific privileges in v1 |

The calendar is intentionally open: no resource-based authorization gates edit/delete/cancel. The event page renders its edit/delete buttons unconditionally. Accountability is via the audit log (`IAuditLogService`), which records who performed each mutation.

## Invariants

- Gallery descriptions, sample captions and the feed card shared with the gallery localize their labels, counts and states in every supported culture. Technical source identifiers and API paths stay unchanged.

- Gallery components without parameters use the shared hint localized in every supported culture.

- The member-nav calendar icon uses the shared localized calendar title for its accessible name.

- Reopening an occurrence override preloads its stored changes, so editing one field preserves the others. Timed overrides display in the form's recurrence zone; all-day overrides display floating dates with an inclusive end. Null overrides stay blank to inherit the series, and clearing a field restores that inheritance.

- The internal `CalendarRecurrenceRules` owns RRULE parsing, validation, legacy all-day cutoff conversion and finite-series bounds. Event writes and the public recurrence validator share it; occurrence-window expansion, override decisions and persistence remain in their existing owners.

- Member event history supplies localized empty text to the shared audit component in all supported cultures; its event predicate and history entries are unchanged.

- Grid and list browser titles use Base’s invariant `yyyy-MM` formatter for their month identifier.
- Month headings, grid weekday headings and recurrence weekday labels follow the selected UI culture in all supported languages. Input culture stays English; Monday-first ordering, recurrence codes and timezone handling are unchanged.

- Recurrence lookback stops at the series start, keeping BCL date boundaries safe. Start-moved overrides may still appear before the series; end-only extensions still use their original recurrence identities.
- Index, List and Team reject malformed month queries and dates outside the representable navigation/grid window with HTTP 400 before reading occurrences or the feed token. Omitted dates still use the viewer’s current month.
- Agenda rejects malformed, reversed or unrepresentable date ranges with HTTP 400 and a Warning log before reading occurrences. Expected month and agenda boundary failures retain their input values and reason in Warning logs without exception stacks. Its end date remains inclusive; omitted dates retain the viewer-local today → today+60d defaults.
- Every `CalendarEvent` has a non-null `OwningTeamId` — a bare Guid naming a team, with no database FK constraint and no navigation property. `CalendarService` create and update refuse an owning team that is missing, inactive or hidden (`CanOwnEvents`, the same rule that fills the form's team picker), as an `OwningTeamId` validation error.
- Create and edit forms reject missing or unknown destination teams with 404 before mutation. Edit checks the event exists before looking up its submitted team.
- Only authenticated humans may create, edit, or delete events, or manage exceptions (enforced by `[Authorize]` on `CalendarController`). The event page renders its edit/delete and recurring-occurrence controls directly; its internal view model has no separate editability switch.
- Unexpected create/edit failures return `Calendar_SaveFailed` for the controller to localize in all supported cultures; detailed exceptions remain in server logs.
- Every mutating action (create / update / delete / cancel-occurrence / override-occurrence) resolves the account through Users before writing and records the surviving account ID in its `AuditLogEntry`. A missing account returns 404 without a mutation. All use the same post-commit audit handler: an audit exception logs Critical with the action, event, actor and description, without failing the committed mutation or preventing its cache refresh.
- Update missing-row results come from the repository outcome, not diagnostic text. A dependency failure mentioning "not found" remains an ordinary failure.
- Create and update result wrappers preserve caller cancellation before commit; they do not turn a canceled operation into an ordinary validation or persistence failure. After any successful event or occurrence mutation, the cache refresh runs without the browser token, so an abort cannot make a committed write fail during refresh. Deletion, occurrence cancellation and occurrence overrides share one refresh/failure guard; an uncertain completion clears the cached snapshot for a source reload. Malformed recurrence and unknown timezone rejections remain Warning logs with their reason, without exception stacks.
- Title is required (non-null, non-empty).
- Create/edit form required, length and URL validation errors use shared resources in all supported cultures; input limits and URL validation are unchanged.
- Occurrence override text stays optional. The form enforces the stored title/description/location/URL limits (200/4000/500/2000), validates URLs, and redisplays localized errors before writing an exception.
- Create/edit forms require explicit all-day and recurrence choices before persistence; omitted flags cannot silently become timed or non-recurring events. Explicit false choices remain valid. Invalid event forms log at Warning after actor resolution.
- Calendar form parse and fallback validation messages use `CalendarResource` in every supported culture. Timed service validation results also return resource keys for malformed recurrence, unknown timezone, and invalid event fields, while detailed diagnostics stay in server logs. Recurrence errors remain attached to their specific form field. Expected refusals return mutation results directly, without deriving keys or field names from exception messages. Recurrence and timezone validators return refusal reasons directly; expected invalid input never needs a service-thrown validation exception. Create and update share input validation before persistence; invalid edits leave event and exception fields unchanged. Unexpected persistence failures return the save-failure result, even when their exception type or text resembles a validation refusal.
- Timed events require `StartUtc <= EndUtc` and have no date fields. All-day writes require `StartDate < EndDateExclusive` and have no start/end instants.
- Timed create/edit and occurrence forms reject local times whose timezone conversion exceeds the supported instant range, using existing localized validation feedback before mutation.
- Recurrence generation and per-occurrence exception application are separate stages. Canceled occurrences are removed and moved originals reconstructed before one shared overlap check selects the requested window.
- Zero-duration timed occurrences are included when their start is in `[from, to)`, including the window's start. Positive-duration occurrences must overlap the window; an occurrence ending exactly at `from` is excluded. The timed-series prefilter compares the gap from `UNTIL` with the duration. Timed expansion bounds a later cutoff to the requested window on its parsed rule copy, preserving UTC/floating cutoff semantics and avoiding date-limit overflow; the stored rule is unchanged.
- Forms display inclusive end dates; `CalendarService.AllDayWindow` / `AllDayInclusiveEndDate` convert between inclusive and exclusive `LocalDate` values without a timezone.
- All-day create/edit forms reject an inclusive end of 9999-12-31 before conversion or mutation, returning the localized date-range error and a Warning. A single-day event with a blank end follows the same bound; 9999-12-30 remains valid.
- Legacy all-day rows are projected to dates in the service using their original recurrence zone, or Madrid for one-off events. Read paths and bound calculations trust write-time timezone validation; unknown stored IDs fail lookup rather than skipping a series or selecting Madrid. Legacy DATE-TIME UNTIL accepts recurrence validation's letter casing and surrounding value whitespace and converts UTC cutoffs in the original zone. A null legacy end means one day. Legacy timed overrides of all-day events become covered dates. Saving the series converts its exceptions to date fields before clearing the old timezone; no bulk backfill is required.
- Timed create, edit and occurrence forms require an explicit timezone before persistence; omission cannot save times or recurrence using the Madrid initializer. All-day dates do not require timezone input. Occurrence mode comes from the stored event, so a posted all-day flag cannot bypass a timed occurrence’s zone requirement.
- Timed recurrence requires an RRULE and IANA timezone together. All-day recurrence uses DATE DTSTART/DTEND and date-only UNTIL; sub-day recurrence rules are rejected on writes.
- Personal iCal feeds retain timezone-qualified recurring starts and serialize finite cutoffs as UTC `UNTIL`, as RFC 5545 requires. Floating cutoffs resolve leniently in the recurrence zone; legacy timed DATE cutoffs keep their local-midnight boundary. Already-UTC cutoffs and count-limited rules retain their meaning, and contributor rules are not rewritten.
- Calendar month, list, agenda, and team windows — plus the Create form's initial date and timezone — use the browser-reported session timezone when available; otherwise they use the org time zone setting (`IOrgTimeZone`). Each calendar page names its zone in a picker; choosing another zone sets the session timezone. The picker blocks overlapping saves and reloads after success; a refused or failed save restores the displayed zone and shows a localized error.
- The Edit and occurrence-override forms render timed events in the series' stored zone, or the viewer's zone for one-off events (which store none), and read posted times in the zone chosen on the form.
- `RecurrenceUntilUtc` bounds timed series; `RecurrenceUntilDate` bounds all-day series. Event fields are validated before calculating either bound, so invalid durations produce validation errors rather than recurrence-library failures. UTC `UNTIL` values are parsed independently of the server timezone; cutoff parsing accepts the same letter casing and surrounding value whitespace as recurrence validation. Validation, cutoff calculation and expansion trim rule values consistently, including DATE cutoffs the library would otherwise silently ignore, without rewriting the stored custom rule. Local cutoffs use the same lenient timezone resolution as occurrences, including skipped or repeated local times. Timed snapshot prefiltering allows occurrence duration beyond `UNTIL`, which limits starts rather than ends; expansion checks exact overlap. Rows with exceptions are retained because they can move outside either series boundary.
- All-day duration is a calendar-day count across every recurrence, including DST changes. A start-only override retains that count.
- DATE recurrence cutoffs at the date limit retain conservative prefilter bounds without overflowing. All-day expansion bounds a later UNTIL on its parsed rule copy to the requested window; the stored RRULE is unchanged, and earlier cutoff dates still limit occurrences.
- All-day occurrence editors reject an inclusive end of 9999-12-31 before DTO conversion. A moved occurrence preserving the series duration must also have a representable exclusive end; overflow returns the existing localized occurrence-range error and a Warning before committing an exception or audit entry.
- All-day occurrence URLs carry an ISO date; timed occurrence URLs carry an ISO instant. The editor renders date-only inputs for all-day series, and service validation rejects timed overrides for them.
- Timed occurrence overrides cannot end before their effective start (the overridden start, or the original occurrence when start is omitted). Zero-duration overrides remain valid; a start-only override retains the series duration. Invalid replacements leave any previous exception unchanged.
- A series with exceptions cannot switch between all-day and timed: its saved occurrence identities must remain meaningful.
- Occurrence overrides reject an unrepresentable original or effective end, including when the end inherits the series duration, before persistence. Series edits revalidate active overrides against the new duration and leave the stored series unchanged on refusal.
- Text and end-only overrides apply only to an occurrence generated by the current rule. Expansion looks back for end extensions overlapping a later window without reviving identities removed by a recurrence edit. Only an actual change to the occurrence's start/date remains independently positioned outside the series window; explicitly repeating the original start is not a move.
- Soft-delete via `DeletedAt` — a global EF Core query filter hides deleted events from all queries. `CalendarEventException` carries a matching filter (`ex => ex.Event.DeletedAt == null`) so exception rows attached to a soft-deleted event are also hidden; repository writes that need to observe orphaned-by-soft-delete exceptions (e.g. `UpsertExceptionAsync`'s existence lookup, to avoid duplicate-insert against the unique index when the parent is soft-deleted between pre-check and upsert) call `IgnoreQueryFilters()` explicitly.
- `CalendarEventException` rows cascade-delete with the parent event.
- Timed exceptions retain the unique `(EventId, OriginalOccurrenceStartUtc)` index; all-day exceptions upsert by event and original date under their own unique `(EventId, OriginalOccurrenceDate)` index.
- The event form composes the RRULE client-side from a recurrence picker (Repeats, interval, weekdays, monthly day-vs-nth-weekday, ends never/on date/after N); the posted field is still `RecurrenceRule`. Timed picker rules end with a floating end-of-day `UNTIL=YYYYMMDDT235959` (read in the recurrence timezone; a date-only UNTIL would drop the last day's occurrence); all-day rules use date-only `UNTIL=YYYYMMDD`. On edit, a rule the picker cannot reproduce exactly selects Custom and keeps the raw text untouched.
- Recurrence rules are limited to the storage column's 500 characters. The form and service reject longer rules before persistence; custom rules within that bound remain unchanged.
- Create/edit forms require the recurrence choice to be posted explicitly. Omitting it cannot clear an existing series; an explicit false still selects a one-off event.
- Recurrence controls only participate in browser validation while active: interval is disabled for None/Custom, and end date/count are disabled unless their end condition is selected. Switching modes retains entered values for later use.
- Recurrence writes accept only named RFC 5545 frequencies (case-insensitive), rejecting numeric enum values before persistence or audit so all-day rules cannot bypass the time-frequency restriction.
- Recurrence writes validate BYDAY ordinal weekdays as ±1–53; zero (including signed zero) and out-of-range ordinals return the existing localized recurrence error before persistence or audit. Plain weekdays and valid positive/negative ordinals remain accepted.
- Recurrence writes enforce the part-combination constraints in [RFC 5545 §3.3.10](https://www.rfc-editor.org/rfc/rfc5545.html#section-3.3.10): ordinal weekdays require Monthly or Yearly without week numbers; month days exclude Weekly; year days exclude Daily, Weekly and Monthly; week numbers require Yearly; set positions need another BY selector; rule parts cannot repeat. Create and update return the existing localized recurrence error before persistence or audit.
- Recurrence writes reject an UNTIL value the library cannot parse, returning the existing localized recurrence error before persistence or audit. An invalid cutoff cannot silently become an unbounded all-day series. Valid DATE, UTC DATE-TIME and floating DATE-TIME cutoffs remain supported.
- Recurrence expands in-memory through Ical.Net: local times for timed events, floating dates for all-day events.
- Timed recurrence expansion uses a conservative local upper bound, then checks instant overlap. The earlier occurrence in a repeated clock hour remains visible when the window ends during its later repetition.
- First creation and every successful rotation of a personal feed token audit the member as actor after persistence. Reusing or adopting an existing token emits no creation audit; audit entries never contain token values.
- A member has at most one `CalendarFeedToken`, keyed by their user id, and none until they press the feed card's create button (`POST /Calendar/Ical/Create`, anti-forgery checked; GET Index only reads the token). Minting is idempotent, and never replaces a token already there: two create requests racing each other both try to insert the same primary key, and the loser adopts the winner's token rather than failing or revoking a live subscription. Rotation is the one path that replaces the row, and is last-write-wins by design. GDPR erasure deletes it, and an account merge deletes the eliminated account's row rather than moving it — the survivor keeps their own feed and the dead account's URL stops working.
- A member's GDPR export lists the calendar entries and occurrence edits they created, across their merged accounts and including soft-deleted entries. Erasure leaves those rows alone: a calendar entry is a team's schedule, not the creator's personal data (Peter, 2026-09-20), so after erasure its creator shows as a deleted user. Not a bug to design around.

- A failed mutation result or exception clears the calendar snapshot because a save may have committed before acknowledgement failed. The next read reloads all events and exceptions; the original failure result or exception is preserved.
- A failed or cancelled post-write cache reload evicts the affected event and marks the event cache cold; the next window read reloads from source, including newly created events. The reload failure still propagates.

## Negative Access Rules

- Anonymous / unauthenticated visitors **cannot** access the calendar or view events (entire `CalendarController` requires `[Authorize]`).
- Event and occurrence writes (create, edit, delete, cancel or override an occurrence) read the signed-in caller in `CalendarService` and refuse system and anonymous callers; the caller is the recorded creator and audit actor.
- The personal iCal feed is the one `[AllowAnonymous]` surface in the section: the secret is the user's stored `CalendarFeedToken` in the URL. The feed card, `POST /Calendar/Ical/Create` and `POST /Calendar/Ical/Regenerate` act on the **viewer's own** token only — neither takes a user id, so no one can read or rotate another member's feed. A missing or tombstoned user, a merge redirect and a wrong token all return a plain 404 — no oracle. Tombstone checks precede token lookup and contributor reads even if a token row remains. The feed card omits unavailable viewers, and create/rotate challenge them before token access; live merge survivors keep their own feed. `UserCalendarViewComponent` renders the same items for an admin but **never** shows the token or the feed URL.
- Personal subscription feeds render contributor text in the owner’s preferred language and restore the caller’s culture afterward. UIDs, categories, links, and UTC date encoding stay stable; a repeating contributor item is the one exception, written with a `TZID` start and its `RRULE` so clients repeat it in local time. An item's `LocationUrl` is emitted as `X-GOOGLE-CONFERENCE` (Google Calendar's Join button), leads its `DESCRIPTION` and fills an empty `LOCATION`, since other clients ignore `URL` and only reliably link URLs in the description; `URL` stays the item's app page. Direct in-app item reads use the viewer’s UI culture.
- Personal-feed reads compose commitments without display ordering. The admin component and ICS serialization order by start; Scanner independently orders its combined commitments and offered events.
- `UserCalendarViewComponent` renders the existing failure state when a feed fails to load.
- The contributor fan-out preserves caller cancellation without an Error log entry; unrelated contributor faults are still logged and rethrown.

## Triggers

- Every mutation writes an `AuditLogEntry` via `IAuditLogService` (`CalendarEventCreated`, `CalendarEventUpdated`, `CalendarEventDeleted`, `CalendarOccurrenceCancelled`, `CalendarOccurrenceOverridden`). Event-level mutations (create/update/delete) pass `targetId: ev.OwningTeamId` / `targetType: CalendarAuditSubjectTypes.Team` for team-scoped audit filtering; per-occurrence mutations (cancel/override) do not.
- Every mutation invalidates the affected event's cached `CalendarEventInfo` entry on `CachingCalendarService` (decorator-mediated; the decorator reloads through the keyed inner `ICalendarService` read surface after each write, or removes the entry if the event is gone / soft-deleted). Per-occurrence mutations (cancel/override) evict the **parent event** entry — there is no separate exception cache row.

## Cross-Section Dependencies

- **Audit actions:** declared on `CalendarAuditActions` (`src/Sections/Humans.Calendar/CalendarAuditActions.cs`), one `AuditActionDefinition` each, written through `IAuditLogService`: `CalendarEventCreated`, `CalendarEventUpdated`, `CalendarEventDeleted`, `CalendarOccurrenceCancelled`, `CalendarOccurrenceOverridden`, `CalendarFeedTokenCreated`, `CalendarFeedTokenRotated`.
- **Teams:** `ITeamService.GetTeamsAsync` / `GetTeamAsync` — owning-team display names are stitched in memory (§6b), never joined in SQL, and populate the team picker on the Create/Edit forms. Event-level audit entries reference the owning team as `targetId` for team-scoped audit filtering.
- **Users/Identity:** `CreatedByUserId` is persisted on the entity; every subsequent mutation logs the actor via the audit log (no `UpdatedByUserId` column).
- **Audit Log:** `IAuditLogService` — every mutation writes an entry. The `Event` view embeds the `AuditLog` view component scoped to `subjectType = CalendarAuditSubjectTypes.CalendarEvent` (a literal, not `nameof` — the string is persisted), `subjectId = event.Id`.
- **Users (iCal feed):** `IUserService.GetUserInfoAsync` — the unavailable/redirected-user guard on the feed and the availability check on its card and token actions. Read-only: the token is Calendar's own row. `IUserService`, `IUserDataContributor` and `IUserMerge` live in Base, so the feed adds no outbound section reference.
- **Inbound (contributor fan-out):** Shifts (`ShiftSignupService`), Events (`EventService`), Workgroups (`WorkgroupCalendarContributor`) and Governance (`GeneralAssemblyCalendarContributor`) implement `ICalendarFeedContributor` — both `GetCalendarItemsForUserAsync` (personal feed) and `GetPublicItemsForWindowAsync` (community calendar; Shifts and Events return an empty list, Workgroups returns the public meetings of its active workgroups, Governance every announced General Assembly); Scanner reads `IICalFeedService` for the ticket card's shift commitments; Workgroups implements `ICalendarEventForm` and renders the shared `_CalendarEventForm` partial for its meeting create/edit page; Users' admin detail renders `UserCalendarViewComponent`. Calendar renders its gallery example from a sample feed. All but Users reference `Humans.Calendar` from their project file; Users renders it through the `IUserPart` seam (`IUserPart`), invoked by `Type`, and has no reference to resolve. The fan-out inverts the arrow either way, so Calendar names none of them.

## Architecture

`CalendarService` owns supplied-snapshot window composition: filtering, team-name lookup, expansion and scoped live contributor fan-out. Contributor scope lifetime, team-filter exclusion, recurrence mapping, failure isolation and cancellation are unchanged. No contract or DI registration is added.

A lazy per-key cache miss cannot republish its old result after an intervening cache eviction or refresh. Replacement reloads discard the affected event for source retry after an intervening cache mutation, including an older null result; the cache becomes cold so load-all reads recover the complete event set.

**Owning services:** `CalendarService` (keyed inner: mutations plus the row loads the cache warms and refreshes from), `CachingCalendarService` (decorator exposing `ICalendarService` and `ICalendarQueries`), `CalendarFeedTokenService` (internal: the feed credential's lifecycle, plus the section's `IUserDataContributor` and `IUserMerge`), `ICalFeedService` (personal iCal feed orchestrator — owns no tables, injects no repository)
**Owned tables:** `calendar_events`, `calendar_event_exceptions`, `calendar_feed_tokens`
**Status:** (A) Migrated — own project, own `CalendarDbContext`, caching decorator per `design-rules.md` *Section caching pattern*. `ICalendarFeedContributor`, `CalendarFeedItem`, `IICalFeedService`, the shared form contract (`ICalendarEventForm`, `CalendarEventForm`, `CalendarEventTimes`) and `CalendarRecurrence` are public under `Contracts/` (a folder, not a `.Contracts` leaf — no consumer lives in Base and the fan-out inverts the arrow); the service, `UserCalendarViewComponent`, its view model and `ICalFeedApiController` are `internal`. The public `IICalFeedService` carries only `GetFeedItemsAsync`; ICS serialization uses the existing internal concrete service and the admin component reads token presence through `ICalendarFeedTokenService`. The public alias and internal controller resolve the same scoped feed instance. The gallery invokes the internal component by type, matching the `IUserPart` host. Nothing outside the section reads a calendar *event*.

- Service lives in `Services/CalendarService.cs` and never touches a `DbContext`. No test asserts it; it is a review-time rule.
- `ICalendarRepository` (impl in `Data/CalendarRepository.cs`) is the only code path that touches `calendar_events` / `calendar_event_exceptions` / `calendar_feed_tokens`, via `IDbContextFactory<CalendarDbContext>` (per-section DbContext) for per-call scoped contexts. `OwningTeamId` is a bare Guid, so no Teams table is mapped in `CalendarDbContext`.
- **Caching decorator** — `CachingCalendarService` (Singleton, in `Services/`) wraps the keyed Scoped inner `ICalendarService` and owns the `CalendarEventInfo` projection — every non-soft-deleted event row with its `Exceptions` collection embedded, keyed by event id. Load-all warmup uses `ICalendarService.GetAllEventInfosAsync`; per-key refresh uses `GetEventInfoAsync`. The window and detail reads (`ICalendarQueries`) use that snapshot: detail reads project a cached row, while window reads delegate the snapshot to the keyed inner's `ComposeOccurrencesAsync` for filtering, team names, expansion and live contributor fan-out. The decorator resolves only its inner and cache plumbing. It remains the sole query facade; the inner's composition method requires the supplied event snapshot. Every mutation path (`Create`, `Update`, `Delete`, `CancelOccurrence`, `OverrideOccurrence`) flows through the decorator, which delegates to the inner and then calls `ReplaceAsync` (inherited from `TrackedCache`) to refresh the single cache entry (or remove it if soft-deleted). **Per-occurrence writes (cancel/override) evict the PARENT event entry** — there is no separate cache row for `CalendarEventException`. Documented on the projection record (`CalendarEventInfo` `<remarks>`). Surfaced on `/Debug/CacheStats` as `Calendar.Event`. `TrackedCache` owns startup warmup; the decorator is registered as the hosted service.
- **Community calendar fan-out** — `GetOccurrencesInWindowAsync` merges its own-event occurrences with every `ICalendarFeedContributor.GetPublicItemsForWindowAsync` result when `teamId` is null (a team filter has nothing of a contributor's to show, since contributor items carry no team). Contributor items are mapped to `CalendarOccurrence` (a repeating item, one carrying `RecurrenceRule`, is expanded to its occurrences in the window first) with `EventId`/`OwningTeamId` as `Guid.Empty`, `Source` set to the contributor's name, and `Url` carried through for the view's link — never persisted, never entering the `CalendarEventInfo` cache. The merged list is unordered; `CalendarController` orders it by viewer-local display date, then instant, before rendering or taking a top-N. A contributor failure during fetching or recurrence expansion is logged at Error with the exception, and its entire batch is skipped without retaining partially expanded items; Calendar's own occurrences and other contributors still render. Caller cancellation is rethrown rather than logged as a contributor failure. Consumed by `Index`/`List`/`Agenda`; `Team` and `Event` always pass a non-null `teamId` so neither merges contributor items.
- **Cross-domain navs** — `CalendarEvent.OwningTeamId` is a bare Guid column with no FK constraint and no `OwningTeam` nav property. Display stitching routes through `ITeamService.GetTeamsAsync` (§6b in-memory join). Aggregate-local nav `CalendarEvent.Exceptions` is kept and eagerly loaded by the repository.
- **Cross-section calls** — public interfaces this section consumes: `ITeamService` (display names, team picker), `IAuditLogService` (mutation audit), `IUserService` (the iCal feed's unavailable/redirected-user guard), `IUserDataContributor` / `IUserMerge` (Base seams the feed token implements — inbound fan-outs, not calls Calendar makes).
- **iCal feed fan-out** — `ICalFeedService` is an orchestrator: no repository, injects `IEnumerable<ICalendarFeedContributor>` and iterates sequentially, rethrowing any contributor failure rather than silently omitting a section's items. Contributors supply app-relative deep links; Calendar resolves them through the configured `Email:BaseUrl` before serializing ICS, so non-production feeds keep their own host. It never reads `calendar_events` — the community calendar and the personal feed share a section, not a data path.
- **Architecture test** — `tests/Humans.Calendar.Tests/CalendarArchitectureTests.cs` asserts these and no more: `CachingCalendarService` implements both `ICalendarService` and `ICalendarQueries`; it surfaces `ICacheStats`; `CalendarEventInfo` is a sealed record; `CalendarEvent` keeps `OwningTeamId`; and the `CalendarAuditSubjectTypes` discriminators are string literals rather than derived from type names. The read surface being DTO-only is not asserted anywhere.

### Touch-and-clean guidance

- When adding new read-only controller actions, route through `ICalendarQueries`; mutations route through `ICalendarService`. Do not inject `CalendarDbContext` (or any `DbContext`) into `CalendarController`.
- Do not add navigation properties to Teams or Users on either entity — both carry bare Guids, and stitching happens in memory through the owning section's read interface.
- Every new mutation must write an `AuditLogEntry` via `IAuditLogService`; do not skip audit for "admin convenience" operations.
- Every new page must have a nav link (CLAUDE.md coding rules — no orphan pages).

- Occurrence cancellation/override returns false for a missing series, invalid identity, invalid override range/type or invalid exception entity, warning without an exception before persistence/audit. The editor and cancellation action use the existing localized occurrence refusal resource; dependency faults propagate without becoming validation feedback. New exception identities must be generated by the series; existing exceptions remain editable after recurrence-rule changes. Date/time validation precedes repository mutation; legacy all-day identity conversion and preserved cancellation override fields remain. Only a successful write refreshes the parent cache; a refusal or fault clears its snapshot.

`CalendarService` owns occurrence cancellation/override, identity checks, legacy all-day exception handling and exception persistence. Series updates and occurrence writes share range/type validation in `CalendarRecurrenceRules`; every mutation reuses `CalendarService` for the existing post-commit audit-failure policy.
