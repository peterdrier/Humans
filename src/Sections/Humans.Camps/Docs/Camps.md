<!-- freshness:triggers
  src/Sections/Humans.Camps/**
  src/Sections/Humans.Camps.Contracts/**
-->
<!-- freshness:flag-on-change
  Camp/Season lifecycle, lead/membership authorization, public-year settings, and notification triggers — review when Camp services/entities/controllers/auth handlers change.
-->

# Camps — Section Invariants

Themed community camps (Barrios) with per-year season registrations, leads, images, and renaming history.

The Barrios shortcut on Operations opens the same overview as the sidebar under `CampsPolicies.Read`.

`CampInfo.Active` directly selects the maximum season year, regardless of status, retaining the first source season on ties. Lead-season lookup for a year directly selects the minimum matching season ID; both selectors return null when no season matches.

Bulk cache warmups publish through the shared mutation guard. A refresh, deletion, eviction or clear overlapping the load discards the partial attempt and reloads the full snapshot and derived indexes before a read can treat the cache as warmed.

## Concepts

- A **Camp** (also called "Barrio") is a themed community camp. Each camp has a unique URL slug, one or more leads, and optional images.
- Newly registered camps keep their submitted display name and receive a non-empty URL slug. Names with no ASCII letters/digits use `camp` as the base; collisions append numeric suffixes, shortening the base as needed to fit the 256-character slug column without a trailing separator. Existing camp slugs are unchanged.
- A **Camp Season** is a per-year registration for a camp, containing the year-specific name, description, community info, and placement details.
- A **Camp Lead** is a human responsible for managing a camp. Lead authorization flows **solely** through a `CampRoleAssignment` against the `CampRoleDefinition` whose `SpecialRole = CampSpecialRole.Lead` (exposed on the read model as `CampSeasonInfo.LeadUserIds` and checked via `CampInfo.IsLead`). There is no `CampLead` entity — the legacy entity and its `camp_leads` table were dropped in issue nobodies-collective/Humans#774.
- A **Workshop Lead** is a human authorized to submit camp events on behalf of their camp via `EventsController` (`/Events/Barrio/{slug}/*`), without inheriting general camp-management authority. Authority flows through a `CampRoleAssignment` against the `CampRoleDefinition` whose `SpecialRole = CampSpecialRole.Workshop`. Camp Leads automatically have Workshop authority because the event-management check is the OR of {Lead, Workshop} — no separate inheritance link.
- A **Camp Member** is a human's post-hoc, per-season affiliation with a camp. The app does **not** admit humans to a camp — each camp runs its own process. A CampMember row exists so the app knows who belongs to which camp for per-camp roles (e.g. LNT lead), Early Entry allocations, and notifications. Status: Pending → Active → Removed. `Removed` is a soft-delete tombstone so re-requesting creates a new row.
- All member-facing Camps copy and guard refusals localize via `CampsResource`; CampsAdmin pages are operator-exempt.
- Registration and season-renewal guards return resource keys for reserved names, closed seasons, existing seasons and missing prior seasons. Failed guards create no camp or season and write no audit entry.
- Registration and editing validate required name, contact email, descriptions and languages on the server, plus email syntax and stored bounds for name, contact details, descriptions, languages and optional kids/performance text. Expected Humans must be at least one on registration and edit; omitted, zero and negative counts are refused server-side. Registration and edit require an explicit Swiss-camp flag and nonnegative Times at Nowhere count; false and zero remain valid. Edits also require historical-name privacy; registration does not expose it. Invalid forms log a Warning and redisplay with validation messages before any write. The existing browser short-description limit remains stricter than its stored bound.
- A **Camp Role Definition** is a CampsAdmin-managed catalogue row describing a per-camp role with a slot count, compliance threshold (`MinimumRequired`), and sort order. `MinimumRequired = 0` means the role is optional and not tracked in the compliance report; `MinimumRequired ≥ 1` means the compliance report tracks it with that threshold. The catalogue ships empty — CampsAdmin creates every definition. Soft-deleted via `DeactivatedAt` so historical assignments survive removal from the active catalogue.
- Member-management and detail role panels render the existing service rows directly. Presentation sorts definitions by priority then name and assignees by assignment time; non-members still see only filled Camp Lead rows.
- A **Camp Role Assignment** is a per-season binding of a `CampMember` to a `CampRoleDefinition`. "Camp Lead" and "Workshop Lead" **are** `CampRoleDefinition` rows (special, `SpecialRole != None`); lead authority is resolved entirely from `CampRoleAssignment`.
- **Camp registration** opens and closes per Settings event (`camp_event_settings`). `CampSettingsInfo.Events` lists every non-deleted Settings event with its registration state, `OpenEvents` the open ones, and `ActiveEventSettingsId` Settings' active event (resolved live). `PublicYear` and `OpenSeasons` are the year view kept for sections not yet keyed by event: the active event's year (else the clock year) and the open events' years. **Camp Settings** no longer determines registration.
- Registration reads retain each event's gate opening date and leave ordering to callers. Settings/admin/profile rendering orders events by descending gate date; registration GET and POST explicitly select the open event with the latest gate opening. Role/compliance defaults still prefer the active event, then the latest gate opening.
- Member-role projections carry each active role's name and sort priority without presentation ordering, including through `CampUserInfo.Resolve` and the cache. Users' profile-summary builder orders popover badges by priority then name (ordinal, case-insensitive); duplicate role names remain separate entries.
- Failed or cancelled cache warmups discard partial camp publications through `TrackedCache`. Recovery reloads a complete current snapshot; a camp absent from that snapshot cannot survive from an aborted attempt.

## Data Model

### Camp

Core entity: contact info, slug, flags.

**Table:** `camps`

### CampSeason

Per-event season data (name, blurbs, community info, placement), retaining `Year` for year-based consumers. `EeSlotCount` (int, default 0) tracks the Early Entry slot cap for the season; managed by CampsAdmin. `EventSettingsId` (Guid?, bare id of Settings' `settings_events` row) is stamped from the explicitly selected event on creation. Season reads key on that stored id: one season per camp per event (unique `(CampId, EventSettingsId)`), and a year can hold several events. `GetCampsForEventAsync` returns only camps carrying that single season; directory, admin summary, export, season details and request meters consume that projection directly. Unassigned legacy seasons retain null in `CampSeasonInfo` and are excluded from event-specific membership, duplicate-season checks and name-lock updates. They remain available to historical and GDPR reads. New camps register for the selected open event.

**Table:** `camp_seasons`

### CampEventSettings

Camps' own row per Settings event, keyed by that event's id: `RegistrationOpen`, and `RegistrationInfo`, the Markdown shown at the top of the Register page while that event takes registrations. No row means registration is closed and no info.

**Table:** `camp_event_settings`

Free Camping has optional per-event guide text, a map URL and a Free Water Project URL. An unset link stays unset even when a previous event had one.

### CampingPlan

One optional answer per human and event in `camping_plans`. Free camping and declining to answer need no camp. A named declaration links to the exact `CampMember` row so a later request cannot inherit permission to share.

The [camping plans specification](features/free-camping.md) defines who may see the answer. Account merges keep the survivor's answer on a conflict. An answer transferred to the survivor becomes private. Erasure removes every answer, even for someone who has never declared a named camp.

### CampImage

Image metadata; files are stored on disk via the shared `IFileStorage` abstraction (key `uploads/camps/{campId}/{guid}{.ext}`, served as static files at `/uploads/camps/...`). Display order is tracked per camp.

Uploaded display names are stored as a basename only and must fit the 256-character `CampImage.FileName` column; invalid names fail before a file or row is written. If an image metadata save fails, the new file is removed only after a fresh repository lookup confirms no image row exists. Committed files are preserved; verification/cleanup failures are logged as errors and the original save failure propagates.

**Table:** `camp_images`

### CampHistoricalName

Name history for tracking renames.

**Table:** `camp_historical_names`

### CampSettings

Singleton settings; registration uses `CampEventSettings`. Per-season name-lock fields `NameLockDate` and `NameLockedAt`
live on `CampSeason`. The legacy `OpenSeasons`, `PublicYear` and `EeStartDate` columns are dropped. The public year resolves
from `ISettingsService.GetActiveEventSettings().Year`, falling back to the clock's current
year when no event is active; the EE start date resolves from
`EventSettings.EarlyEntryStartOffset` (`GateOpeningDate.PlusDays(offset)`), both surfaced via
`CampSettingsInfo` (a DTO, not the entity). The old `PublicYear` and `EeStartDate` columns were
dropped in peterdrier/Humans#1761.

**Table:** `camp_settings`

### CampMember

Per-season, post-hoc human/camp affiliation. Status: Pending → Active → Removed (soft-delete tombstone). Partial unique index on `(CampSeasonId, UserId) WHERE Status <> 'Removed'` so removed rows retain audit history and allow re-requesting.

**Table:** `camp_members`

| Property | Type | Notes |
|----------|------|-------|
| Id | Guid | PK |
| CampSeasonId | Guid | FK → CampSeason |
| UserId | Guid | FK → User (scalar; no nav per *No cross-domain joins*) |
| Status | CampMemberStatus | Pending, Active, Removed |
| RequestedAt | Instant | When the request was created |
| ConfirmedAt | Instant? | Set on approve |
| ConfirmedByUserId | Guid? | Lead who approved (scalar) |
| RemovedAt | Instant? | Set on remove/withdraw/leave/reject |
| RemovedByUserId | Guid? | Actor who closed the row (scalar) |
| HasEarlyEntry | bool | Default false; cleared on Removed transition unless the holder had already entered the event (consumed grant — retained so the slot-cap count stays accurate) |

### CampRoleDefinition

CampsAdmin-managed catalogue of per-camp roles. Soft-deleted via `DeactivatedAt`; historical assignments survive deactivation. Owned by `CampRoleService` (separate from `CampService`).

**Table:** `camp_role_definitions`

| Property | Type | Notes |
|----------|------|-------|
| Id | Guid | PK |
| Name | string | Unique (case-insensitive) |
| Slug | string | Kebab-case identifier, unique case-insensitive, NOT NULL. Used in `/Camps/Admin/Roles/{slug}` URLs and as the per-role component of the derived Google Group key (`barrios-{year}-{slug}@{domain}`). |
| Description | string? | Markdown |
| SlotCount | int | Default 1; soft cap enforced in service, not in DB |
| MinimumRequired | int | Default 1; cross-field validation enforces `0 ≤ MinimumRequired ≤ SlotCount` |
| SortOrder | int | Display order on Camp Edit roles panel |
| DeactivatedAt | Instant? | Null = active; non-null hides from new-assignment UI |
| SpecialRole | CampSpecialRole | Default `None`. Marker for special, system-managed role definitions (`Lead`, `Workshop`) seeded by the CampsAdmin "Seed system roles" action (issue nobodies-collective/Humans#753). `CampRoleService` rejects rename / slug change / sort-order change / min-required change / deactivation when `SpecialRole != None`; only `SlotCount` and `Description` are admin-mutable. Stored as string via `HasConversion<string>()`, no DB default — the `'None'` default that backfilled the AddColumn migration was dropped in issue nobodies-collective/Humans#787 because it shadowed the CLR default and produced a startup sentinel warning. |
| CreatedAt | Instant | |
| UpdatedAt | Instant | |

Aggregate-local nav: `CampRoleDefinition.Assignments` (back-ref).

### CampRoleAssignment

Per-season binding of a `CampMember` to a `CampRoleDefinition`.

**Table:** `camp_role_assignments`

| Property | Type | Notes |
|----------|------|-------|
| Id | Guid | PK |
| CampSeasonId | Guid | FK → CampSeason (`OnDelete(Cascade)`) |
| CampRoleDefinitionId | Guid | FK → CampRoleDefinition (`OnDelete(Restrict)` — deactivate, don't delete) |
| CampMemberId | Guid | FK → CampMember (`OnDelete(Cascade)` — hard-delete cascades; soft-delete cleared in service) |
| AssignedAt | Instant | |
| AssignedByUserId | Guid | Scalar; no nav per design-rules.md, *No cross-domain joins* |

**Unique index:** `(CampSeasonId, CampRoleDefinitionId, CampMemberId)` — a human cannot hold the same role twice in the same season.

Aggregate-local navs: `CampRoleAssignment.CampSeason`, `CampRoleAssignment.Definition`, `CampRoleAssignment.CampMember` (all within the Camps section).

### Camp enums

`CampSpecialRole` belongs to the internal domain; the public contracts do not expose it. Its stored strings and role-seeding behavior remain unchanged.

| Enum | Values |
|------|--------|
| CampSeasonStatus | Pending, Active, Full, Rejected, Withdrawn |
| CampMemberStatus | Pending, Active, Removed |
| CampSpecialRole (internal domain) | None = 0, Lead = 1, Workshop = 2 |
| CampVibe | Adult, ChillOut, ElectronicMusic, Games, Queer, Sober, Lecture, LiveMusic, Wellness, Workshop |
| CampNameSource | Manual, NameChange |
| YesNoMaybe | Yes, No, Maybe |
| KidsVisitingPolicy | Yes, DaytimeOnly, No |
| PerformanceSpaceStatus | Yes, No, WorkingOnIt |
| AdultPlayspacePolicy | Yes, No, NightOnly |
| SpaceSize | Sqm150, Sqm300, Sqm450, Sqm600, Sqm800, Sqm1000, Sqm1200, Sqm1500, Sqm1800, Sqm2200, Sqm2800 |
| SoundZone | Blue, Green, Yellow, Orange, Red, Surprise |
| ElectricalGrid | Yellow, Red, Norg, OwnSupply, Unknown |

All stored as strings via `HasConversion<string>()`. `Vibes` stored as jsonb array.

Registration and edit forms require all eight enum select fields to be posted before any camp write. Missing choices cannot reset saved community or placement settings. Explicit zero-valued choices and blank SoundZone, SpaceRequirement or ElectricalGrid selections remain valid.

## Routing

Four controllers serve this section. The MVC URL surface is dual-routed under `/Camps/*` (English) and `/Barrios/*` (Spanish); the API surface is dual-routed under `/api/camps/*` and `/api/barrios/*`. The dual-route alias is governed by an invariant below — no other section may add aliases.

| Route | Controller | Purpose |
|-------|------------|---------|
| `/Camps` | `CampController` | Public directory |
| MCP `camps` | `Mcp/CampsTool.cs` | Any signed-in member: the camps whose season for a year (default the public year) is public, as the directory shows them, with no contact email or phone |
| `/Camps/{slug}` | `CampController` | Camp detail (current season, leads, images, history; signed-in users also see the Events-owned hosted-events card) |
| `/Camps/{slug}/Season/{eventSettingsId}` | `CampController` | Detail of the camp's season for that event |
| `/Camps/{slug}/Contact` | `CampController` | Facilitated message to camp leads |
| `/Camps/{slug}/Edit` | `CampController` | Lead-only edit of season copy / images / leads (links through to Members for role/membership management) |
| `/Camps/{slug}/Edit/Members` | `CampController.Members` | Lead-only members + roles management (pending requests, active members, role assignments) |
| `/Camps/Register` | `CampController` | New camp registration |
| `/Camps/{slug}/OptIn/{eventSettingsId}`, `.../Withdraw/{seasonId}`, `.../MarkFull/{seasonId}` | `CampController` | Per-season participation toggles (reactivation is CampsAdmin-only, under `/Camps/Admin`) |
| `/Camps/{slug}/Members/*` | `CampController` | Member request/approve/reject/remove/leave |
| `/Camps/{slug}/Roles/*` | `CampController` | Per-camp role assignment/unassignment |
| `/Camps/{slug}/Images/*` | `CampController` | Image upload/delete/reorder |
| `/Camps/{slug}/HistoricalNames/*` | `CampController` | Historical-name add/remove |
| `/Camps/Admin` | `CampAdminController` | Directory + name-lock dates (`CampsPolicies.Read`: CampsAdmin, Board, Admin; writes need `CampsPolicies.Manage`); open-season management lives at `/Settings#barrios` (peterdrier/Humans#1634) |
| `/Camps/Admin/Roles/*` | `CampAdminController` | `CampRoleDefinition` CRUD |
| `/Camps/Admin/Roles/{slug}` | `CampAdminController.RolesDrillDown` | Cross-camp roster for one role definition (issue nobodies-collective/Humans#740): per-camp-season assignees with name + Google email and a `mailto:` to the derived group email; event picker (active event by default). `CampsPolicies.Read` (CampsAdmin, Board, Admin). |
| `/Camps/Admin/Compliance` | `CampComplianceController` | Read-only role-staffing matrix: rows = active barrios (Active/Full) for the chosen event (active event by default), columns = active role definitions, cells = assignee avatars + a dashed placeholder per unfilled required slot. Gated by `CampsPolicies.Compliance` (CampsAdmin/Board/Admin **or** any team/sub-team coordinator), broader than the CampsAdmin-only management surface. |
| `/Camps/Admin/Export` | `CampAdminController` | CSV export |
| `/Camps/Admin/{Approve,Reject,OpenSeason,RegistrationInfo,CloseSeason,SetNameLockDate,Reactivate,Delete}/...` | `CampAdminController` | Season lifecycle actions (`OpenSeason`/`RegistrationInfo`/`CloseSeason` are posted to from `/Settings#barrios` and redirect back to that tab; the rest stay `/Camps/Admin`-only and redirect to `/Camps/Admin`) |
| `/api/camps/{year}` | `CampApiController` | Year directory JSON |
| `/api/camps/{year}/placement` | `CampApiController` | Placement-data JSON |
| `/Camps/{slug}/Members/{campMemberId}/EarlyEntry` | `CampController` | Grant / revoke EE on a camp member |
| `/Camps/Admin/SetCampSeasonEeSlotCount/{seasonId}` | `CampAdminController` | Set a season's EE slot cap |
| `/Camps/Admin/SeedSystemRoles` | `CampAdminController` | POST; idempotent seeding of missing `CampSpecialRole` definitions (button renders only while one is missing) |

Admin pages live under `/Camps/Admin/*` — never `/Admin/Camps/*` (per `docs/architecture/design-rules.md` § "Admin is not a section": `/Admin/*` is a nav holder for actions whose services live in their owning sections).

## Actors & Roles

| Actor | Capabilities |
|-------|--------------|
| Anyone (including anonymous) | Browse the camps directory, view camp details and season details — for publicly visible (`Active`/`Full`) seasons only; other statuses 404 unless the viewer is a lead of that camp or CampsAdmin (nobodies-collective/Humans#993) |
| Any authenticated human | Register a new camp (which creates a new season in Pending status). Request to join a camp for its open season; withdraw their own pending request; leave their own active membership. |
| Camp lead | Edit their camp's details, manage season registrations, manage co-leads, upload/manage images, manage historical names. Approve / reject pending membership requests for their camp. Remove active members. Add an active member directly to their camp (lead-driven shortcut). Assign / unassign per-camp role assignments for their camp. Mark their camp's Active season Full — an informational label only, shown to visitors, that does not block join requests. |
| CampsAdmin, Admin | All camp lead capabilities on all camps. Approve/reject season registrations. Reactivate a Full or Withdrawn season. Set name lock dates. Open and close camp registration, and edit each event's Register page info, from the Barrios tab on `/Settings` (`/Settings#barrios`). View withdrawn seasons on the admin dashboard. Export camp data as CSV. Manage the role-definition catalogue (create, edit, deactivate, reactivate). View the role-staffing compliance matrix. |
| Board | Read the Barrios admin pages (registrations, roles, compliance matrix); change nothing and download no export (`CampsPolicies.Read`) |
| Team/sub-team coordinator | View the read-only role-staffing compliance matrix at `/Camps/Admin/Compliance` (via `CampsPolicies.Compliance`) — no camp-management authority. |
| Admin | Delete camps |

## Invariants

- Roster shift-count badges distinguish two, three, four and five-or-more signups with 25%, 50%, 75% and solid green backgrounds; their explicit text-color utilities retain readable labels.

- Camp management, event submission and coordinator-based compliance access resolve the cookie identity through `IUserService` before checking the surviving account's roles. Missing accounts and roles held only by a stale alias grant no membership-based access. Existing administrator and Board bypasses are unchanged.

- Section-owned resource keys use `Camps_` in all supported cultures. Reflection-resolved enum keys retain their names; shared `Camp_Plural` stays in `SharedResource`.

- Admin camp CSV downloads record `CampsExported` with the resolved authenticated actor, public year and emitted data-row count, including empty/repeated downloads. Merged sessions use the surviving account ID; missing accounts return 401 before export data is read. Camps without a season produce no row and are not counted; existing contact/lead columns and CampsAdmin/Admin access are preserved.

Admin season opening, name-lock-date changes and EE slot-cap updates require their numeric form fields and reject missing or malformed numbers with HTTP 400 before mutation. An explicitly submitted zero remains a valid EE cap.

- Existing browser mutation audits in `CampService` record the authenticated actor, including nested season and name changes during an edit. Dev-persona season opt-in runs before sign-in and explicitly retains job attribution.

- Each camp has a unique slug used for URL routing.
- Admin season approval/rejection returns an expected refusal for a missing or non-Pending season, without changing review fields or auditing a transition. Reactivation likewise refuses missing seasons or statuses other than Full/Withdrawn; deletion refuses a missing camp, rolling back polygon cleanup if the camp disappears during deletion. These lifecycle methods return internal admin mutation results; dependency failures propagate rather than becoming refusal messages. Successful reviews retain their audits, closure notices and cache refreshes; the development-seeding approval contract still throws on refusal.
- Camp season status follows: Pending then Active, Full, Rejected, or Withdrawn. Only CampsAdmin can approve or reject a season. A camp lead or CampsAdmin can set an Active season's status to Full (`CampService.MarkSeasonFullAsync` → `CampSeason.MarkFull`, both guarded to accept only Active seasons); only CampsAdmin can reactivate a Full (or Withdrawn) season back to Active/Pending. Pending, Rejected, Withdrawn and already-Full seasons return a localized refusal without changing timestamps or writing a status audit; the camp scope is checked first.
- **`Full` is informational only — it does not gate join requests.** It tells visitors the camp currently looks full; `RequestCampMembershipAsync` still matches `Active` **or** `Full` for the active event, because Humans doesn't yet know everyone who is actually in the camp (Peter, 2026-08-20). Don't reintroduce a block here — that reading of the issue was explicitly overridden.
- Only camp leads or CampsAdmin can edit a camp.
- Registration and season editing share one mapping of `CampSeasonData` details, copying the vibes collection. Season identity, name, review state and timestamps stay with their lifecycle paths.
- Registration, opt-in, scoped season/name/image changes and managed membership mutations return internal refusal results. Guard refusals precede the writes and audit entries they protect; failure invalidation still refreshes partially committed updates. Unexpected dependency exceptions propagate; camp updates never wrap diagnostic messages in member feedback.
- **Lead-facing mutations are camp-scoped.** Ids arriving from a form (seasonId, imageId, nameId) are proven to belong to the slug-resolved camp by Camps-owned workflows behind `CampService` (`UpdateSeasonAsync`, `WithdrawSeasonAsync`, `ChangeSeasonNameAsync`, `DeleteImageAsync`, `RemoveHistoricalNameAsync`, `MarkSeasonFullAsync` all take a `scopedCampId` and return a refusal on mismatch) — a lead of camp A cannot mutate camp B by crafting an id.
- `CampService` owns post-commit delivery: approval and rejection share one decision-notice pipeline, with their own source/title and an approval-only camp link; season closure retains its grouped-recipient flow. Both paths own recipient-language fallback and isolated delivery failures. `CampService` keeps membership transitions and audit ordering; notices still finish independently of request cancellation. Notice delivery carries the live recipient ID from the same lookup as the saved language; merged aliases cannot strand new inbox rows on archived accounts. Grouped recipients are deduplicated by that live ID.
- Unexpected post-delete file cleanup and camp-part loading failures log Error with the exception. Committed deletions remain successful. Camp-part descriptors are materialized per contributor before appending, so a failure during enumeration discards that contributor's whole batch while healthy contributors remain.
- `CampService` owns image upload validation, storage and metadata, scoped deletion and explicit reordering. Upload and deletion share the existing success/error-key result; uploaded metadata is read through the camp’s images, not returned as an unused entity payload.
- `CampService` owns camp, season and edit-model mapping, active-role enrichment and the complete by-slug, by-ID, by-year, edit-data, season and member-lookup reads. Bulk reads fetch role assignments once for the requested years; member data, role-name ordering, edit-season fallback and unknown versus loaded member counts are preserved. Full camp reads by slug, ID and year report active joined-member and Early Entry grant counts from loaded membership rows; the direct season lookup leaves those counts null because it does not load members.
- Image projections carry stored display positions without sorting. Directory cards and the public API select the lowest-position image as the cover; the detail controller and edit view order their galleries by that position.
- Member projections impose no display order. The controller orders member rows by request time before applying member-name ordering, preserving equal-name ties and detail-roster order. Filled role slots carry assignment time on the internal panel model; the controller orders them by that time before rendering.
- New camp images append after the highest remaining display position (zero for an empty gallery). Deletion leaves surviving positions intact, and later uploads preserve their relative order. Explicit reordering assigns the requested positions and audits the acting manager and requested image-id order against the camp after saving.
- Camp images are stored on disk via the shared `IFileStorage` abstraction (key prefix `uploads/camps/{campId}/`); metadata and display order are tracked per camp. The upload route permits 11 MB for one 10 MB image plus multipart overhead; the service enforces the image cap.
- Whole-camp deletion calls every `ICampDeletionListener` and deletes Camps metadata in one transaction; a listener throw rolls the delete back. Camp and image deletions then attempt their independently committed, best-effort audit before cleaning up image files. Cleanup also runs after audit failure or a lost deletion acknowledgement: it verifies that the image row (or whole camp, after its transaction exits) is absent before deleting files, using the pre-read paths when the save did not return them. Existing or unverifiable metadata retains files. Cleanup ignores caller cancellation and logs verification/storage failures without masking the deletion or audit result.
- Manually supplied historical names are trimmed and must contain 1–256 characters. Registration validates every supplied historical name before creating any camp rows; later additions return localized refusals without persisting invalid names. Manual additions and removals audit the acting manager and stored name after saving, with the historical-name id and related camp. Refused operations write no audit entry.
- **Name-lock + historical-name auto-log:** renaming a season through `UpdateCampAsync` (using the internal `ChangeSeasonNameAsync` helper) is rejected once the season's `NameLockDate` has passed (today ≥ `NameLockDate`). Before the lock date, a rename auto-records the *old* name as a `CampHistoricalName` with `Source = NameChange` and writes a `CampNameChanged` audit entry.
- The Register page shows the registration event's `RegistrationInfo`. Until the `camps.registration-info-from-city-planning` data migration (`/Debug/DataMigrations`) reports done, an event whose info was never set (null) falls back to the text City Planning stored for that year, while saving it blank stores an empty value that hides it and is never refilled; the migration's retirement PR removes the fallback. Saving the info audits `CampRegistrationInfoUpdated` against `CampEventSettings` when the text changes.
- Camp registration is open or closed per Settings event. Opening/closing it audits the acting admin and the event name against `CampEventSettings` (keyed by the event id); changing an event's name-lock date audits the event name against `CampSettings`. `CachingCampService` listens for Settings event saves (`IEventSettingsChangeListener`) and drops its settings snapshot, since open years derive from event years.
- The `camps.event-ids` copy and year-based ownership/registration fallbacks are retired: production reported `pending: 0, done: true` at `https://humans.nobodies.team/api/data-migrations` on 2026-11-05. Seasons use their stored event id, and registration uses only `camp_event_settings`. The legacy `camp_settings.OpenSeasons` column and its seed are dropped (`DropCampSettingsOpenSeasons`). No-op writes leave no audit; save and audit completion ignore caller cancellation once the write starts.
- Resource-based authorization per design-rules.md, *Authorization*: `CampAuthorizationHandler` + `CampOperationRequirement` gate all admin writes.
- Membership is **per-season**. One live (`Pending`/`Active`) row per `(CampSeasonId, UserId)` enforced by a partial unique index. `Removed` rows are kept for audit and do not block re-requests.
- The members page's roster and role assignments use its resolved edit season. Its role panel appears only for that season's `Active` or `Full` status; another public season cannot supply the panel.
- Links into edit/members pages and redirects after season-specific writes retain that season's event id, including membership, Early Entry and role removal. Redirects derive it from the loaded camp's season/member/assignment identity, not a posted display event id. Missing targets retain the canonical fallback; mutation authorization, scope and outcomes are unchanged.
- Edit-form redisplay metadata is scoped to the URL-authorized camp and its owned season, on validation errors and save refusals. Posted camp/event metadata cannot select another camp's images; an unowned season triggers no metadata read. Editable submitted values remain available for correction.
- Membership mutations (approve, reject, remove) are **scoped to the authorizing camp**. A lead or CampsAdmin operating on camp A cannot mutate a member row whose season belongs to camp B even if they know the row id.
- Membership state is **never rendered on anonymous or public views**. It is only shown to the human themselves and to leads/CampsAdmin of the camp.
- **A season outside `Active`/`Full` is non-public everywhere.** The directory, name search, and the JSON API already filter to public statuses (one deliberate exception: pasting a camp's GUID into search resolves that camp regardless of status — routing convenience for a caller who already holds the id, not authorization); `/Camps/{slug}` and `/Camps/{slug}/Season/{eventSettingsId}` enforce the same rule at the destination — a viewer without Manage on the camp gets a 404 (not a 403, so the slug leaks nothing). Leads and CampsAdmin keep access to their own non-public camp (nobodies-collective/Humans#993).
- The lead’s add-member-and-role shortcut validates the role and resolved user before writing. Membership creation or pending-member activation and the assignment share one repository save. A refusal or save failure leaves membership unchanged; member-added and role-assigned audits follow the successful save. Standalone member addition reuses the same membership preparation.
- A `CampRoleAssignment` requires the linked `CampMember` to have `Status = Active` for the same `CampSeasonId`. Service rejects with `MemberNotActive` or `MemberSeasonMismatch` otherwise.
- A human cannot hold the same role twice in the same season — enforced by unique index on `(CampSeasonId, CampRoleDefinitionId, CampMemberId)`. Only `IX_camp_role_assignments_unique` collisions become the already-assigned outcome; unrelated persistence failures propagate.
- Role-definition creation and editing share one internal input and editable-field mapping. Creation metadata, update timestamps, uniqueness checks and system-role restrictions remain specific to their write paths.
- Filled role slots carry assignment, member and user IDs only; the views resolve names through the Human component. Panel composition does not fetch member names or build a member-picker list; assignment uses Human Search.
- Camp-role slots have no per-slot identity — there is deliberately no `SlotIndex` column (rejected alternative from the original PR peterdrier/Humans#335 blueprint). Storage is the `(CampSeasonId, CampRoleDefinitionId, CampMemberId)` binding; slots are a display concern (the roles panel orders assignments and pads with empty rows up to `SlotCount`). When CampsAdmin lowers `SlotCount` below current assignments, the panel renders an over-capacity indicator (`CampRolesPanelData.OverCapacity`) instead of blocking or evicting — a lead must unassign to return to capacity.
- All role-assignment *identity* data is private (no anonymous render). The public Camp Details page does not expose role assignments. The directory's opt-in "Show lead positions" toggle (`/Camps`, issue nobodies-collective/Humans#821) is for CampsAdmin, Board and Admin only (`CampsPolicies.Read`; the controller drops the flag for anyone else) and renders per-camp role-coverage **counts only** (filled/slots per active definition via `GetDirectoryRoleSummariesAsync`) — never assignee identities — so no private data leaks to anonymous viewers.
- Self-service leave and request withdrawal refuse missing and another user’s memberships with the same error; failed guards leave membership status unchanged.
- Leave/Withdraw/Remove cascades clear role assignments in the same repository save as the soft-delete. Failed saves preserve both membership and roles; the role-removal and membership audits follow the successful save. Hard-delete of a `CampMember` row cascades through the FK directly.
- `RejectCampMemberAsync` does **not** cascade role assignments (`cascadeRoleAssignments: false`). Reject targets `Pending` members only; a `Pending` member has never been `Active` and therefore holds no `CampRoleAssignment` rows. Cascading on Reject would be a no-op and is intentionally omitted.
- Camp Lead authz flows **solely** through `CampRoleAssignment` against the Camp Lead role definition (`SpecialRole = Lead`), surfaced on the read model as `CampSeasonInfo.LeadUserIds` and checked via `CampInfo.IsLead(userId)` (the `CampAuthorizationHandler` resolves the active event's `CampInfo` and calls `IsLead`). There is no other lead source.
- Camp-event submission authz (`EventsController` at `/Events/Barrio/{slug}/*`) flows through `CampInfo.IsEventManager(userId)` — true when the user holds a `CampRoleAssignment` whose `CampRoleDefinition.SpecialRole` is `Lead` OR `Workshop` (i.e. the user is in `LeadUserIds` ∪ `WorkshopLeadUserIds`; CampsAdmin / Admin retain blanket authority). Camp Leads automatically satisfy the check; Workshop Leads do not gain general camp-management authority. Moderation of submitted events remains global EventsAdmin / Admin.
- The `/Camps ↔ /Barrios` and `/api/camps ↔ /api/barrios` dual-route aliases are the **only sanctioned URL aliases in the codebase**. No other section may add URL aliases without explicit owner approval.
- Early Entry slot count is per-season (`CampSeason.EeSlotCount`, CampsAdmin-managed). Negative caps and missing seasons return internal admin refusal results without writes or audit; dependency failures propagate. Unchanged caps succeed without audit, and only successful calls refresh cached season data. The EE start date is global per event, resolved from Settings' `EventSettings.EarlyEntryStartOffset` (`GateOpeningDate.PlusDays(offset)`) — edited on `/Settings`, not stored in Camps.
- A `CampMember.HasEarlyEntry` grant requires `Status = Active`. Granting beyond `EeSlotCount` is rejected; lowering `EeSlotCount` below current grants is allowed (no auto-revoke; overflow flagged in UI). The grant/revoke POST requires an explicit valid decision after camp-management authorization; missing or malformed input never defaults to revocation.
- Member-removal transitions (Remove / Leave / Withdraw / Reject) clear `HasEarlyEntry` in the same `SaveChangesAsync` as the status flip — **except** when the removed member has already entered the event (gate check-in detected via Tickets' `ITicketService.GetParticipationsAsync`). In that case `HasEarlyEntry` is retained on the `Removed` row so the slot-cap count (`GetGrantedCountForSeasonAsync`, which no longer filters by `Status = Active`) still includes the consumed slot, preventing remove-and-regrant from yielding extra early entries.
- EE state is **never** rendered on anonymous or public views — only on `/Camps/Admin` and `/Camps/{slug}/Edit/Members` for CampsAdmin/leads.
- Granting/revoking EE reuses the general camp-management gate (`ResolveCampManagementAsync` — camp lead of that camp, or CampsAdmin/Admin). There is **no** dedicated `CampOperation.SetEarlyEntry` resource operation; don't go looking for one.
- The camp detail page carries two read-only cards with **different sources**, both built in `CampController.PopulateDetailCardsAsync`. **Roles** projects `CampRoleAssignment` via `ICampRoleService.BuildPanelAsync` (`canManage: false`) — the same data as `/Edit/Members`, so the two pages can never disagree about role assignments. **Roster** is a separate `CampMember` projection off `season.ActiveMembers`. They can legitimately disagree — an Active member holding no role appears on the Roster and not in Roles — so don't treat either as a view of the other.
- Card visibility keys off `CanSeeFullCamp` (an Active member of the **displayed** season — not the open-season membership VM, which would wrongly hide the roster on Pending/closed seasons — or CampsAdmin/Admin). Anonymous viewers get neither card (`PopulateDetailCardsAsync` returns early with no signed-in user). A signed-in non-member gets the Roles card **retitled "Leads"** and filtered to the Lead role's filled assignees only (`_CampRolesCard.cshtml`), and no Roster. Full-camp viewers get every active role plus open slots, and the localized Roster card.

The admin summary projection supplies total reported members, joined members, granted early-entry passes and configured early-entry slots from its active-event summary rows. The table footer and early-entry card share these totals; reported membership remains distinct from members who joined in-app.

## Negative Access Rules

- `CampService` and `CampRoleService` read the caller themselves (`ICurrentUserContext`); no write takes an actor id. A camp's leads, or CampsAdmin/Admin, manage that camp (edits, seasons, names, images, members, roles, early entry). CampsAdmin or Admin run season review, open/close, registration settings and the role catalogue; only Admin deletes a camp. Any signed-in person may register a camp and request, withdraw or leave membership. Anyone else, including nobody and a system caller, gets `AccessDeniedException`. Seeding goes through `ICampSeeding` / `ICampRoleSeeding`, and `ReassignAsync` (account merge) keeps its actor argument.
- Regular humans **cannot** edit camps they do not lead.
- Camp leads **cannot** approve or reject season registrations — that requires CampsAdmin or Admin.
- CampsAdmin **cannot** delete camps. Only Admin can delete a camp.
- Anonymous visitors **cannot** register camps or edit any camp data.
- Anonymous visitors **cannot** see role assignments — the public Camp Details page does not render the roles section.
- Camp leads **cannot** manage the role-definition catalogue (create, edit, deactivate). Only CampsAdmin or Admin can.
- A camp lead **cannot** assign or unassign roles on a camp other than their own (controller verifies `assignment.CampSeasonId` is in the set of season IDs on the resolved `CampInfo` before delegating to the service).
- Anyone **cannot** assign a role to a human who is not an Active CampMember of the same season — service rejects with `MemberNotActive` / `MemberSeasonMismatch`.
- Camp leads **cannot** edit `EeSlotCount` (CampsAdmin/Admin only).
- Anyone **cannot** grant EE to a non-Active member (service rejects with `MemberNotActive`).
- Anyone **cannot** revoke EE from a member who has already entered the event (service rejects with `MemberAlreadyEntered`). Once the grant is consumed at the gate the slot remains allocated to prevent extra early entries from remove-and-regrant.

## Triggers

- When a camp is registered, its initial season is created with Pending status.
- Registering a camp persists the camp, its initial season, the creator as an **Active `CampMember`**, and the creator's Camp Lead `CampRoleAssignment` in one `ICampRepository.CreateCampAsync` call — the creator is a lead through the role system from the first save, with nothing to backfill. When the Camp Lead `CampRoleDefinition` has not been seeded, registration still succeeds with the creator as an Active member only and logs a warning pointing at the `/Camps/Admin` "Seed system roles" action; an unseeded catalogue never blocks camp registration.
- When an existing camp opts into a newly-opened season (`OptInToSeasonAsync`, `/Camps/{slug}/OptIn/{eventSettingsId}`), the new season copies the previous season's details and is **auto-approved to `Active`** when the camp has any prior `Active`/`Full`/`Withdrawn` season (`HasApprovedSeasonAsync`). A camp with only `Pending`/`Rejected` history instead gets `Pending` and requires CampsAdmin review.
- Season approval or rejection is performed by CampsAdmin. Both review paths refuse notes over the stored 2,000-character limit before changing the season, auditing or sending notices; the admin form enforces the same limit.
- Approving a membership request sends a `CampMembershipApproved` notification to the requester. Its link retains the approved season's event ID; legacy seasons without one use the generic camp page.
- Rejecting a membership request sends a `CampMembershipRejected` notification to the requester. Approval and rejection notices use the recipient’s supported saved language in all supported cultures, with English fallback for missing/unsupported languages or a failed language lookup.
- When a season is rejected or withdrawn, pending requesters receive a `CampMembershipSeasonClosed` notification without a link to the non-public season. Notices are grouped by the recipient’s supported saved language, with English fallback; a delivery failure in one language group does not prevent attempts for other groups. Their membership rows are **not** auto-mutated — the notification is the only side effect, so if the season is later reactivated the request is still live.
- Facilitated contact releases its rate-limit reservation only when email queueing fails. After queueing, an audit failure logs Critical with camp, sender and contact-sharing identifiers, preserves success and the reservation, and still attempts lead notifications; it cannot invite a duplicate send.
- Facilitated contact messages notify camp leads in each recipient’s supported saved language, across all supported cultures. Resolved live recipient IDs travel with their language and are deduplicated before grouping, so merged aliases receive one notice on the surviving account. Role-assignment notices also use the live ID returned by their language lookup. Missing/unsupported language or a failed lookup falls back to English; delivery failures in one language group do not prevent the others. Long titles fit the notification storage limit while preserving the full copy in the body.
- Contact forms, invalid-form redisplays and delivery share the canonical detail page's displayed season: the active event when present, otherwise its latest-season fallback. Names and lead notices come from that same season. Contact requires a live actor and the same non-public-season lead/admin gate as Details; unauthorized private targets return 404 before delivery.
- Membership approval/rejection, season rejection/withdrawal and role-assignment notifications finish independently of request cancellation after saving. Recipient and camp metadata reads are best effort too: failures are logged without failing the committed change. Reads and writes before persistence retain the caller’s cancellation token.
- Camp leads do **not** receive a per-request stored notification when humans request to join. Instead a `NotificationMeter` ("N humans want to join your camp") shows the live pending count; it updates immediately on approve/reject/withdraw and drops to zero when the season is closed.
- `CampService` owns registration settings, renewal, season review/status/detail/name transitions and EE slot-count configuration. Camp creation reuses its season factory and detail mapping.
- `CampService` owns membership request/decision/removal, add-member shortcuts and member Early Entry changes.
- When a CampMember is removed (Leave / Withdraw / Remove paths set `RemovedAt`), `ICampManagement` saves the soft-delete and role-assignment removal atomically through `ICampRepository.SaveMemberAsync`.
- Add-member and search-driven role-assignment shortcuts resolve the selected person through Users before creating membership: missing or terminal accounts are refused without membership, role or audit writes; merge aliases use the live survivor. Live accounts do not acquire a new admission-state restriction.
- Those shortcuts use the event displayed by the Members form, falling back to the active event when none is supplied, and require that exact season to be Active or Full. Other events are never substituted. Binding errors are rejected before writes; malformed event ids never use the fallback. Their redirects retain the selected event. Role assignment by existing member ID resolves that member's season within the authorized camp.
- When a lead uses the "add active member" shortcut at `/Camps/{slug}/Members/Add`, `ICampManagement.AddCampMemberToActiveSeasonAsync` creates `CampMember(Status=Active)` directly and writes a `CampMemberAddedByLead` audit entry.
- Assigning a per-camp role writes a `CampRoleAssigned` audit entry and sends a best-effort `CampRoleAssigned` notification to the assignee. The notice uses the assignee’s supported saved language across all supported cultures, with English fallback for missing/unsupported language or a failed lookup. Unexpected lookup and delivery failures are logged as errors. Unassign writes `CampRoleUnassigned` and does **not** notify.
- Role-definition create/edit refusals (duplicate names/slugs, reserved slug, protected system-role edits) log Warning with actor, role id where present and guard reason, without an exception, and retain form feedback. An unexpected edit result logs Error with its exception and uses the existing generic failure feedback.
- Definition CRUD (`CampRoleDefinitionCreated` / `Updated` / `Deactivated` / `Reactivated`) writes audit entries; ordering is `repo.Add` then `SaveChangesAsync` then `auditLog.LogAsync`.
- When an account merge accepts, `ICampManagement.ReassignAsync` folds the source's whole camp footprint onto the target: each source `CampMember` is re-pointed to the target (its `CampRoleAssignment` rows ride along on the unchanged `CampMemberId`); when the target already holds a live (`Pending`/`Active`) membership for the same season, the source member's roles are folded onto the target's member (target wins on `IX_camp_role_assignments_unique` collision, `HasEarlyEntry` is OR-ed in) and the now-empty source member is dropped. `Removed` source members always re-point. Camp Lead is a `CampRoleAssignment`, so leads move too. Role folding is saved before deleting duplicate memberships to avoid cascading away moved roles; both save stages share one transaction, so failed member deletion rolls back the fold. Called by the account-merge fan-out in `AccountMergeService.MergeAsync` (Users section) via `IUserMerge`.
- GDPR export resolves archived account IDs to the survivor before reading moved rows. It includes role assignments plus every membership across all years and statuses, including request/confirmation/removal dates and actors, camp/season affiliation and Early Entry state. Both collection slices remain present as empty lists when absent; erasure deletes both memberships and their role assignments.
- Camp membership merges preserve original membership and assignment timestamps; the repository receives only source/target IDs and cancellation. The shared merge callback retains its actor/time contract, with the merge audit owned by Users.
- Membership merge and GDPR erasure evict pending-request badges for the current lead directory, captured before the write, plus the changed users. Deleting a pending request or folding duplicate requests cannot leave other leads displaying the pre-write count. Existing roster invalidation also remains in place.
- The members page receives grant capacity from the internal edit-data read using the same grant count as mutation validation, including consumed grants on Removed rows. Active-member EE totals remain display counts; they do not decide whether another grant fits. Revocation controls remain available for existing grants; the service revalidates every write.
- Granting / revoking EE writes `CampEarlyEntryGranted` / `CampEarlyEntryRevoked` audit entries. Idempotent set writes no audit row.
- Changing `EeSlotCount` writes `CampSeasonEeSlotCountChanged`. The EE start date is edited on `/Settings` (Settings' own audit trail); `CampSettingsEeStartDateChanged` is not written, and its enum member stays so existing history still reads (nobodies-collective/Humans#1633).

## Cross-Section Dependencies

- **Audit actions:** declared on `CampsAuditActions` (`src/Sections/Humans.Camps/CampsAuditActions.cs`), one `AuditActionDefinition` each, written through `IAuditLogService`: `CampCreated`, `CampUpdated`, `CampDeleted`, `CampSeasonCreated`, `CampSeasonApproved`, `CampSeasonRejected`, `CampSeasonWithdrawn`, `CampSeasonStatusChanged`, `CampNameChanged`, `CampImageUploaded`, `CampImageDeleted`, `CampImagesReordered`, `CampHistoricalNameAdded`, `CampHistoricalNameRemoved`, `CampMemberRequested`, `CampMemberApproved`, `CampMemberRejected`, `CampMemberWithdrawn`, `CampMemberLeft`, `CampMemberRemoved`, `CampMemberAddedByLead`, `CampRoleDefinitionCreated`, `CampRoleDefinitionUpdated`, `CampRoleDefinitionDeactivated`, `CampRoleDefinitionReactivated`, `CampRoleAssigned`, `CampRoleUnassigned`, `CampEarlyEntryGranted`, `CampEarlyEntryRevoked`, `CampSeasonEeSlotCountChanged`, `CampRegistrationOpened`, `CampRegistrationClosed`, `CampRegistrationInfoUpdated`, `CampNameLockDateChanged`, `CampsExported`.
- **Search (contributor):** Camps' `Section` is an `ISearchContributor` — the `Camp` category (`Camps_Search_Category`, weight 20) maps `ICampService.SearchAsync(query, int.MaxValue)` to `SearchHit`s. `/Search` renders every hit through this section's own public `<vc:camps-search-result key>`, which resolves the active event's season name and the slug it links to itself off `ICampService.GetCampByIdAsync`. Search passes the camp id and no display fields (nobodies-collective/Humans#1062); `CampSearchHit` is `(CampId, Name, Score)`, carrying the section's own `Score`. Camps does not depend on Search.
- **Users (profile part):** `MyCampsViewComponent` is Camps' `IUserPart` on `UserPartSlots.Profile`; it renders only in the `Self` view mode, from the target user id the host passes, never from the viewer's claims.
- **Season navigation:** My Camps membership links, compliance and role drill-down links, and Edit/Members breadcrumbs and Cancel links retain the displayed Settings event ID through `SeasonDetails`. Legacy edit seasons without an event ID retain the generic camp-details link.
- **Users/Identity:** `IUserService.GetUserInfosAsync` — lead and assignee display names (stitched in memory; `CampRoleAssignment.AssignedByUserId` is scalar-only).
- **Tickets:** `ITicketService.GetParticipationsAsync` (project reference to `Humans.Tickets.Contracts`) — whether a member has already entered the event (a participation for the season's event with status `Attended`), which keeps a consumed Early Entry slot on removal.
- **Admin:** Camp settings management is restricted to CampsAdmin and Admin (resource-based auth handler).
- **City Planning:** CampSeason is the anchor for `city_camp_polygons`; City Planning reads camp data via `ICampService`, writes its own tables only, and listens for camp deletion through `ICampDeletionListener`. Its placement box on the camp page arrives through `ICampPart`; Camps names no City Planning type except the temporary registration-info fallback.
- **Containers:** `Camp` is read by the Containers section via FK (`Container.CampId → camps.Id`) and via the cross-section read surface `ICampService` (`GetCampsForYearAsync`, `GetCampBySlugAsync`, etc.) for display; lead checks are answered in-memory off the returned `CampInfo` (`CampInfo.IsLead`). Containers are year-agnostic and have no `CampSeasonId`. Camps does not depend on Containers — this is a downstream dependency only.
- **Events:** the camp detail view renders `<vc:camp-parts camp-id>` (this section's own `CampPartsViewComponent`, `Humans.Camps.Contracts.ICampPart` seam, nobodies-collective/Humans#1815), which fans out over every active section's `ICampPart` contributor and invokes each declared component `Type` by `CampPartArgs(CampId)`. Events contributes its `EventsCardViewComponent` (reads `IEventService`) to list the camp's approved events with per-row favourite toggles — auth-gated at the call site, auto-hides when empty or when the Events feature is off. Web-layer view composition only; Camps services do not depend on Events, and this section references no contributor.
- **Camps internal — `CampRoleService` ↔ `CampService`:** `CampRoleService` calls the narrow camp-side port `ICampRoleCampAccess` (settings, member-status lookup, compliance season list) for camp/season lookup and active-membership verification, while `CampService` persists membership-removal role cascades directly in its atomic membership save. It does not inject `ICampManagement` and never touches the cache: `ICampRoleService` resolves to `CachingCampService`, which drops the `CampInfo` projection after each role write that changed a row. Both services live within the Camps section.
- **Audit Log:** `IAuditLogService` — definition CRUD, role assign/unassign, `CampMemberAddedByLead`, historical-name add/remove and image-reorder actions.
- **Notifications:** `INotificationEmitter` — `CampRoleAssigned` (best-effort, caught in `CampRoleService`); membership approve/reject and season-closed from `CampService`; contact from `CampContactService`. Its sources are declared in `CampsNotificationSources` (`src/Sections/Humans.Camps/CampsNotificationSources.cs`), one `NotificationSourceDefinition` each: `FacilitatedMessageReceived` (informational, to camp leads: facilitated message sent); `CampMembershipApproved` (informational, to the user: camp membership request approved); `CampMembershipRejected` (informational, to the user: camp membership request rejected); `CampMembershipSeasonClosed` (informational, to the user: camp season closed for new members); `CampRoleAssigned` (informational, to the user: camp role assigned). `CampsNotificationMeters` (`INotificationMeterContributor`) pushes each lead's pending-request meter from the in-RAM `CampInfo` projection.
- **Google:** `CampRoleService` implements `IGoogleGroupMembershipSource` (issue nobodies-collective/Humans#740) — the single contract Camps exposes to the Google sync orchestrator. For every active `CampRoleDefinition` with a non-empty `Slug` × every in-scope season year (`CampSettingsInfo.PublicYear` ∪ `OpenSeasons`), `GetExpectedAsync` claims a Google Group keyed `barrios-{year}-{slug}@{GoogleWorkspaceOptions.Domain}` whose expected members are the assignees from `camp_role_assignments` (filtered to `CampMember.Status = Active`). **Barrio-lead fallback (issue nobodies-collective/Humans#859):** for **non-Lead** role definitions, any camp that has a Lead for that `(camp, year)` but no direct assignee for this role contributes its Lead(s) as stand-in members of the role's group — so an unfilled role's group still reaches the camp's barrio lead(s) rather than nobody. The Lead role's own group is never augmented this way. Definitions with empty `Slug` do not get a group and are not claimed — admins set the slug via the role-edit form when they want a group. Reconciliation is **pull-only**: the orchestrator (`GoogleGroupSyncService.ReconcileAllAsync`) enumerates membership sources on its own schedule; Camps does not push, does not call `IGoogleGroupSync.RequestSyncAsync`, and does not depend on `IGoogleGroupProvisioningClient`. Provisioning of missing groups happens inside `GoogleGroupSyncService.ReconcileClaimAsync` when a claim references a group that returns HTTP 404 from Cloud Identity — best-effort, per claim. No new email column is stored — the key is recomputed on demand from `(slug, year, domain)`.
- **Users:** Called by the account-merge fan-out in `AccountMergeService.MergeAsync` (Users section) via `IUserMerge` — `ICampManagement.ReassignAsync` folds the source's whole camp footprint onto the target during account merge. `CampRepository.ReassignMembershipsToUserAsync` re-points each source `CampMember` to the target (its `CampRoleAssignment` rows ride along on the unchanged `CampMemberId`); when the target already holds a live (non-`Removed`) membership for the season, re-pointing would break `IX_camp_members_active_unique`, so the source member's roles are folded onto the target's member (target wins on `IX_camp_role_assignments_unique` collision) and the now-empty source member is dropped. `Removed` source members always re-point, carrying history forward. Because Camp Lead is a `CampRoleAssignment`, leads move too.
- **Early Entry contributor:** `CampService` (via `ICampManagement`) implements `IEarlyEntryProvider`, registered through `CachingCampService` — emits one grant per Active `HasEarlyEntry` member (entry date = `EventSettings.EarlyEntryStartOffset` resolved against `GateOpeningDate`, read via `ISettingsService`; no grants emitted while the offset is unset, source = "Camp: {name}"). EarlyEntry reads this live on every call, so no Camps write signals it.

## Architecture

**Owning services:** `CampService`, `CampContactService`, `CampRoleService`
**Owned tables:**
- `CampService` — `camps`, `camp_seasons`, `camp_members`, `camp_images`, `camp_historical_names`, `camp_settings`, `camp_event_settings`
- `CampRoleService` — `camp_role_definitions`, `camp_role_assignments`

**Status:** (A) Migrated (peterdrier/Humans PR for issue nobodies-collective/Humans#542, 2026-04-22).

- `CampService` lives in `Humans.Camps.Services.CampService` and goes through `ICampRepository` (`Humans.Camps.Data`) for all data access. The inner service is **cache-unaware**; every read goes to the repo on every call — except `SearchAsync`, which is cache-only: the inner method throws `NotSupportedException` (search runs against the cached `CampInfo` snapshot in `CachingCampService`; there is no repository search method).
- `CampRepository` lives in `Humans.Camps.Data`, uses `IDbContextFactory<CampsDbContext>` (nobodies-collective/Humans#858), and is registered as Singleton.
- **Live event reads.** The decorator resolves the active event and early-entry grants through its inner `ICampManagement`; only `CampService` reads Settings and assembles grants. The settings slot still caches camp-owned fields while `PublicYear` and `ActiveEventSettingsId` are read live.
- **Caching decorator.** `CachingCampService` (Singleton, `Humans.Camps.Services`) wraps `ICampManagement` per design-rules.md, *Section caching pattern*. It owns a `ConcurrentDictionary<Guid, CampInfo>` keyed by camp id (the canonical per-camp projection) plus a single-slot `CampSettingsInfo`. Warmup reuses the settings read path and does not publish its initial settings snapshot after the camp loads; settings invalidated and reloaded during warmup remain current. Year- and event-keyed sub-views (`GetCampsForYearAsync`, `GetCampsForEventAsync`, the public/placement summaries that `CampApiController` projects from the year view) are filtered **snapshots** of the canonical cache, not separate entries. Lead checks (`CampInfo.IsLead`, used by the auth handler) answer from the snapshot.
- **Invalidation** — decorator-only. Every mutating method on `CachingCampService` delegates to the inner service and then calls `InvalidateCampAsync(campId)` (or `InvalidateSettingsAsync()`) inline. Thrown failures or cancellation clear both the camp snapshot/warm-year index and settings slot before propagating the original exception; cache cleanup does not use the cancelled request token. `UpdateCampAsync` also invalidates after a returned failure because camp fields may already have committed; successful deletion still tombstones only its camp. Cross-table effects ride the same path because the mutating method already knows the affected camp id — `SetEarlyEntryAsync`, `RemoveCampMemberAsync`, `LeaveCampAsync`, and the membership confirm/withdraw methods all invalidate after writing to `camp_members`, which is what keeps `CampSeasonInfo.EeGrantedCount` honest. Opening or closing registration and every Settings event save (`EventSettingsChanged`) also drop the camp snapshot: the registration catalogue and active event are resolved from Settings. Season ownership itself remains the stored event id. No-bypass rule: only the inner `CampService` / `CampRoleService` and their owned helpers may touch `ICampRepository`; the cache decorator never does. This is documentation, not a pinned test — see [`no-tests-for-absences`](../../../../memory/architecture/no-tests-for-absences.md).
- **Warmup.** `CachingCampService` warms through `TrackedCache` at startup and lazily on reads. It discovers camps through `CampSettingsInfo.PublicYear` (the active event year, sourced from Settings, falling back to the clock year), `OpenSeasons`, and the current year, then loads each camp's complete projection through `GetCampByIdAsync`. Cached slug/id reads retain earlier seasons and their lead assignments; year-list reads still filter to the requested season. A prior-season lead therefore retains access to a pending renewal without requiring a copied assignment.
- **Cache size budget.** The canonical projection retains full season history for discovered camps. Season blurbs and membership projections dominate its footprint; `/Debug/CacheStats` reports the retained size against the caching-pattern budget.
- **Leads invariant.** Lead identities live on the read model as `CampSeasonInfo.LeadUserIds` / `WorkshopLeadUserIds` (non-null, empty when none), populated from `CampRoleAssignment` special roles. There is no separate `GetCampsWithLeadsForYearAsync` service method — callers use `GetCampsForYearAsync` and read leads off the returned `CampInfo` seasons.
- Filesystem I/O for camp images is abstracted behind the shared `IFileStorage` abstraction (`Humans.Base` interface + `FileSystemFileStorage` implementation in `Humans.Web`, rooted at `wwwroot/`); the service never touches `System.IO`.
- **Cross-domain navs stripped:** `Camp.CreatedByUser` and `CampSeason.ReviewedByUser` (nobodies-collective/Humans#934). The FKs are write-only provenance — `CampService` stamps `CreatedByUserId` on create and nothing reads either id back for display, so there is no stitching call to route. If a screen ever needs those names, resolve them via `IUserService.GetUserInfosAsync`; do not re-add the navs.
- `CampContactService` has no owned DB tables and does not inject `HumansDbContext`; it retains its `IMemoryCache` rate-limit usage since that's a request-acceleration cache, not canonical domain data. Its member contact form requires a nonblank message of at most 2000 characters and an explicit contact-sharing choice, using shared annotation translations in all supported cultures. Missing or malformed choices log a Warning and redisplay validation errors before delivery or rate-limit reservation. Explicit true/false choices and the checked GET default are preserved.
- `CampService` owns export shaping and keys, the erasure declaration and footprint deletion, and merge membership reassignment with source/target Barrio Leads reconciliation. Export shape, canonical-user resolution, erasure scope, merge idempotence/order and cancellation are unchanged. Cache invalidation remains in `CachingCampService`.
- `CampRoleService` owns role-definition and assignment lookups, panel and directory summaries, compliance and drill-down projections, and expected Google group memberships. Drill-down assignees carry user IDs and assignment times; their Human components resolve identity without a Workspace-identity lookup in the role service. Event scoping, active-member filters, lead fallback, assignment chronology and cancellation are unchanged.
- `CampRoleService` lives in `Humans.Camps.Services.CampRoleService` and goes through `ICampRepository` (`Humans.Camps.Data`) for all data access. The role-heavy methods are grouped in `CampRepository.cs`; `CampRepository` owns `camp_role_definitions` and `camp_role_assignments` alongside the rest of the Camps tables. Display-name stitching for `AssignedByUserId` routes through `IUserService.GetUserInfosAsync`. Plain pass-through (no caching decorator); add `IMemoryCache` later if list-of-definitions reads dominate.
- **Cache registration and projection tests** — `tests/Humans.Camps.Tests/Architecture/CampsArchitectureTests.cs` exercises shared cache resolution and latest-season selection.
- `MyCampsViewComponent` stays public for Razor discovery from Users; its three models are internal to Camps. `CampOperationRequirement` is internal: external camp controllers inherit the existing public `HumansCampControllerBase`, whose methods retain the authorization checks. Membership rendering, cancellation and authorization behavior are unchanged.

- **Public contract.** `ICampService` (GetCampsForYearAsync, GetCampsForEventAsync, GetCampBySlugAsync, GetCampByIdAsync, GetCampSeasonByIdAsync, GetSettingsAsync, SearchAsync, GetCampUserInfoAsync) is the public cross-section contract — returns only CampInfo-family projections (CampInfo with computed `Active`, CampSeasonInfo, CampUserInfo), CampSettingsInfo, CampSearchHit; no EF entities. `GetCampUserInfoAsync(userId)` resolves a user's active-event camp membership (the attached `CampSeasonInfo` plus the named camp roles they hold, ordered by role sort order) from the cached projection — no DB hit; returns `CampUserInfo.None` when the user is not an Active member of any camp for that event. It feeds the admin human card; Shifts summaries resolve membership from their shared event-scoped snapshot; `CachingCampService` serves it from the warm projection (the active event's year is always warm). Camps' own pages, auth handler, search, early-entry grants, compliance and role drill-down all read by event; `GetCampsForYearAsync`, `PublicYear`, `OpenSeasons` and `GetLeadSeasonIdForYear` stay for sections not yet keyed by event. `ICampManagement : ICampService` adds writes, cache invalidation, per-user/lead/membership reads, and Camps-internal reads. External sections inject `ICampService`; the other public contracts are `ICampLeadDirectory` (year-agnostic lead reads consumed by `SystemTeamSyncJob`), `ICampDeletionListener` (implemented by sections whose rows key on camp seasons; called inside the camp-delete transaction) and the dev-seeder-only `ICampSeeding` / `ICampRoleSeeding`. CampLookup/CampSeasonLookup were folded into CampInfo/CampSeasonInfo.

- `MyCampsViewComponent` hides on operational failures.
- Admin pending/withdrawn description previews cut at 100 UTF-16 units without splitting surrogate pairs.
- Camps sends full localized notice copy to Notifications, which bounds stored previews by Unicode character and retains oversized titles in the body.
- Role-definition reads, panel rows, directory summaries and compliance matrices carry role sort metadata without display ordering. Controllers order roles by sort order, then ordinal name ignoring case. Compliance columns and assignee cells are reordered together; assignment chronology is unchanged.
- Role-definition create/edit forms require posted slot count, minimum-required count and sort order. Missing numeric fields redisplay with errors before any role write; explicit zero minimum-required and sort-order values remain valid.
- Expected guard refusals (membership, historical-name and image scope, admin approve/reject/reactivate/delete, role-definition create/edit) log Warning with reason and identifiers, no exception; an unexpected role-edit result logs Error. Role-definition create/edit return validation refusals as results (duplicate name/slug, invalid slug or minimum-required count, immutable system fields). Unexpected failures log Error and show a generic form error; they never expose exception text as validation feedback. Seed creation still throws on a refusal.

### Touch-and-clean guidance

- Lead authority is `CampRoleAssignment` only. Historical `audit_log_entries` rows still carry `CampLeadAdded` / `CampLeadRemoved`; nothing declares them any more, so they render with their bare name.
- `CampMemberConfiguration.cs` lives in
  `src/Sections/Humans.Camps/Data/Configurations/` with the rest of the Camps entity configuration.

## Issue queue

`Section` also declares this queue’s Area-label resource key and page-path aliases; Issues discovers both with the queue.

Camps owns the `Camps` issue queue: it implements `IIssueQueueOwner` (in `Humans.Base`)
on its `Section` entry point, declaring the queue key and the roles that handle
issues filed against it — `CampsAdmin`, plus `Admin`, which handles every queue. Issues
discovers the declaration through DI and holds no list of sections; dropping the seam
sends this section's stored issues to the Admin-only queue.

- Global text search selects the highest-scoring matches before applying its result limit, with ordinal case-insensitive name and ID tie-breakers. Existing visibility and event-scope rules still apply; GUID queries retain direct lookup.

The internal `CampDirectoryPageBuilder` composes the public directory from the configured active event, including public filters, lead-first ordering, private lead camps, role-position pills and the pending count. `CampController` retains malformed-query handling and current-user resolution. Query order, public/private season selection, role-summary opt-in, image selection and ordering are unchanged; the admin directory and camp-detail visibility keep their existing owners. No public contract or DI registration is added.

`CampService` owns new-camp registration: slug selection, initial season/member/lead/history preparation, atomic creation, audit and system-team synchronization.

`CampService` owns combined camp/season details updates and manual historical-name addition/removal. Season/camp preflight, camp-field/audit/season/rename order, UTC name-lock checks, historical-name scoping, audit attribution and cancellation are unchanged.

`CampService` owns permanent camp deletion as one workflow: listener cleanup through `ICampDeletionListener`, the ambient transaction, post-commit audit and verified image cleanup. Required/read-committed async transaction scope, disposal before verification, detached verification/file cleanup, failure logging and uncertain-completion behavior are unchanged.
