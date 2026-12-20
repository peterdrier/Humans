<!-- freshness:triggers
  src/Sections/Humans.CityPlanning/**
  src/Sections/Humans.CityPlanning.Contracts/**
  src/Sections/Humans.Containers/Authorization/ContainerAuthorizationHandler.cs
  src/Sections/Humans.Containers/Contracts/ContainerOperationRequirement.cs
  src/Sections/Humans.Containers/Controllers/ContainerController.cs
  src/Sections/Humans.Camps/Humans.Camps.csproj
-->
<!-- freshness:flag-on-change
  Polygon edit authorization (lead vs city-planning team vs CampsAdmin), placement-open gating, and history retention rules — review when CityPlanning service/entities/controllers change.
-->

# City Planning — Section Invariants

City Planning shows everyone where things sit on the festival site, and lets the people responsible for a piece of it move that piece. Barrio leads draw their camp's footprint during a scheduled window and place their containers while container placement is open; organisers (Admins, Camps Admins and the City Planning team) do both for anyone at any time, publish the site boundary and the official zones, and hand the data out as GeoJSON.

Good looks like: a lead finds their camp, draws it, sees conflicts before saving, and nobody loses a version (every save is kept and restorable). The schedule opens and closes itself; no one has to remember to press a button.

Deliberate choices: overlap and out-of-bounds checks are advisory and client-side; GeoJSON is stored as text, never queried; history rows are never edited and are kept for the retention period; container placement stays a manual open/close flag.

Out of scope: snapping to boundaries (designed, nobodies-collective/Humans#523), container placement history, a generic map-feature model (declined, nobodies-collective/Humans#521).

Membership-based authorization resolves the session's account through Users before checking the City Planning team or camp leadership. Merged sessions use the surviving account's memberships; a missing account is denied. Existing admin-role bypasses remain in effect.

Polygon writes are checked by `CityPlanningService` itself through `CityPlanningCaller`, which resolves the caller's account through Users (a merged session acts as its survivor) and reads Admin and CampsAdmin from Auth's active roles. A save needs a map admin or a lead `CanUserEditAsync` allows; a restore needs a map admin. Anonymous and system callers are denied (Forbid) before any write. The `CityPlanningMapAdmin` policy handler is an adapter over the same caller. Container writes and the container export are checked the same way inside Containers.

Interactive map surface: a read-only overview, barrio polygon editing, and container placement. Owns placement phase control and polygon history. Barrio map popup and drawing warnings, history browsing, save failures and discard confirmations use the viewer’s language in all supported cultures; map-admin-only restore controls remain operator copy. Polygon saves cannot overlap; draw updates keep Save disabled until the request finishes. A successful save closes editing only when the active camp and polygon still match its captured snapshot, preserving subsequent edits. Restores cannot overlap and close their history panel and draft only if both still match the state at request start. Failed save/restore requests retain the current edit and show their error message; failed history requests or JSON decoding show the history failure panel. A history load started during the panel’s close transition waits for cleanup before fetching and reopening; only the latest waiting load resumes. Read-only barrio maps update without edit controls; successful saves can complete their toolbar refresh. Overview and container fill colors resolve from the map page’s scoped theme tokens.

## Concepts

- **City Planning** is an interactive map for camp barrio placement. Camp leads draw polygons to claim their barrio's physical footprint on the site.
- **CityPlanningSettings** is a per-event singleton controlling the barrio placement window (a day-offset schedule plus a manual override), the container placement phase (open/closed), site boundary (limit zone), and informational overlays (official zones).
- Container creation delegates real-camp validation to Containers. A missing camp returns the owner’s localized refusal before files or rows are written, including from the map-admin route.
- Container GeoJSON exports include placements from every camp the caller leads in the requested event; other camps are excluded. Map admins can export all camps. Export access does not depend on the placement phase. `IContainerService.ExportPlacementsAsGeoJsonAsync` owns this scope and reads the caller itself; a non-admin with no led camps gets null (Forbid) before container reads. The API returns the result as a download.
- `CityPlanningService.GetLeadCampsAsync` resolves event-scoped leadership through Camps for map pages and the camp placement component. Map pages retain their first matching camp.
- **Container placement phase** gates whether barrio leads can place, annotate or clear containers for their camp. The container map page gate reads the route event’s settings, the same event its placement writes authorize against. Container CRUD uses the separate Manage operation and is not phase-gated; the admin create/edit/delete posts carry the route event and redirect back to that event’s list. Toggled by map admins from the containers admin sub-page. Placement save, notes/image update and clear share one container lookup and Place authorization gate against the route event’s settings and camp leads; the container list’s edit flags use the same event. Camp admins and city planning team members are always exempt.
- **CampPolygon** is a single polygon per CampSeason representing the camp's placed area. Save and restore verify that the season exists through `ICampService` before writing placement or history, including for map admins. A missing season returns the existing HTTP 400 refusal without a broadcast; directory failures propagate before any write.
- **CampPolygonHistory** is a retention-bounded trail of polygon edits and restores, not an append-only table: rows are never edited, and they are seasonal: `CityPlanningService` is an `IRetentionPeriodContributor`, so Settings' daily retention job deletes history rows older than the app-wide retention period. `CampPolygon`, each season's current polygon and so the burn's final map, is never pruned.

## Data Model

### CityPlanningSettings

The internal settings read model omits storage identity and container-phase timestamps; those remain on the owned settings row for persistence and auditing.

Per-event singleton controlling the placement phase and map overlays. The current event is the active one (`ISettingsService.GetActiveEventSettings()`). Reads never create the row: an event with no row reads as the unpersisted defaults; the first admin write creates it. A row is read only by its event id; rows from before events had ids whose year has no event carry only a year, and nothing reads them. The `city-planning.event-ids` handover (`ISectionHandovers`, `Data/EventIdsHandover.cs`) gives each unstamped row the earliest non-deleted event of its year (by gate opening), one `CityPlanningSettingsEventStamped` audit entry per row; rows of a year with no such event stay unstamped. It is retired: off the Backfills page, it runs at every start-up, so if an event is later created for a year that still has rows without an event id, the next start-up files them under it, audited. A row whose stamp would break the one-settings-row-per-event unique index (a second old row of the year, or an old row beside the row the event already has) makes the handover fail and start-up stop, the same failure the button would have shown.

**Table:** `city_settings`

| Property | Type | Notes |
|----------|------|-------|
| Id | Guid | PK |
| Year | int | The event's year (indexed, not unique). Kept for rows written before event ids. |
| EventSettingsId | Guid? | The event (unique). Null only on rows written before event ids. |
| PlacementOverride | bool? | Manual override of the barrio schedule: null = follow it, true = forced open, false = forced closed. |
| OpenedAt | Instant? | When an admin last forced barrio placement open |
| ClosedAt | Instant? | When an admin last forced barrio placement closed |
| PlacementOpensOffset | int? | First open day, in days from the active event's gate opening (negative = before) |
| PlacementClosesOffset | int? | Last open day (inclusive), days from gate opening |
| PlacementChangeableUntilOffset | int? | Last day (inclusive) a lead may still adjust an existing polygon after the window closes |
| IsContainerPlacementOpen | bool | Whether barrio leads can place, annotate or clear their containers' placements |
| ContainerPlacementOpenedAt | Instant? | When container placement was last opened |
| ContainerPlacementClosedAt | Instant? | When container placement was last closed |
| RegistrationInfo | text? | Not written. Camps owns the Register page text; only Camps' `camps.registration-info-from-city-planning` handover reads it, and the column's drop must name that handover as its `Before`. |
| LimitZoneGeoJson | text? | GeoJSON FeatureCollection — site boundary |
| OfficialZonesGeoJson | text? | GeoJSON FeatureCollection — named overlay zones |
| UpdatedAt | Instant | Last modification |

### CampPolygon

One polygon per CampSeason representing the camp's placed barrio area.

**Table:** `city_camp_polygons`

| Property | Type | Notes |
|----------|------|-------|
| Id | Guid | PK |
| CampSeasonId | Guid | Bare reference id for the CampSeason (unique — one polygon per season). **No FK constraint and no navigation** — see the note under this table. |
| GeoJson | text | GeoJSON Polygon/MultiPolygon, normally wrapped in a Feature |
| AreaSqm | double | Computed area in square meters |
| LastModifiedByUserId | Guid | Bare reference id for the User. **No FK constraint and no navigation.** |
| LastModifiedAt | Instant | Last modification |

### CampPolygonHistory

Rows are never edited: the repository exposes no `UpdateAsync` — restores call `SavePolygonAsync` with a `"Restored from ..."` note, which both updates the polygon and appends a new history row.

**Table:** `city_camp_polygon_history`

| Property | Type | Notes |
|----------|------|-------|
| Id | Guid | PK |
| CampSeasonId | Guid | Bare reference id for the CampSeason. **No FK constraint and no navigation.** |
| GeoJson | text | GeoJSON snapshot |
| AreaSqm | double | Area at time of snapshot |
| ModifiedByUserId | Guid | Bare reference id for the User. **No FK constraint and no navigation.** |
| ModifiedAt | Instant | When this version was saved |
| Note | string (512) | Open-ended — the polygon `PUT` persists whatever the caller sends. Examples: `"Saved"` (the fallback when the caller sends none), `"Restored from {timestamp} UTC"` (composed server-side by a restore), `"Imported {timestamp}"` (what the bulk import sends) |

`CampSeasonId`, `LastModifiedByUserId` and `ModifiedByUserId` are bare `Guid` columns: neither configuration declares a relationship of any kind, so `CampSeason` and `User` are absent from this section's EF model entirely. New code resolves them through `ICampService` / `IUserService`, never a nav.

## Routing

The pages served by `CityPlanningController` (`[Route("CityPlanning")]`):

| Route | Purpose | Access |
|-------|---------|--------|
| `/CityPlanning/` | Read-only overview map — all placed barrios, all placed containers for the active event | Any authenticated human |
| `/CityPlanning/BarrioMap` | Barrio polygon editing — draw/edit own polygon (leads) or any polygon (admins) | Any authenticated human (editing is gated to camp leads and Map Admins) |
| `/CityPlanning/ContainerMap/{eventId}` | Container placement map — drag-to-place containers within the site boundary | Camp leads (phase open) + Map Admins |

Admin sub-pages hosted on `CityPlanningController` under `/CityPlanning/BarrioMap/Admin/*`:

| Route | Purpose |
|-------|---------|
| `/CityPlanning/BarrioMap/Admin` | Upload limit zone and official zones, containers, export/import . Placement override and placement schedule are on `/Settings#city-planning` |
| `/CityPlanning/BarrioMap/Admin/Containers/{eventId}` | Event camps, galleries, placement phase and links to the full inventory and placement sheets |
| `/CityPlanning/BarrioMap/Admin/Containers/{eventId}/Print` | Map admins can print one sheet per placed container, including department containers. The sheet shows the number, owner, cover photo, planned latitude and longitude and a north-up excerpt of the event plan. |
| `POST /CityPlanning/BarrioMap/Admin/OpenPlacement` | Force barrio placement open — manual override (redirects to `/Settings#city-planning`) |
| `POST /CityPlanning/BarrioMap/Admin/ClosePlacement` | Force barrio placement closed — manual override (redirects to `/Settings#city-planning`) |
| `POST /CityPlanning/BarrioMap/Admin/FollowPlacementSchedule` | Clear the override so barrio placement follows the schedule (redirects to `/Settings#city-planning`) |
| `POST /CityPlanning/BarrioMap/Admin/OpenContainerPlacement` | Open container placement phase |
| `POST /CityPlanning/BarrioMap/Admin/CloseContainerPlacement` | Close container placement phase |
| `POST /CityPlanning/BarrioMap/Admin/UpdatePlacementSchedule` | Set the barrio schedule's three day offsets (redirects to `/Settings#city-planning`) |
| `POST /CityPlanning/BarrioMap/Admin/UploadLimitZone` | Upload limit zone GeoJSON |
| `GET /CityPlanning/BarrioMap/Admin/DownloadLimitZone` | Download limit zone GeoJSON |
| `POST /CityPlanning/BarrioMap/Admin/DeleteLimitZone` | Delete limit zone |
| `POST /CityPlanning/BarrioMap/Admin/UploadOfficialZones` | Upload official zones GeoJSON |
| `GET /CityPlanning/BarrioMap/Admin/DownloadOfficialZones` | Download official zones GeoJSON |
| `POST /CityPlanning/BarrioMap/Admin/DeleteOfficialZones` | Delete official zones |
| `POST /CityPlanning/BarrioMap/Admin/Containers/{eventId}/Barrios/{campId}/Create` | Create a container for a barrio |
| `POST /CityPlanning/BarrioMap/Admin/Containers/{eventId}/{id}/Edit` | Edit a container |
| `POST /CityPlanning/BarrioMap/Admin/Containers/{eventId}/{id}/Delete` | Delete a container |

The admin page also carries a **bulk polygon import**: `barrio-map/admin-import.js` reads
`GET /api/city-planning/state`, matches the uploaded FeatureCollection's features to camps by
lower-cased name or slug, previews the matches only while the file that started loading is still selected (obsolete previews and errors are discarded; malformed feature metadata or geometry raises an operator preview error and clears any previous pending import), and then issues one ordinary
`PUT /api/city-planning/camp-polygons/{campSeasonId}` per match with the note
`Imported {timestamp}`. There is no server-side import endpoint — an import is N saves and
gets one history row per successful save. HTTP failures and network exceptions are collected per camp; remaining reviewed matches are attempted, and the result reports both successes and failed camp names.

The container entity CRUD for barrio leads is served by `ContainerController` at `/Camp/{slug}/Containers`. The placement API for all containers is served by `CityPlanningApiController` at `/api/city-planning/containers/*` — placement is a City Planning concern even though the container entity belongs to the Containers section.

**API — `CityPlanningApiController` (`[Route("api/city-planning")]`)**

| Route | Action |
|-------|--------|
| `GET /api/city-planning/state?eventId={eventId}` | Map state: settings + all polygons + unmapped seasons for the selected event; omitted id uses the active event |
| `PUT /api/city-planning/camp-polygons/{campSeasonId}` | Save or update a polygon |
| `GET /api/city-planning/camp-polygons/{campSeasonId}/history` | Version history (newest first) |
| `POST /api/city-planning/camp-polygons/{campSeasonId}/restore/{historyId}` | Restore historical version (map admin only; 404 when the history id is not the season's) |
| `GET /api/city-planning/export.geojson?eventId={eventId}` | Export all polygons as GeoJSON (map admin only) |
| `GET /api/city-planning/containers/{eventId}` | Event placement state. Only containers the caller may place carry a registration number, cover photo URL and department details. |
| `GET /api/city-planning/containers/{eventId}/export.geojson` | Export all container placements as GeoJSON |
| `PUT /api/city-planning/containers/{id}/placement/{eventId}` | Save or update a container placement |
| `PUT /api/city-planning/containers/{id}/placement/{eventId}/notes` | Set placement notes and/or sketch image (multipart form); Containers refuses nonblank notes over 5,000 characters with localized 422 feedback before image or metadata changes |
| `DELETE /api/city-planning/containers/{id}/placement/{eventId}` | Clear a container placement |

**SignalR — `CityPlanningHub` (`/hubs/city-planning`)**

Negotiation and connection require both authentication and `AppAccess` (stored `UserState.Active`), including for admins. SignalR does not run the MVC membership filter, so the hub enforces that gate explicitly.

Broadcasts `CampPolygonUpdated(campSeasonId, geoJson, areaSqm, soundZone, campName)` after every polygon save, and `CursorMoved(connectionId, displayName, lat, lng)` / `CursorLeft(connectionId)` to the other connected clients. Receives `UpdateCursor(lat, lng)` from clients.

## Actors & Roles

| Actor | Capabilities |
|-------|--------------|
| Any authenticated human | View the map and all placed barrios |
| Camp lead (own camp, placement Open) | Draw or edit their own camp's polygon |
| Camp lead (own camp, placement Changeable) | Edit their own camp's existing polygon — not draw a new one |
| Camp lead (own camp, container placement open) | Place, annotate or clear their own camp's container placements |
| City-planning team member (team slug: `city-planning`) | Full admin access always (any polygon, containers, settings, exports) |
| CampsAdmin role | Full admin access always |

## Invariants

- Only one CampPolygon per CampSeason (unique constraint on `CampSeasonId`).
- The shared measure panel shows the fixed barrio admin link only to map admins; its action, localized label and icon stay in the partial.
- Escape cancellation belongs to the shared ruler controls on all three maps: it exits measure mode and discards pending points/previews while retaining completed lines. Escape while idle has no ruler effect.
- Clearing ruler measurements removes completed lines and any pending first point or preview on all three maps. An active ruler remains ready for a fresh first point; old pointer movement cannot revive the cleared measurement.
- The overview ruler becomes usable when the map loads. Layer toggles enable only after their data loads: a failed state request leaves the ruler usable, and a failed container request preserves the loaded barrio/limit layers and limit toggle. Failed HTTP responses are rejected before interpreting their bodies as map data.
- Camp geometry readers normalize accepted bare Polygon/MultiPolygon geometry into Features for all three maps, editing, history previews and overlap checks. Feature IDs/properties and geometry coordinates, including holes and altitude, are preserved; stored GeoJSON is unchanged.
- Boundary and sound-zone calculations extract usable Polygon/MultiPolygon areas from bare geometry, Features, collections and nested GeometryCollections. Non-area, null and empty parts remain in overlay data but do not enter polygon union/intersection. Multipart areas retain their Feature properties and stay grouped for sound-zone area comparison. With no usable area there is no containment boundary.
- Overlay sound-zone rendering and warnings share a typed reader: the first nonempty string from `SoundZone`, then `sound_zone`, wins. Other JSON values are ignored; without a usable label the boundary keeps its unassigned outline and has no sound-zone mismatch warning. Map filters use derived display metadata so empty or unusable current fields cannot hide a valid legacy label. Uploaded geometry and original properties are retained.
- Barrio sound-zone warnings accept both `SoundZone` and legacy `sound_zone` overlay properties with the same precedence as rendering. The largest intersecting region determines the warning; combined zone names and Surprise/unassigned exemptions are unchanged.
- Barrio editing and history-preview labels support Polygon and MultiPolygon geometry. Save eligibility and render-change detection share the same complete-ring check; incomplete parts cannot enable Save. Area and spatial warnings use the full feature, while edge lengths cover every ring, including holes. Pending saves retain their disabled button.
- Barrio marquee selection covers every ring and polygon part, including holes and MultiPolygons, using the drawing library’s coordinate paths. Closing duplicate points are excluded; Shift extends the selection without duplicate vertices.
- Barrio-map Delete/Backspace shortcuts leave input, textarea, select and editable content to their native editing behavior; typing in Help or issue forms cannot remove map vertices. The custom draw mode checks the whole selected vertex set before deletion: every outer ring must retain at least three vertices, including each MultiPolygon part. Native direct-select keys and the document shortcut share this guard; hole removal retains the drawing library’s behavior. Outside direct-select mode, the document shortcut retains its existing minimum-polygon check and drawing cancellation behavior.
- Barrio history displays only the latest requested camp season. Switching barrios clears prior preview/restore controls immediately; late success or failure cannot overwrite a newer request or reopen a dismissed panel. One panel-close handler clears history previews while preserving active edits.
- CampPolygonHistory rows are never edited — edits and restores always create a new history entry. Rows go only with their season's delete or once older than the retention period.
- Barrio placement has one effective state, computed on every read by `CityPlanningService`: the manual override when set (true = Open, false = Closed); otherwise the schedule, by today's date in the row's event's time zone (`EventSettingsInfo.TimeZoneId`) against that event's `GateOpeningDate` + offset — **Open** from the opening day through the closing day, **Changeable** through the changeable-until day, then **Closed**. No opening day or no active event means Closed unless forced open. No job flips anything: the date decides at read time.
- Camp leads can create or edit their own camp's polygon only while placement is Open, and only edit one that already exists while it is Changeable. City-planning team members and CampsAdmin are exempt. Lead authority comes from the specific camp season being edited; leadership in another season of the same camp grants no access.
- The schedule's days must run open ≤ close ≤ changeable-until, within 366 days of gate opening, and a changeable-until day needs a closing day; anything else is refused without a write or an audit entry.
- Camp leads can only place, annotate or clear their camp's container placements when container placement is open; container CRUD is not phase-gated. City-planning team members and CampsAdmin are exempt.
- City planning's current event is the active event. With no active event there is no current event: the map pages (index, barrio map, container map), the admin page and the state API answer 404, the `/Settings#city-planning` tab says so in place of the placement cards, the Camps details page shows placement as closed, and a settings write throws.
- The container map requests base state for its route's event: boundary, official zones and barrio polygons belong to the same event as its containers. Overview, barrio editing and import continue to use the active event. The state API requires an active event and returns 404 for an unknown selected event.
- Settings reads are side-effect free: `GetSettingsAsync` never writes. An event with no row reads as the defaults (closed, no dates, no zones) without exposing storage identity; the row is created by the first admin write (`MutateSettingsAsync`, write paths only).
- Barrio add controls refresh from loaded and broadcast placement state. The admin dropdown removes already mapped camps and hides when empty; an idle toolbar then hides, while active edit controls stay visible. The member add button retains its placement-open and own-season gates.
- After connecting or reconnecting, the barrio map reloads placements through the existing state endpoint to recover missed updates. Broadcasts received during that refresh take precedence over its snapshot; a newer refresh supersedes an older request. Only placement data and its map source/add controls refresh, preserving active drafts and previews. A failed refresh retains the current placements and shows localized reload guidance.
- SignalR broadcasts polygon updates to all connected clients in real time. A first placement retains its loaded season metadata, including the camp link and space requirement, so popup links and size warnings work before a reload. Later updates retain that metadata while replacing geometry and area.
- Container-placement save, notes, and clear share one response handler: transport failures and malformed save/notes JSON use the existing localized failure message; HTTP failures retain localized prefixes, status codes and server details. Clear accepts an empty successful response; invalid-placement GeoJSON errors are localized in all supported cultures. Containers validates placement geometry before writing; the API localizes its typed refusal as HTTP 422.
- Member-facing container map centering and notes buttons have localized titles and accessible names; the notes modal close button reuses the localized shared label.
- Only the primary mouse button starts a container drag or rotation; middle/right presses retain their native behavior without starting a placement save.
- Container drag and rotation saves include the final pointer movement even before its animation frame. Releasing a drag outside the canvas saves its latest map position once and ends the gesture, so returning to the map cannot resume it. Changing or clearing the selected container discards unfinished gestures and queued movement. Save/clear completions refresh the submitted container while preserving a newer active selection or measure mode. The map excludes the current interaction overlay from its background source; a late save cannot hide the submitted container or scroll away from a newer selection. Clearing the active container resets its sidebar state so its unplaced card can be picked again.
- Placement-note saves update the submitted container in local map state even if another container is opened while saving. A completed save or error cannot close or alter a newer notes-editing session.
- The container placement map deliberately has **no SignalR channel and no MapboxDraw control** — placement saves are fire-and-forget per drop (single-user workflow is sufficient at this scale) and containers use a custom drag-to-move / drag-handle-to-rotate interaction. Only the barrio polygon map broadcasts real-time updates via `CityPlanningHub`.
- Limit zone and official zones are stored as GeoJSON on CityPlanningSettings; out-of-bounds and overlap detection is client-side.
- GeoJSON is stored in **`text`** columns (`CampPolygon.GeoJson`, `CampPolygonHistory.GeoJson`, `CityPlanningSettings.LimitZoneGeoJson` / `OfficialZonesGeoJson`), deliberately **not `jsonb`** — the app never queries inside the JSON structure; it round-trips whole FeatureCollections to the MapLibre client, so `jsonb`'s parse/index overhead buys nothing. (Contrast sibling Camp columns `Links` / `Vibes`, which use `jsonb`.)
- No caching decorator — see the Architecture test note below.
- Every settings write that takes a `userId` — the barrio override (forced open, forced closed, cleared), the barrio schedule, the container phase, the zone uploads and the zone deletes — appends an audit entry naming that actor, after the save, and a request aborted mid-write does not drop it — the row id is resolved before the save, and the save itself runs on `CancellationToken.None`, so nothing cancellable sits between the committing write and the token-less `LogAsync`. The settings row records *when* a value changed; the audit log is the only record of *who*. A rejected upload never reaches the row and writes no entry. `UpdatePlacementScheduleAsync` audits the same way (`CityPlanningPlacementDatesUpdated`). A rejected schedule writes nothing.
- The city-planning team slug is lower-cased on **both** sides before comparing — the configured `CityPlanningTeamSlug` and the stored `Team.Slug` / `Team.CustomSlug` — so case never decides the map-admin exemption. A blank configured slug matches nothing.

## Negative Access Rules

- Anonymous and non-active accounts cannot negotiate or establish a new live map connection, even with an admin role; this includes rejected, deleted and merged accounts.

- Regular humans **cannot** edit polygons for camps they do not lead.
- Camp leads **cannot** edit their polygon when barrio placement is Closed, and **cannot** create one while it is Changeable.
- Camp leads **cannot** place, annotate or clear their container placements when container placement is closed.
- Non-admin humans **cannot** access the admin panel (zone uploads, container management and its placement-phase toggle, export/import; barrio placement toggle lives on `/Settings#city-planning`).

## Triggers

- Polygon-save notes are limited to 512 characters; MVC returns the shared maximum-length validation message in the viewer’s culture.
- Bulk GeoJSON import matches names and slugs in separate case-insensitive indexes. A feature must resolve to exactly one season; supplied identifiers that both match must agree. Duplicate names can be disambiguated by a slug, while ambiguous or conflicting matches are listed as unrecognized and never saved. Empty identifiers never match.
- Saving a polygon creates a CampPolygonHistory entry with note `"Saved"`, or the note the client supplied — the bulk import sends `"Imported {timestamp}"`.
- Restoring a historical version overwrites the current polygon with the restored version and appends a history entry for it (note: `"Restored from {timestamp}"`).
- SignalR broadcasts `CampPolygonUpdated` to all connected clients after every save. Broadcast preparation (including camp detail lookup) and delivery failures are logged while returning the saved polygon.
- Cursor presence reads the connection's name-identifier claim and resolves its burner name through `IUserService`, including merged identities. Missing or malformed identifiers skip the lookup and use the session name (or `Unknown`); they do not fail connection setup.

## Cross-Section Dependencies

- **Audit actions:** declared on `CityPlanningAuditActions` (`src/Sections/Humans.CityPlanning/CityPlanningAuditActions.cs`), one `AuditActionDefinition` each, written through `IAuditLogService`: `CityPlanningPlacementOpened`, `CityPlanningPlacementClosed`, `CityPlanningPlacementOverrideCleared`, `CityPlanningContainerPlacementOpened`, `CityPlanningContainerPlacementClosed`, `CityPlanningLimitZoneUpdated`, `CityPlanningLimitZoneDeleted`, `CityPlanningOfficialZonesUpdated`, `CityPlanningOfficialZonesDeleted`, `CityPlanningPlacementDatesUpdated`, `CityPlanningSettingsEventStamped` (the event-ids handover). `CityPlanningRegistrationInfoUpdated` is no longer written and stays declared so older audit entries keep their label.
- **Settings:** `ISettingsService.GetActiveEventSettings` (city planning's current event), `GetEventSettingsByIdAsync` (a route's event) and `GetAllEventSettingsAsync` (which event owns a legacy year-only row).
- **Camps:** `ICampService` — CampSeason is the anchor entity; CampLead determines who can edit which polygon; `GetCampsForEventAsync` and `GetCampSeasonByIdAsync` used by container admin and map pages. Lead/display data is derived via LINQ over the cached `GetCampsForEventAsync` projection (the season whose `EventSettingsId` matches, and its `IsLead`); the polygon-edit gate asks `CampSeasonInfo.IsLead` on the season read by id.
- **Containers:** `IContainerService` — placement API and container admin pages (`CityPlanningApiController`, `CityPlanningController`) read and write container placement via `IContainerService.GetAllAsync`, `GetPlacementsForEventAsync`, `SavePlacementAsync`, `ClearPlacementAsync`, plus per-camp container CRUD. City Planning hosts the placement API endpoints for an entity owned by the Containers section.
- **Teams:** `ITeamService` — membership in the city-planning team (slug: `city-planning`) grants admin access.
- **Containers:** `ContainerController` and `ContainerAuthorizationHandler` inject `ICityPlanningService`: `IsContainerPlacementOpenAsync` (the placement phase gate) and `IsCityPlanningTeamMemberAsync`.
- **Camp page:** the section implements `ICampPart` and contributes `CampPlacementPhaseViewComponent`, the placement phase box (state badge, link to the barrio map, schedule help). It shows to map admins and to leads of the camp's active-event season. Camps does not know City Planning exists.
- **Users/Identity:** `IUserService.GetUserInfosAsync` — `LastModifiedByUser` / `ModifiedByUser` display names (replaces prior cross-domain `.Include`).
- **Audit (crosscut):** `IAuditLogService.LogAsync` — the `CityPlanning*` actions on every settings write that names an actor.

## Architecture

**Owning services:** `CityPlanningService` (`Humans.CityPlanning.Services`)
**Owned tables:** `city_settings`, `city_camp_polygons`, `city_camp_polygon_history`
**Status:** (A) Migrated; own project (`Humans.CityPlanning`).

- `CityPlanningService` lives in `Humans.CityPlanning.Services` and never imports `Microsoft.EntityFrameworkCore` — the repository is the only EF consumer.
- `ICityPlanningRepository` / `CityPlanningRepository` (`Humans.CityPlanning.Data`) is the only code path that touches this section's tables via `CityPlanningDbContext`.
- **Decorator decision — no caching decorator.** Admin-facing, low-traffic (same rationale as Governance / User).
- **Public contract.** `ICityPlanningService` (`IsContainerPlacementOpenAsync`, `IsCityPlanningTeamMemberAsync`) is the public read contract. No other section writes here: on camp deletion Camps calls every `ICampDeletionListener` (a Camps contract), and `CityPlanningService` implements it to drop the seasons' polygons. The service exposes no display-name read; `CityPlanningHub` resolves the burner name directly via `IUserService.GetUserInfoAsync`, and lives at `Services/CityPlanningHub.cs` in this section — `internal`, mapped by the section's own `Section` through `ISectionEndpoints.MapEndpoints` rather than by Shell's `MapHub<T>` on the concrete type.
- **Camp geometry validation.** The internal `CityPlanningGeoJsonValidation` owns the pure geometry checks shared by camp save/restore and both overlay upload paths; the service retains file reading, persistence and audit. Save and restore reject non-area GeoJSON before writing the polygon or history. Polygon and MultiPolygon coordinates must contain nonempty polygons and closed rings of at least four positions; positions need finite numeric coordinates, latitude within −90–90 and longitude within −180–180. Feature-wrapped and bare geometry, holes and altitude coordinates round-trip unchanged. Area must be finite and non-negative; zero remains valid. Invalid geometry or area returns HTTP 400 on save and restore before any write or broadcast, and logs a warning with the reason without an exception object. The map displays its existing localized save-failure message. Overlay uploads separately validate GeoJSON Feature/FeatureCollection envelopes and all seven geometry types, reusing the coordinate and closed-ring checks. Empty collections, empty overlay coordinates, null Feature geometry, metadata and altitude coordinates remain supported; camp placement still requires nonempty polygons. Invalid uploads retain both saved overlays and write no success audit.
- **Save/restore return type.** `SaveCampPolygonAsync` and `RestoreCampPolygonVersionAsync` return the internal `CampPolygonSaveResult(GeoJson, AreaSqm, Refusal)` DTO. Invalid geometry/area or a missing camp season returns a refusal; missing restore history returns null. Controllers return 400 only for explicit refusals and let unexpected dependency failures propagate, keeping EF entities inside the service boundary.
- **Upload pipeline.** `UpdateLimitZoneFromUploadAsync` / `UpdateOfficialZonesFromUploadAsync` accept `IFormFile?` directly — file read, 10 MB size limit and GeoJSON validation all live in the service — and return `CityPlanningUpdateResult`. Both share one read/validate/write pipeline, disposing the upload stream before persistence and retaining their distinct settings mutations and audit actions. Their routes, and the placement-image API route, allow 11 MB to cover multipart overhead without allowing the server default to buffer a larger upload. `UpdatePlacementScheduleAsync` accepts the three nullable day offsets, validates their order and range itself, and returns `CityPlanningUpdateResult`; that validation is not the controller's.
- **Reads and writes take different repository paths.** Reads use `GetSettingsAsync` (null when absent, never writes); writes use `GetOrCreateSettingsAsync` / `MutateSettingsAsync`, which create the row with no override and no schedule when absent.
- **`UpdatePlacementScheduleAsync` and `ClearPlacementOverrideAsync` are off the contract.** They live only on the concrete `CityPlanningService`, which the controller injects. `GetSettingsAsync` and the internal `CityPlanningSettingsDto` are off the contract too; no other section reads placement state.
- **Container placement stays manual.** Its open/close is a plain flag (`IsContainerPlacementOpen`) with no schedule; only barrio placement is scheduled. The admin container list reuses Containers' `ContainerCampGroup` rows, sorting camps and their containers by name in the controller.
- **Cross-section reads** route through `ICampService`, `ITeamService`, and `IUserService`. History rows carry no cross-domain navigation: `CampPolygonHistories` stores `ModifiedByUserId` only, and the service resolves names through a batched `IUserService.GetUserInfosAsync` lookup.
- **Rendered routes** — The page controller's routes and the `Views/_ViewImports.cshtml` set are exercised by `CityPlanningPageRenderTests`, which lives in `tests/Humans.Integration.Tests` and runs as a PR check ([`integration-tests-are-not-ci-tests`](../../../../memory/process/integration-tests-are-not-ci-tests.md)). The browser check for those routes is `tests/e2e/tests/city-planning.spec.ts`, which loads the map screens (and their deny paths) against the deployed QA site; `e2e-qa.yml` runs it daily against QA, so it catches a broken route or a missing `_ViewImports` line within a day of the merge, not on the PR.
- **Cross-section surface** — `Humans.CityPlanning.Contracts` is its own project, not a `Contracts/` folder, because of **Containers alone**: `Humans.Containers` needs `ICityPlanningService` while this section references `Humans.Containers`, so that pair is mutual and a folder would cycle it. It holds `ICityPlanningService` and `CityPlanningOptions`. Everything else in the section is `internal`.
- **Resources** — `CityPlanningResource`, every supported culture at key parity. `Containers_*` keys on the barrio container pages are Containers' vocabulary and are bound through `ContainersLocalizer`; `Common_*` stays in `SharedResource`. Container form and placement APIs localize typed owner refusals through `ContainersResource`, with warning logs and HTTP 422 for API refusals. Dependency exceptions propagate and are never classified by message or shown as validation feedback.
- **Per-map screens, not generic layers.** Each map is a purpose-built screen — overview, barrio placement, container placement. There is no generic `MapFeature` entity and no toggleable-layer system; `Docs/health.md` records that alternative as declined and why.

### Repository surface

`ICityPlanningRepository` exposes:

- Polygon reads by camp season ids (`GetPolygonsByCampSeasonIdsAsync`, `GetCampSeasonIdsWithPolygonAsync`).
- Polygon-history reads for a camp season (`GetHistoryForCampSeasonAsync`, `GetHistoryEntryAsync`).
- Atomic "save polygon + append history" write (`SavePolygonAsync`). Returns the persisted `CampPolygon` only; the history row is a side effect readable via `GetHistoryForCampSeasonAsync`. Polygon upsert and history insert happen in one unit of work.
- Season-scoped cascade delete (`DeletePolygonsForCampSeasonsAsync`) — removes a season's polygon and its history rows in one unit of work. Reached through `ICampDeletionListener.CampSeasonsDeletingAsync` when a camp is deleted.
- Retention delete (`DeleteHistoryBeforeAsync`) — removes history rows older than a cutoff, never a `CampPolygon`. These two are the only deletes.
- Settings read (`GetSettingsAsync` — null when the event has no row; never writes) and upsert (`MutateSettingsAsync` — write paths only; stamps the event id and returns the row id). All field-level mutations (barrio override, barrio schedule, container phase, limit zone, official zones) flow through `MutateSettingsAsync` at the service layer. Both take a `CityPlanningEventKey` (event id, and the year written on a new row).

`city_camp_polygon_history` is not append-only (it is retention-bounded), but its rows are never edited: the repository exposes no `UpdateHistoryAsync` / `RemoveHistoryAsync` for a single row.

## Issue queue

`Section` also declares this queue’s Area-label resource key and page-path aliases; Issues discovers both with the queue.

CityPlanning owns the `CityPlanning` issue queue: it implements `IIssueQueueOwner` (`Humans.Base/Issues`) on its `Section` entry point, declaring the queue key and the roles that handle
issues filed against it — `CampsAdmin`, plus `Admin`, which handles every queue. Issues
discovers the declaration through DI and holds no list of sections; dropping the seam
sends this section's stored issues to the Admin-only queue.
