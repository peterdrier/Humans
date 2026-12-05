<!-- freshness:triggers
  src/Sections/Humans.Events/**
  src/Sections/Humans.Events/Contracts/**
  src/Sections/Humans.Camps.Contracts/**
  src/Sections/Humans.Users.Contracts/**
  src/Sections/Humans.Settings/Contracts/ISettingsService.cs
  src/Sections/Humans.Settings/Contracts/IEventSettingsChangeListener.cs
  src/Sections/Humans.Camps/Contracts/HumansCampControllerBase.cs
  tests/Humans.Events.Tests/**
-->
<!-- freshness:flag-on-change
  Event submission/moderation lifecycle, guide settings window, public API surface, favourites/preferences, and the IEventService public contract — review when Events services/entities/controllers/view component change.
-->

# Events — Section Invariants

Event programming: submission, moderation, browsing, export, and preference management for festival events.

## Concepts

Category and venue pickers reuse the management read records. Linked-event counts are populated by management reads and fetched fresh for admin pages; cache warmups reuse those records without a second projection.

Guide API start timestamps use `DateFormattingExtensions.ToIso8601`, the shared
seconds-precision UTC format, for both approved and moderation projections.

- An **Event** is a submitter-authored event entry (title, description, category, schedule, location) in a Pending → Approved/Rejected/ResubmitRequested lifecycle.
- An **EventGuideSettings** singleton configures the submission window, publish date, and print slot cap for the active event edition.
- An **EventCategory** is a moderator-managed taxonomy with display order, sensitivity flag, and active/inactive status.
- An **EventVenue** is a named on-site location available as a venue selection for events.
- An **EventModerationAction** is an append-only audit record of a single moderation decision on an Event.
- An **EventFavourite** records that a user has bookmarked an Event for their personal schedule.
- Browse uses a whole-event favourite target when an event cannot expand into occurrences: non-recurring events, empty recurrence days, or missing gate date/timezone. Any retained day bookmark marks that whole-event card as favourited; removing it clears the event’s bookmarks through the existing whole-event removal path.

- Camp-submission list composition is private to `EventService`, shared by its submission-summary and bulk-upload template methods. Controllers use those composed results; the cache exposes no raw camp-submission read.
- `EventService` owns guide settings, category and venue reads/mutations and their projections. Missing-edition refusals, timezone conversion, linked-entry deletion guards, ordering metadata and cancellation are unchanged; the owner shares existing dependencies without a new DI registration or public contract.
- `EventService` owns favourites, category preferences, personal calendar expansion and complete GDPR export preparation. The existing `EventInfo` type owns the shared entity projection, and the guide-ID lookup has one implementation reused by schedule and other service reads. Query order, event scoping, recurrence fallback, whole-event removal, stored history and cancellation are unchanged; no DI registration or public contract is added.
- `EventService` owns approved-guide CSV preparation and its export audit. `EventService` delegates through its existing entry point. Guide scoping, camp/submitter enrichment, recurrence expansion, CSV columns, cancellation and audit order are unchanged; the bulk-upload template remains a separate round-trip format.
- Schedule, favourites API and calendar reads share the same favourite projection. Calendar reads reuse the guide/calendar context loaded for that projection when expanding occurrences, rather than loading it again. If an event becomes non-recurring, its recurrence selection is empty, or gate-date/timezone context is unavailable, retained day bookmarks project as one whole-event target: one schedule entry, no self-conflict, one calendar UID, and removal clears all its bookmarks. Stored favourite history and GDPR exports remain intact.
- Favourite controls for the same event share a pending mutation and refresh through the existing favourites projection after success. Every affected occurrence heart reflects the remaining bookmarks, including when a day request removes a whole-event bookmark; unrelated day bookmarks remain selected. Schedule removes every row for the event when no bookmarks remain.
- Favourite mutations are same-origin, cookie-authenticated requests protected by an antiforgery token rendered with each favourite control.
- An **EventPreference** stores a user's excluded category slugs as a JSON list.
- The moderation service read supplies duplicate candidates on its internal `EventInfo` rows; the controller only maps them for display. Moderation duplicate warnings compare actual occurrences of Pending/Approved events from the same camp, using the shared half-open overlap rule. Recurrence expands on both sides; each other event appears once, with its earliest overlapping occurrence shown. Without gate-date/timezone context, authored starts remain the fallback.

- **Recurring events** have `IsRecurring = true` and a comma-separated `RecurrenceDays` field encoding integer day offsets from gate-opening date. Individual, barrio and moderator forms reject malformed, repeated or out-of-window offsets before saving, and `SubmitEventAsync`, `ResubmitAsync` and `AdminUpdateAsync` refuse them too; each selected offset must be within `0..EventEndOffset`. Storage preserves the complete selection without a separate character cap. An empty selection retains the authored-start fallback, and non-recurring forms ignore recurrence input.
- The entity, cached event projection, and approved-event contract share one occurrence-expansion implementation. It preserves stored offset order, ignores malformed tokens, applies an optional day filter only to recurring events, and resolves each occurrence at the event's local start time using lenient timezone conversion. Without a gate date or timezone, every consumer falls back to the authored start instant, even for a day-filtered recurring event.
- Member-facing event duration labels use the shared `EventDurationFormatter` and `EventsResource` short-unit keys, so submission forms, browse results, and the dashboard card display the active culture consistently.
- Duration selectors retain any accepted current value outside their standard 15-minute choices, so unrelated edits preserve nonstandard durations.
- Individual and moderator forms preserve the timed duration when toggling all-day. Editing an all-day event starts with a 60-minute timed fallback; the server encodes all-day as midnight plus 1440 minutes, independently of that selection.

## Data Model

### Event

**Table:** `events`

| Property | Type | Notes |
|----------|------|-------|
| Id | Guid | PK |
| Title | string | max 80 |
| Description | string | max 450 |
| CategoryId | Guid | FK → EventCategory |
| CampId | Guid? | FK only → Camp (Camps section); null for individual submissions |
| GuideSharedVenueId | Guid? | FK → EventVenue; nullable |
| SubmitterUserId | Guid | FK only → User (Users section) |
| EventSettingsId | Guid? | Bare id of Settings' `settings_events` row the entry belongs to; stamped from `EventGuideSettings.EventSettingsId` on submit and bulk import. Nullable storage retained for legacy rows; configured guide reads require an exact event id |
| StartAt | Instant | NodaTime; UTC |
| DurationMinutes | int | 15–1440 on the individual and admin forms (1440 = the all-day encoding); 15–480 on the barrio form; bulk CSV requires 15-minute steps |
| IsRecurring | bool | |
| RecurrenceDays | string? | comma-separated day offsets, e.g. "0,1,2" |
| LocationNote | string? | max 120 |
| Host | string? | max 40; optional display name for the person running the event |
| PriorityRank | int? | null = unranked; lower = higher priority in print guide |
| Status | EventStatus | enum (see below) |
| AdminNotes | string? | moderator-only notes |
| SubmittedAt | Instant | set on first Submit(); updated on resubmit |
| LastUpdatedAt | Instant | |

**Cross-section FKs:** `CampId` → Camp entity (Camps section) — FK only; `SubmitterUserId` → User (Users section) — FK only. No cross-section navigation properties exist on the entity; its navs (`EventVenue`, `Category`, `EventModerationActions`, `EventFavourites`) are all section-local.

### EventStatus

The enum is internal in `Domain/`. Its names and numeric values remain unchanged; `events.Status` stores the names as required strings of at most 30 characters.

| Value | Description |
|-------|-------------|
| Draft | Saved but not yet submitted for review |
| Pending | Submitted, awaiting moderation |
| Approved | Published to the public guide |
| Rejected | Declined; submitter notified |
| ResubmitRequested | Returned for edits; submitter notified |
| Withdrawn | Pulled by the submitter or a moderator |

### EventModerationAction (append-only)

**Table:** `event_moderation_actions`

| Property | Type | Notes |
|----------|------|-------|
| Id | Guid | PK |
| GuideEventId | Guid | FK → Event (Restrict delete) |
| ActorUserId | Guid | FK only → User |
| Action | EventModerationActionType | string-stored enum |
| Reason | string? | max 500 |
| CreatedAt | Instant | |

Append-only audit log. DB-level: `OnDelete(DeleteBehavior.Restrict)` prevents cascade-deleting history when a GuideEvent is deleted. Action values: `Approved` / `Rejected` / `ResubmitRequested` (state-transition decisions, Pending-only), `Edited` (an admin/moderator in-place field edit — **not** a state transition; appended directly without going through `Event.ApplyModerationAction`), and `Withdrawn` (a moderator pulled an event the submitter could have withdrawn — Pending or Approved, or Draft for an individual event; the status change goes through `Event.Withdraw`, and a submitter's own withdrawal appends nothing).

### EventGuideSettings (singleton)

**Table:** `event_guide_settings`

| Property | Type | Notes |
|----------|------|-------|
| Id | Guid | PK |
| EventSettingsId | Guid | Bare id of Settings' `settings_events` row |
| SubmissionOpenAt | Instant | |
| SubmissionCloseAt | Instant | |
| GuidePublishAt | Instant | |
| MaxPrintSlots | int | Admin form accepts 0–10000; 0 = unlimited |
| CreatedAt | Instant | |
| UpdatedAt | Instant | |

### EventCategory

**Table:** `event_categories`

| Property | Type | Notes |
|----------|------|-------|
| Id | Guid | PK |
| Name | string | max 60 |
| Slug | string | max 60; unique |
| IsSensitive | bool | |
| IsActive | bool | |
| DisplayOrder | int | |

### EventVenue

**Table:** `event_venues`

| Property | Type | Notes |
|----------|------|-------|
| Id | Guid | PK |
| Name | string | max 120 |
| Description | string? | max 500 |
| LocationDescription | string? | max 120 |
| IsActive | bool | |
| DisplayOrder | int | |

### EventFavourite

**Table:** `event_favourites`

| Property | Type | Notes |
|----------|------|-------|
| Id | Guid | PK |
| UserId | Guid | FK only → User |
| GuideEventId | Guid | FK → Event |
| DayOffset | int? | Day offset (from gate opening) of the favourited occurrence of a recurring event. Null = whole event (every occurrence). Rows created before this column existed also mean "whole event". |
| CreatedAt | Instant | |

Unique constraint on (UserId, GuideEventId, DayOffset) with `NULLS NOT DISTINCT` (PG15+), so a user cannot hold two whole-event (null-day) favourites for the same event. A duplicate caught at insert returns the same already-favourited result as the initial lookup; unrelated persistence failures still propagate. Favourite-button requests reject redirects: an onboarding, status or login page cannot masquerade as a successful save. A failed request keeps the heart and schedule row unchanged, shows the existing localized error and permits retry.

Adding a favourite requires a currently approved event. A supplied day on a recurring event with authored recurrence days must match one of those offsets; invalid targets are rejected before persistence (API 404 for missing/unpublished events, 400 for invalid occurrence days). Null still favourites the whole event, and non-recurring events retain their day-ignoring expansion behavior.

### EventPreference

**Table:** `event_preferences`

| Property | Type | Notes |
|----------|------|-------|
| Id | Guid | PK |
| UserId | Guid | FK only → User; unique |
| ExcludedCategorySlugs | string | JSON array of category slugs |
| UpdatedAt | Instant | |

## Routing

| Controller | Route prefix | Audience |
|-----------|--------------|----------|
| `EventsController` | `/Events/` | All active members |
| `EventsController` (barrio actions) | `/Events/Barrio/{slug}/` | Camp Lead or Workshop Lead (per camp); CampsAdmin / Admin globally |
| `EventsController` (barrio bulk upload) | `/Events/Barrio/{slug}/BulkUpload` | Camp Lead or Workshop Lead (per camp); CampsAdmin / Admin globally |
| `EventsModerationController` | `/Events/Moderate/` | EventsAdmin, Admin (Board read-only) |
| `EventsDashboardController` | `/Events/Dashboard/` | EventsAdmin, Admin (Board read-only) |
| `EventsExportController` | `/Events/Export/` | EventsAdmin, Admin (Board reads the page, no CSV) |
| `EventsAdminController` | `/Events/Admin/` | EventsAdmin, Admin (Board read-only) — `Settings` has no GET (only `POST SaveSettings`); the guide-settings form is the `/Settings#event-guide` tab (peterdrier/Humans#1634) |
| `EventsApiController` | `/api/events/` | Public (CORS) + authenticated same-origin |

Member create, edit, withdrawal and bulk-import preflight reads retain browser cancellation, including invalid-form dropdown preparation. Mutation calls and post-attempt form hydration remain detached so committed work can finish. Moderator preflight reads also retain browser cancellation through actor, event, settings, camp and invalid-form lookups; moderation, withdrawal and edit mutations remain detached.

## Actors & Roles

| Actor | Capabilities |
|-------|--------------|
| Any active member | Browse approved events; submit individual events during open window; manage own favourites and category preferences; view own submissions |
| Camp Lead or Workshop Lead | Submit and manage barrio events via `EventsController` (`/Events/Barrio/{slug}/*`), shown in their **My Submissions** page alongside personal submissions; authority resolved per request by `HumansCampControllerBase.ResolveCampEventManagementAsync` (Camps-owned; `CampOperationRequirement.SubmitEvent` over `CampInfo.IsEventManager`). Workshop Leads do NOT gain general camp-management authority. Can bulk-upload events via CSV at `/Events/Barrio/{slug}/BulkUpload` (US-26.10). |
| EventsAdmin, Admin | All active member capabilities. Additionally: view moderation queue, approve/reject/request-resubmit events, **edit any event's fields in place from the moderation queue (any status; status preserved, no re-queue)**, view dashboard, download CSV export, print guide; manage guide settings (`/Settings#event-guide`), event categories, shared venues. The guide-settings tab, dashboard, and export reads propagate the browser abort token through their dependencies. |
| Board | Read the moderation queue, dashboard, categories, venues and export page; change nothing and download no CSV (`EventsPolicies.Read`) |

## Invariants

- Configured-guide camp enrichment uses the guide event ID through Camps' existing event-scoped contract, which supplies only the matching season. Browse, schedule, API, dashboard, moderation, print and CSV use that season's name; another event in the same year or a future season cannot replace it. Missing event settings yield no camp enrichment. Authoring labels (My Submissions, camp forms and bulk templates) resolve the configured guide season explicitly, using the slug if that season is absent. Camp-management authorization and managed-camp selection retain their existing policy.


- Camp/profile event cards resolve the viewer before loading approved rows and
  favourite IDs, so merged cookies mark the survivor's favourites. Missing accounts
  render no card; cancelled account lookup propagates cancellation.

- API favourites, category preferences and personalised public browse exclusions
  resolve the signed-in account before owner calls, so merged cookies use the
  survivor's rows. Missing accounts retain anonymous public browse and receive 401
  on authenticated operations. CSV exports resolve the same canonical audit actor;
  account preflight honours browser cancellation while mutation tokens stay unchanged.

- Moderation submitter labels and the browse page’s individual-host fallback render through Human by user ID, without controller name hydration. On browse cards, authored host text takes precedence and camp events have no submitter-name fallback. Missing identities use the shared localized unknown label. API, CSV and email name projections remain separate live text consumers.
- The guide shows one event: `EventGuideSettings.EventSettingsId`. Submission lists, the barrio CSV's existing rows, approved events (and the approved-event cache), favourites, the moderation queue and counts, camp overlap checks, the dashboard and the guide export only include entries explicitly assigned to that event (`Event.IsInEvent`). Unassigned entries are excluded from configured guides. Entries of other events are kept, never deleted, and still reach GDPR export and by-id owner/moderator lookups. Pointing the guide at another event rebuilds the approved cache.

- The `events.event-ids` data migration and unassigned-entry fallback are retired: production reported `pending: 0, done: true` at `https://humans.nobodies.team/api/data-migrations` on 2026-11-05. Unscoped reads (no configured event filter), GDPR export and by-id owner/moderator lookups retain entries across all events.

- Approve, reject, request-edit and moderator-withdraw forms reject invalid model binding or validation with HTTP 400 after resolving the moderator, before event reads or writes. This includes the moderation reason’s 500-character limit.

- Individual-event edit GET and POST share the event lookup, individual-route ownership check and editable-status refusal. Missing/camp events return 404 before ownership denial; non-owners require EventsAdmin/Admin, and non-editable events redirect with the existing message.

- Guide settings and event forms share the section’s local-time conversion helper: configured zones use lenient DST resolution, and an unavailable zone treats local values as UTC. NodaTime inputs retain their sub-tick precision.

- Category and venue create/edit forms require explicit active and display-order values; categories also require the sensitivity choice. Missing fields cannot reactivate an inactive entry, clear its sensitivity marker or reset its order. Explicit false and order zero remain valid, and form summaries display missing-field errors.

- Personal, barrio and moderation authoring forms require explicit start date, start time, duration and recurrence choices; personal and moderator individual forms also require the all-day choice. Moderator camp forms require the priority-rank field, with an explicit blank still clearing the rank. Missing fields refuse the save before event changes or persistence. Start-date fields bind as `DateOnly`, so a submitted timestamp cannot add a hidden time component to the chosen start time. Start-time fields bind as `TimeOnly`: negative, multi-day and overflowing durations are invalid form input rather than offsets to the chosen date. Explicit midnight, late-night clock times, 60-minute durations and false choices remain valid. Validation summaries show field errors even when an all-day toggle hides the timing inputs.

- Individual, barrio and moderation editor forms share `_EventFormScripts`: title/description character counters, recurrence visibility and selected-day submission, plus all-day timing visibility where available. Counters use each input’s existing maximum length. Typing or clearing text updates the remaining count without changing the localized labels or server validation.

- Admin category/venue GETs and moderation queue/edit GETs retain request cancellation through their service reads and settings, camp and submitter lookups.
- Adding a favourite returns explicit outcomes for unavailable events, invalid recurrence days and existing favourites (HTTP 404, 400 and 409). Unexpected dependency failures propagate rather than being presented as invalid targets; refusals do not write.
- Events API GETs retain browser cancellation across guide/burn settings, approved events, categories, preferences, favourites and camp/submitter lookups. Cancellation propagates without a fallback response; authenticated mutation endpoints retain their existing token boundaries.

- Global-search result rows pass browser cancellation to the approved-event lookup; approved-only visibility and missing-result behavior are unchanged.

- `Event.Resubmit` owns re-queue transitions for individual edits and bulk uploads: pending events retain their submission time; approved edits become pending with a fresh submission time. `EventService` validates the entire CSV before applying changed rows; template rendering and row validation retain their existing helpers.
- Individual and camp submitter edits check `EventInfo.CanEdit`, which uses `Event.IsEditableBySubmitter`, before changing fields. Every permitted status is accepted by `ResubmitAsync`; the controllers call it directly without exception-message classification.


- GDPR export projection is prepared by `EventService`; the `Events` slice key, field names, ordering, requested-account preference selection, merge-chain reads and cancellation are unchanged.
- The `Events` GDPR export includes the person’s personal and camp submissions in every status, with authored content and schedule fields, alongside favourites and category preferences. The contributor resolves `AllUserIds` so archived merge sources are included throughout; submissions are filtered to those submitter IDs and unrelated members remain excluded. The existing `Preference` key retains its object/null shape for the requested account; `AdditionalPreferences` includes exclusions under the other identities in its merge chain. Internal moderator notes are excluded. Export reads do not alter rows.

- Account merge (`IUserMerge`, carried by `CachingEventService`, which refreshes the approved-event cache afterwards) moves the source's submissions (`SubmitterUserId`, stamping `LastUpdatedAt`), favourites and category preference onto the survivor in one save. A source favourite the survivor already covers — same day, or either side whole-event — is deleted; the survivor's favourites are never changed. The survivor's preference wins: the source's row moves only when the survivor has none, otherwise it stays on the archived account as history (exported via `AdditionalPreferences`, erased with the merge chain). Moderation-action actors are history and stay put. Re-running the fold is a no-op; the merge orchestrator owns the audit entry.

- Barrio bulk CSV uploads detect comma/semicolon separators from the first non-comment header line through CsvHelper’s quote-aware detector. Separators inside quoted working-column names cannot change the format; comments, reordered/extra columns and physical row numbers retain their existing behavior.
- A new or changed nonempty CSV weekday selection must match at least one day in the event calendar. Otherwise the whole import is refused before mutation, with the existing localized calendar error. Explicitly blank selection retains the authored-start fallback; unchanged weekday selections retain their authored offsets without reconversion.
- CSV header/cell refusals return keys and physical file-row arguments, with no importable rows on failure. The upload controller renders every refusal in the uploader's culture; unexpected parse/stream exceptions stay in logs and show generic feedback. Dependency `FormatException` text is never shown to members.

- My Submissions, individual submit/edit forms, Schedule and Browse GETs preserve request cancellation through viewer, guide/burn settings, dropdown, submission, camp, favourite and submitter reads. Shared form helpers keep their default token for POST redisplays; event mutations and permission gates are unchanged.
- My Submissions selects camp management blocks from the guide's configured event projection, including that season's Lead and Workshop Lead roles. Roles in another event, even in the same year, cannot create a block. An unconfigured guide shows no camp blocks; Camps' public-year settings do not select this page's audience or labels.
- Existing-event member/moderator forms, recurrence validation, camp labels and moderation-feedback links use the record's own event metadata. Changing the guide's configured event cannot change an older submission's timezone or allowed recurrence days. The internal edit projection carries that event id; legacy unassigned records retain the configured-guide fallback. Authorization, guide-configuration gates and stored event ownership are unchanged.

- Submissions are only accepted when `now >= EventGuideSettings.SubmissionOpenAt && now <= EventGuideSettings.SubmissionCloseAt`; `SubmitEventAsync` and `BulkImportAsync` refuse submissions outside it (the controller checks the same window first). If it closes after that check, both services return a refusal without writing or emailing; individual, barrio and CSV upload actions show the existing localized closed-window message rather than a server error. `SubmitEventAsync` also performs the Draft→Pending `Submit` transition. Editing, resubmitting or withdrawing an existing individual or barrio event stays open after the window closes, by design: late corrections still reach a moderator.
- Personal calendar-feed descriptions reuse the Events host/category labels in the request UI culture, in all supported languages; authored text, event data and iCal identifiers remain unchanged.
- The individual and barrio submission forms render their field labels through `EventsResource` in every supported culture. Their required-field, length, and range validation messages use shared resources in all supported cultures; validation limits are unchanged.
- The My Submissions controller orders both personal and barrio event lists newest-submitted first; the service returns personal and camp submission counts and event data through the shared internal summary without a display sort. Both summaries count every submitted row, and only Approved/Pending rows in those status buckets.
- Approved-event reads return filtered data without display ordering. Browse, print, API, cards and Scanner own their ordering. The API preserves event start order and lists barrios by their earliest event; the widget gallery selects the earliest approved event explicitly.
- Submission and moderation lifecycle emails are best-effort after the event write commits. Submitter lookup, message preparation, and delivery failures are logged without turning the committed operation into a reported failure. After commit, submitter lookup and delivery are independent of request cancellation; the event write itself retains the caller’s token. Missing or whitespace-only submitter addresses skip email with a Warning, without affecting the committed status change.
- A moderation action (Approve/Reject/RequestEdit) may only be applied to a `Pending` event, and Reject/RequestEdit require a reason; `ApplyModerationAsync` returns either refusal as a `ModerationOutcome` and the controller maps it to its message; any other failure propagates.
- An admin/moderator in-place edit (`EventsModerationController.Edit`/`Update` → `IEventManagement.AdminUpdateAsync`) may edit **any** event in **any** status and **preserves `Status`** — an Approved event stays Approved/published and is never re-queued to Pending (contrast `ResubmitAsync`, the submitter path, which does re-queue). It appends an `Edited` `EventModerationAction` (actor + optional note) and never changes the event's camp association or submitter.
- `EventModerationAction` records are never deleted or updated — `OnDelete(DeleteBehavior.Restrict)` prevents cascade; no Update paths exist in the repository.
- Individual and barrio submissions and resubmissions require an existing active category, rechecked by the service before mutating the event. Individual submissions and resubmissions also require an existing active shared venue; barrio events use their camp location and require none. Refusals redisplay the form with entered content and a localized error on the affected selector; approved events remain approved and cached when an edit is refused. Internal save results identify the refused selector and distinguish selection refusals from a closed submission window. Moderator editing retains its all-category selection.
- Category slugs are globally unique (unique constraint enforced at DB level; service validates before create/update).
- `EventsApiController` is gated behind `EventsFeatureFilter` at class level and `[EnableCors("EventsApi")]`; the public endpoints allow unauthenticated access while `[Authorize] + [DisableCors]` endpoints are same-origin only.
- Excluded category slugs stored in `EventPreference.ExcludedCategorySlugs` are validated against active categories before save. This validation read observes browser cancellation; saving the preference remains detached. The API accepts mixed-case slugs; preference reads normalize them to the categories’ canonical lowercase form, and saves store lowercase slugs, so accepted exclusions work in both cached and database-backed browsing. Reading older mixed-case preferences never rewrites their rows.
- Bulk CSV parsing and row-validation errors use the uploader’s UI culture, while column names and CSV syntax tokens remain unchanged. Invalid CSV values and quoting produce warnings without exception details; unexpected read or parser failures produce error logs with their exception, while the uploader sees generic feedback. Bulk CSV upload is all-or-nothing: if any row fails validation, no events are created or updated. After validation, all changed rows commit in one repository save; a persistence failure preserves existing events and creates none. Its bounded in-memory read stops when the request is aborted. Existing recurring events keep their authored day offsets when the CSV weekday selection is unchanged, even if other fields change; a changed recurrence selection is expanded across the event window. Rows with a non-empty `Id` update the matched camp event; rows with an empty `Id` create a new event. Both paths apply CSV columns through the same mapping, retaining existing identity and submitter fields on edits. Each existing-event `Id` may appear only once, so conflicting edits cannot silently overwrite each other, a category name must identify exactly one active category, and recurrence values must use `true`/`false` plus the documented weekday tokens. `Withdrawn` events cannot be modified via bulk upload.
- `StartAt` is always stored as UTC `Instant`; timezone conversion is done at presentation layer using `EventGuideSettingsView.TimeZoneId`.
- All authoring forms and bulk CSV validation require the event start and end to fit years 0001–9999 in both UTC and the event timezone. Unsupported calendar values return form or localized row errors before any event is saved; valid dates outside the event window remain accepted.

- Barrio submit/edit GETs and the CSV-template GET propagate browser cancellation through their camp/user authorization reads, guide/event settings, event lookup and form/template data. Writes begin only after the preflight reads finish.
- Refused individual and barrio create/update POSTs propagate browser cancellation through the category/venue reads that rebuild their forms. Submission and resubmission writes retain their non-cancellable boundary.
- Admin settings, category and venue POSTs propagate browser cancellation through read-only preflight checks and refused-settings form reloads. Configuration and taxonomy writes remain independent of browser cancellation.

## Negative Access Rules

- Non-moderators **cannot** approve, reject, or request edits on any event.
- Non-moderators **cannot** create, edit, or delete event categories or shared venues, or modify guide settings.
- A submitter **cannot** moderate their own event.
- The public API (`/api/events/events`, `/api/events/barrios`, `/api/events/categories`) **cannot** return unapproved events.
- Favourites and preferences endpoints **cannot** be accessed cross-origin (enforced by `[DisableCors]` on all `[Authorize]` API actions).
- Barrio events **cannot** be submitted by a user who is not a Camp Lead, Workshop Lead, CampsAdmin, or Admin for that camp.

## Barrio CSV format

The template download contains non-withdrawn camp events and format comments. Uploads accept UTF-8 comma- or semicolon-separated files, quoted multiline cells, `#` comments, reordered headers and extra columns. `Id`, `Barrio`, `Status`, `LocationNote`, `Host` and `RecurrenceDays` headers are optional; the remaining headers below are required. Empty `Id` creates an event; a supplied ID must belong to this camp and occur only once. Unchanged rows preserve status, changed rows re-enter moderation, and omitted rows remain untouched. Bulk creation sends no per-row submission email.

```text
Id,Barrio,Status,Title,Description,Category,Date,StartTime,DurationMinutes,LocationNote,Host,IsRecurring,RecurrenceDays,PriorityRank
```

| Column | Rules |
| --- | --- |
| `Id` | Guid or empty. **Empty** → new event. **Non-empty** → update existing event. Keep an existing Id to edit that event; clearing it creates a new event. |
| `Barrio` | Read-only. Pre-filled with the camp name. Ignored on upload — for reference only. |
| `Status` | Read-only. Pre-filled with the current event status. Ignored on upload — for reference only. Helps leads know which events are live before editing. |
| `Title` | Required. Max 80 chars. |
| `Description` | Required. Max 450 chars. |
| `Category` | Required. Category name, case-insensitive (e.g. `Food and drink`). |
| `Date` | Required. `yyyy-MM-dd`. Event start and end must fit years 0001–9999 in UTC and the event timezone. |
| `StartTime` | Required. `HH:mm`. |
| `DurationMinutes` | Required. Integer, 15–480, in 15-minute increments. |
| `LocationNote` | Optional. Max 120 chars. |
| `Host` | Optional. Max 40 chars. |
| `IsRecurring` | `true` or `false`; blank is read as false. |
| `RecurrenceDays` | Only used when `IsRecurring` is true. Space-separated day names: `Mon Tue Wed Thu Fri Sat Sun`. Converted to day offsets from gate-opening date for new or changed recurrence selections. An existing event retains its authored offsets when the weekday selection is unchanged, including during edits to other fields. |
| `PriorityRank` | Optional. Integer 1–100 when present; blank = unranked (sorted last in the print guide) and round-trips as blank. |

## Guide presentation

The member browser combines day, active-category, shared-venue, keyword and favourites-only filters, applying the member's saved category exclusions. Its GET form reloads the filtered list; it has no temporary show-excluded override. Each entry displays details inline rather than opening a separate detail screen. Occurrences are grouped by day and ordered by local start time.

The print guide is an HTML view, not a generated PDF. When a positive maximum slot count is configured, it selects occurrences by priority rank (unranked last), then start time, before grouping the selected entries chronologically by day. Board may read this view; only EventsAdmin/Admin may download the approved-guide CSV.

## Triggers

- Submission and moderation lifecycle emails skip missing or tombstoned submitters even when an address remains readable. The event change and moderation history stay committed; live merge survivors remain deliverable.
- When a moderation action is applied: an email notification is sent to the submitter (`IEmailService.SendAsync` with the `EventsEmails.EventLifecycle` message — Events owns the four lifecycle templates, internal `EventsEmails` plus the `EventsEmailPreviews` gallery contributor registered in `Section.Register`; the copy lives in `EventsResource` in all supported cultures and renders in the submitter's supported preferred language, with English fallback for blank, malformed or unsupported preferences (`memory/architecture/email-templates-live-in-sender.md`, peterdrier/Humans#1651)), coordinated by `EventService.ApplyModerationAsync` behind the existing service entry point (the controller passes the submitter-edit URL; the service owns the send).
- When a moderator approves an event: `Event.Status` transitions to `Approved` and an `EventModerationAction` record is appended.
- A moderator may withdraw whenever the submitter could (`Event.CanBeWithdrawnBySubmitter`); `IEventManagement.ModeratorWithdrawAsync` returns `false` and writes nothing otherwise. When a moderator withdraws (`ModeratorWithdrawAsync`): `Event.Status` transitions to `Withdrawn` and a `Withdrawn` `EventModerationAction` naming the moderator is appended.

- CSV guide downloads keep the EventsAdmin/Admin policy and existing columns. The owning service builds the file and writes `EventGuideExported` with the authenticated actor and emitted row count (recurring occurrences count separately), including empty/repeated downloads. Print-guide composition uses existing approved-event/settings reads, without the CSV’s SubmitterName column.

## Cross-Section Dependencies

- **Audit actions:** declared on `EventsAuditActions` (`src/Sections/Humans.Events/EventsAuditActions.cs`), one `AuditActionDefinition` each, written through `IAuditLogService`: `EventGuideExported`.
- **Users**: `EventsApiController` calls `IUserService.GetUserInfoAsync(userId)` for the individual-host burner-name fallback; moderation and browse render submitter names and moderation actors through `<vc:human>` from the user ID; the current user comes from `HumansControllerBase` over the same interface.
- **Camps**: controllers, `EventGuidePageBuilder` and `EventService` call `ICampService.GetCampsForEventAsync(eventSettingsId)` (through `EventsLookupHelpers.LoadCampsByIdAsync`) to resolve camp display data per event. `Event.CampId` remains a bare FK column. Camp-event submission authority on `EventsController` barrio actions is sourced from `CampOperationRequirement.SubmitEvent` resource authorization (backed by `CampInfo.IsEventManager`) — the Lead OR Workshop OR-check that consumes `CampRoleAssignment` rows whose `CampRoleDefinition.SpecialRole` is `Lead` or `Workshop` (issue nobodies-collective/Humans#753). Moderation authority remains global (EventsAdmin / Admin) — no camp-scoped moderation.
- **Camps and Profiles (downstream consumers):** the Camp detail page (`/Camps/{slug}`) renders the Events-owned `EventsCardViewComponent` (`src/Sections/Humans.Events/ViewComponents/EventsCardViewComponent.cs`) through Camps' `ICampPart` seam (`Section.cs` contributes `new CampPart(typeof(EventsCardViewComponent))`; Camps' `CampPartsViewComponent` invokes it by `Type` with `CampPartArgs(CampId)`, peterdrier/Humans#1815), which reads `IEventService` with the request-abort token to list the camp's approved events — title, category, description, schedule, venue, host — with per-row favourite hearts that toggle in place via the JSON favourites API (`POST /api/events/favourites/{eventId}`, no page reload). Events contributes the same component to profile pages through `IUserPart`; Users and Camps each compose their own descriptor and supply the target id, so neither view names Events. The component auto-hides when there are no approved events or the Events feature is off. Profile cards show only the user's personal (non-camp) submitted events — events submitted under a camp appear on the camp's page.
- **Search (contributor):** Events' `Section` is an `ISearchContributor` — the `Event` category (`Events_Search_Category`, weight 40) maps `IEventService.SearchAsync(query, int.MaxValue)` to `SearchHit`s and is enabled only with `Features:Events`, so its chip, heading and search vanish with the flag. `/Search` renders every event hit through this section's own public `<vc:events-search-result key>`, which reads the row via `IEventService.GetApprovedEventByIdAsync` (an O(1) hit on the approved-only cache) and builds the `/Events/Browse?q=` link itself. Search passes the id and no display fields (nobodies-collective/Humans#1062). No `Features:Events` check on the component: the flag already gates the only producer of those ids. Events does not depend on Search.
- **Settings (edition settings)** — there is no `EventSettings` navigation. The linked edition is Settings' `settings_events` row, read through `ISettingsService.GetEventSettingsByIdAsync(EventGuideSettings.EventSettingsId)`, which returns an `EventSettingsInfo` DTO (identity, timezone, gate-opening date, build-calendar offsets, EE capacity); the Settings entity never crosses the section boundary. Settings-side saves arrive via `IEventSettingsChangeListener`, and the per-section `/Settings#event-guide` tab is contributed through `ISectionSettings`.
- **Calendar**: `EventService` implements `ICalendarFeedContributor` to feed a user's favourited approved events into the personal iCal feed.
- **Gdpr**: `CachingEventService` implements `IUserDataContributor` (export and erasure).
- **Users**: `CachingEventService` implements `IUserMerge` (account-merge fold).
- **Email**: `IEmailService` (injected into `EventService`) for submission confirmation and moderation outcome notifications.

## Architecture

**Owning services:** `EventService` (`Humans.Events.Services`), `EventRepository` (`Humans.Events.Data`)
**Owned tables:** `events`, `event_guide_settings`, `event_categories`, `event_venues`, `event_moderation_actions`, `event_favourites`, `event_preferences`
**Status:** (A) Migrated — own project `src/Sections/Humans.Events` with the cross-section surface in its `Contracts/` folder. Everything but `Section`, `EventsResource` and the migrations is `internal` — HUM0034 enforces it, including controller-nested request/view-model types.

### For (A) Migrated sections

- `EventService` lives in `src/Sections/Humans.Events/Services/` and never imports `Microsoft.EntityFrameworkCore`.
- `IEventRepository` (impl `EventRepository` in `src/Sections/Humans.Events/Data/`, `IDbContextFactory<EventGuideDbContext>`) is the only code path that touches this section's tables via `DbContext`.
- **DbContext** — `EventGuideDbContext` (`src/Sections/Humans.Events/Data/EventGuideDbContext.cs`, `internal sealed`) is the section's own per-section EF model: maps `event_guide_settings`, `event_categories`, `event_venues`, `events`, `event_moderation_actions`, `event_preferences`, `event_favourites`, with its own `__EFMigrationsHistory_EventGuide` table and migrations under `Data/Migrations/` (baseline `20260715112050_BaselineEventGuide`). The app-wide event calendar lives in Settings' `settings_events` (`SettingsDbContext`), the similarly-named `shift_event_settings` table is Shifts' own knobs row (`ShiftsDbContext`), which Events never reads, and `EventParticipations` is Users-owned (`UsersDbContext`) — hence `EventGuideSettings.EventSettingsId` remains a bare cross-context id read via `ISettingsService`. Same database and connection as every other section context.
- **Category and venue display ordering** belongs to the browse/form/moderation/dashboard controllers and categories API, using `DisplayOrder`. Cached active-list reads supply facts without display ordering; reorder-neighbour selection stays in the repository.
- **Decorator** — **caching decorator** (`design-rules.md`, *Section caching pattern*). Only approved events are cacheable and every write routes through the decorator, so post-moderation invalidation is inline. The public CORS API (`/api/events/events`) is the read path the cache absorbs; the moderation dashboard (`GetAllEventsForDashboardAsync`) stays direct-DB because it needs a fresh pending count the approved-only cache cannot answer. Split projections: `ApprovedEventView` (per-event dict keyed by id, pre-stitched with `Category.Slug/Name/IsSensitive` and `Venue.Name`), flat `EventCategoryView[]`, flat `EventVenueView[]`, and the `EventGuideSettingsView` singleton (pre-stitched with foreign `EventSettings.TimeZoneId`). In-memory filtering in C# handles the `(campId, venueId, categoryId, q)` browse params against the cached snapshot. Query text is trimmed before title/description matching, as on the repository read path. No `SaveChangesInterceptor` — every event_* write flows through `IEventManagement` by design (enforced by the universal `HUM0025` analyzer — only `EventRepository` references the Event DbSets), so the decorator handles invalidation inline after each delegated write. If a mutation or its subsequent refresh throws or is cancelled, every projection is marked cold; the next cached read must re-warm them together before serving data. The original exception propagates, and successful writes retain their existing targeted refreshes. Cached reads, complete warmups, targeted refreshes and cache-affecting writes share the existing load lock, so an older population cannot restore a withdrawn/resubmitted event or expose a partially rebuilt projection. Cold refreshes load all four projections while retaining that lock rather than re-entering it. Waiting observes caller cancellation; failed loads release the lock and leave the projections cold. Direct database reads and writes that do not affect cached projections remain independent. The decorator also implements Settings' `IEventSettingsChangeListener`, so an event-settings save marks the `EventGuideSettingsView` projection stale and the next read reloads it. Startup, forced refreshes and stale reads serialize settings publication, rechecking the stale flag after acquiring the settings lock; an older load cannot overwrite a later refresh, and changes during a load remain stale (peterdrier/Humans#1627). Warmed eagerly at startup (`CachingEventService` registers itself as the `IHostedService` and runs `WarmAllAsync`); warmup failures are logged and swallowed (lazy population on miss still works).
- **Cross-domain navs** — none. `Event.CampId`, `Event.SubmitterUserId`, `EventModerationAction.ActorUserId`, `EventFavourite.UserId`, `EventPreference.UserId`, and `EventGuideSettings.EventSettingsId` are bare FK columns — no navigation properties, no DB-level FK constraints, no cross-section `.Include()` chains. Camp / User / burn-settings data is fetched via supplier services (`ICampService`, `IUserService`, `ISettingsService`). `TimeZoneId` is cached at warm time on `EventGuideSettingsView`; an event-settings save reaches this section through `IEventSettingsChangeListener`, which marks that projection stale so the next read reloads it. (peterdrier/Humans#1627).
- **Cross-section calls** — `ICampService.GetCampsForEventAsync`, `IUserService.GetUserInfoAsync`, `ISettingsService.GetEventSettingsByIdAsync`, `IEmailService` (in `EventService` — submission confirmation and moderation-outcome emails). `EventService` implements `Humans.Calendar.Contracts.ICalendarFeedContributor` to supply a user's favourited approved events to Calendar's personal iCal feed fanout (so `Humans.Events` references `Humans.Calendar`).
- **Architecture tests/analyzer** — `tests/Humans.Events.Tests/EventsArchitectureTests.cs` verifies shared cache registration, merge routing and filter lifetime. Cache behavior tests exercise refresh and erasure. The universal `HUM0025` analyzer enforces that only `EventRepository` touches the Event Guide DbSets.
- **Favourite-button model.** `FavouriteButtonModel` stays internal under `Models/`, shared only by Browse, Schedule and the Events card through `_FavouriteButton`. Its fields, localized labels, antiforgery markup, data attributes and JavaScript toggle/remove behavior are unchanged.
- **Public contract.** `IEventService` retains `GetApprovedEventsAsync` for Scanner, `GetApprovedEventByIdAsync` for the public Search row component, and `SearchAsync` for Search. `ApprovedEventView` and `EventSearchHit` remain public. Guide-settings and favourite-id reads belong to existing internal `IEventManagement`, with `EventGuideSettingsView` internal under `Services/Dtos`. Both interfaces resolve the same `CachingEventService` singleton. The internal `EventsCardViewComponent` uses management and is invoked by type through `IUserPart` and `ICampPart`; its feature, identity and audience checks are unchanged. The public Search row keeps its existing tag-helper integration. Cache keys, invalidation, read ordering and cancellation are unchanged.

- Guide settings require explicitly posted submission dates, publication date and print limit; missing fields cannot replace dates with year one or reset the limit to 100. Explicit zero still means unlimited. The form displays each missing-field error.
- Guide settings save returns a refusal if the selected event edition disappears between lookup and write, warning without an exception and performing no write. The operator form keeps the selected-edition field error; dependency faults propagate instead of exposing their messages as validation errors. Successful saves refresh the settings cache.

- Global text search selects the highest-scoring matches before applying its result limit, with ordinal case-insensitive name and ID tie-breakers. Existing visibility and event-scope rules still apply; GUID queries retain direct lookup.

The internal `EventGuidePageBuilder` composes member browse and schedule pages using the existing occurrence-expansion and conflict helpers. `EventsController` retains authentication and query binding. Guide scoping, read order, camp enrichment, favourite targets, category/venue/day filters, timezone fallback, conflict flags and display ordering are unchanged. Authoring submissions and moderator print/export retain their separate workflows. No public contract or DI registration is added.

`EventService` owns submission/resubmission, submitter/moderator withdrawal, admin editing, moderation and bulk import, with their shared window/recurrence/edit validation and lifecycle email helper. Read projections, template assembly and guide configuration retain their owners. Domain transitions, category/venue checks, moderation records, bulk-email opt-out, preferred-language fallback, detached post-commit email delivery and cancellation are unchanged.
