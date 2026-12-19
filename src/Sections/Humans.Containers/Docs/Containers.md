<!-- freshness:triggers
  src/Sections/Humans.Containers/**
  src/Sections/Humans.CityPlanning/Controllers/CityPlanningController.cs
  src/Sections/Humans.CityPlanning/Controllers/CityPlanningApiController.cs
  src/Sections/Humans.CityPlanning/Views/_ViewImports.cshtml
  src/Sections/Humans.CityPlanning/Views/CityPlanning/Containers.cshtml
-->
<!-- freshness:flag-on-change
  Container CRUD authorization (lead vs CampsAdmin vs city-planning team), placement phase gating, and image storage path — review when Container services/entities/controllers/auth handlers change.
-->

# Containers — Section Invariants

Membership-based authorization resolves the session's account through Users before checking the City Planning team or camp leadership. Merged sessions use the surviving account's memberships; a missing account is denied. Existing admin-role bypasses remain in effect.

Physical shipping containers owned by camps or departments, placed on the City Planning map.

## Concepts

- A **Container** keeps its ID, photos and placement history across events and transfers. Exactly one camp or department owns it. A camp can skip an event without losing its inventory. A department is a top-level, non-system team. Only active departments can take new assignments.
- **Inventory** at `/Containers/Admin` lists every record independently of event registration. Map admins can add missing containers or edit the existing records, including the owner and the number painted on each box. The registration number can be blank. The service trims and uppercases it, accepts up to 32 ASCII letters and digits, and refuses a number used by another container. An owner or number change records both values in the audit trail.
- A **ContainerImage** is one photo in a container's gallery. A container holds **at most 5** images; they are year-agnostic like the container itself.
- A **ContainerPlacement** is a per-event placement of a container on the city map, keyed by `EventSettingsId`. The primary key is still `(ContainerId, Year)`; a later PR moves it to `(ContainerId, EventSettingsId)`. Until then a second event in the same year cannot place a container the first one already placed (the key collides). A placement is read only by its event id; rows from before event ids whose year has no event carry only a year, and nothing reads them. The `containers.event-ids` handover (`ISectionHandovers`, `Data/EventIdsHandover.cs`) gives each unstamped placement the earliest non-deleted event of its year (by gate opening), one `ContainerPlacementEventStamped` audit entry per placement; placements of a year with no such event stay unstamped. It is retired: off the Backfills page, it runs at every start-up, so if an event is later created for a year that still has placements without an event id, the next start-up files them under it, audited. Placement-only metadata (notes, placement image) lives here, since it varies from event to event.
- **Container placement** is the act of positioning a container on the City Planning map for a specific event by upserting a `ContainerPlacement` row with a GeoJSON Feature in `LocationGeoJson`. Placement is gated by `CityPlanningSettings.IsContainerPlacementOpen` for non-admins.
- **Container placement phase** is the toggle (`IsContainerPlacementOpen` on `CityPlanningSettings`) that controls whether barrio leads can place containers. Map Admins (CampsAdmin role or city-planning team) are never gated.

## Data Model

### Container

**Table:** `containers`

| Property | Type | Notes |
|----------|------|-------|
| Id | Guid | PK |
| CampId | Guid? | Camp owner, empty for department containers |
| DepartmentId | Guid? | Teams department owner, empty for camp containers |
| RegistrationNumber | string? | Physical code such as BB73, optional during backfill |
| Name | string | max 256; required; must not contain `<`, `>` or `$` (names travel into JS/HTML on the map pages — enforced in `Service.ValidateName` + form model) |
| Description | string? | max 2000 |
| ImageStoragePath | string? | **Legacy**, max 512; relative path from `wwwroot/`. The single image from before galleries; read-only — only ever nulled when the image is removed (see Triggers). |
| ImageContentType | string? | **Legacy**, max 64 |
| ImageFileName | string? | **Legacy**, max 256 |
| CreatedAt | Instant | Set on create |
| UpdatedAt | Instant | Updated on every write |

**Indexes:** `IX_containers_CampId`

### ContainerImage

**Table:** `container_images`

| Property | Type | Notes |
|----------|------|-------|
| Id | Guid | PK. `Guid.Empty` is reserved: `ContainerImageDto` uses it to address the legacy column-backed image, so it is never a real row id. |
| ContainerId | Guid | Real FK to `containers.Id`, `ON DELETE CASCADE` — same section, so a constraint rather than a bare Guid |
| StoragePath | string | max 512; relative path from `wwwroot/` |
| ContentType | string | max 64 |
| FileName | string | max 256 |
| SortOrder | int | Display order within the container; new uploads append |
| CreatedAt | Instant | |

**Indexes:** `IX_container_images_ContainerId`

### ContainerPlacement

**Table:** `container_placements`

| Property | Type | Notes |
|----------|------|-------|
| ContainerId | Guid | Composite PK part 1; bare FK to `containers.Id` (no FK constraint at DB layer either; cleanup is application-driven on container delete) |
| Year | int | Composite PK part 2; the event's year |
| EventSettingsId | Guid? | The event. Null only on rows written before event ids. |
| LocationGeoJson | text? | GeoJSON Feature; null = unplaced (row may still exist if notes/image present) |
| PlacementNotes | string? | max 5000 |
| PlacementImageStoragePath | string? | max 512 |
| PlacementImageContentType | string? | max 64 |
| PlacementImageFileName | string? | max 256 |
| CreatedAt | Instant | |
| UpdatedAt | Instant | |

**Indexes:** `IX_container_placements_Year`, `IX_container_placements_EventSettingsId`

**Cross-section FKs:** none with EF navs. `Container.CampId` and `ContainerPlacement.ContainerId` are bare Guids per `memory/architecture/no-cross-section-ef-joins.md`. There is no DB FK on `ContainerPlacement.ContainerId` — `Service.DeleteAsync` cascades placement deletion explicitly via `Repository.DeleteAsync`. `container_images.ContainerId` is the exception: same-section owner, so it carries a real cascading FK (declared from the image side, no nav on either entity).

## Actors & Roles

| Actor | Capabilities |
|-------|--------------|
| Any authenticated human | View containers on the map overview (`/CityPlanning/`) |
| Camp lead (own camp) | Create, edit, delete containers for their camp any time; place / clear / annotate placements only while the placement phase is open |
| CampsAdmin role | All camp lead capabilities on every camp's containers. Placement phase toggle |
| City-planning team member (team slug: `city-planning`) | Same as CampsAdmin on containers |

## Invariants

- Admin, Camps Admin and the City Planning team manage the inventory and place department containers. A camp's leads may manage their own containers and photos. The camp and event forms preserve the stored owner and number.
- Placement writes (place / clear / annotate) for barrio leads are gated by `CityPlanningSettings.IsContainerPlacementOpen`; container CRUD is not phase-gated (`ContainerOperation.Manage` vs `.Place`). Map Admins are never gated.
- `Container` is year-agnostic; `ContainerPlacement` carries the event. There is no `Year` column on `containers`.
- `ContainerPlacement.LocationGeoJson` stores a GeoJSON Feature whose Polygon is the container footprint (20 ft container: 6 m × 2.4 m body plus a door triangle whose tip marks the door bearing — a 7-vertex ring built client-side with Turf.js, tip at vertex index 4) and whose `properties` must carry `center_lng`, `center_lat`, `rotation_degrees` (presence enforced by `Service.SavePlacementAsync`; `CityPlanningApiController` only maps the refusal to 422). Rotation deliberately lives inside the Feature — there is no separate rotation column — so the client rebuilds the drag/rotate handle state without re-deriving orientation from vertex geometry.
- A container holds **at most 5 images**, counting the legacy column-backed one. `Service.ValidateImageCount` rejects anything over that on create and on update (removals in the same request free room first).
- Every container create/edit POST carries `[RequestSizeLimit(55 MB)]` for five 10 MB images plus multipart overhead, including the inventory form.
- Image storage uses the shared `IFileStorage`; gallery and placement images are saved by the same `SaveImageAsync` helper under `wwwroot/uploads/containers/{containerId}/{guid}.{ext}` — the kinds are distinguished by which row holds the key (`container_images.StoragePath`, the legacy `containers.ImageStoragePath`, or `ContainerPlacement.PlacementImageStoragePath`), not by a filename prefix.
- Nonblank placement notes are limited to 5,000 characters by the service before any image upload/removal or metadata change. Oversized text returns the existing typed refusal shape with a localized message; exactly 5,000 characters are accepted, and whitespace-only text still clears the notes.
- Uploaded image display names are reduced to their basename and limited to 256 characters before persistence; the original client path is never stored, and an overlong name is rejected before a database write.
- **The gallery is one uniform list.** `ContainerDto.Images` carries image metadata without display ordering. Each image carries `SortOrder`; the legacy image (if any, as `Guid.Empty`) receives `int.MinValue`, so rendering it by position keeps it first. The card selects the lowest-position cover, and the edit gallery and carousel sort by position. Callers add, remove and render one list; nothing outside `Service.ToDto` and `Service.UpdateAsync` knows the legacy columns exist.
- **DTOs are the display shape.** `ContainerDto` and `ContainerPlacementDto` are what the two host pages render; `ContainerPlacementDto.PlacementImageUrl` is a URL (leading `/`), not the storage key the entity holds, and `IsPlaced` / `HasPlacementInfo` are computed on the record. There is no view-model copy layer between the service and the card partials.
- The service checks its caller itself: `ContainersCaller` holds the rules, and every write (create, update, delete, place, clear, annotate) calls it before touching data; anonymous and system callers are denied. `ContainerAuthorizationHandler` + `ContainerOperationRequirement` are a thin adapter over the same rules for views (lead branch derives lead status via LINQ over `ICampService.GetCampsForEventAsync`, matching the resource's `CampId` and a `Season.IsLead(userId)` on the season of the target placement event, falling back to the active event from `ISettingsService.GetActiveEventSettings` when the target omits it, and denying when there is no active event).
- Deleting a container deletes all its `ContainerPlacement` rows in the same transaction.

## Negative Access Rules

- Camp leads cannot access inventory administration, change registration numbers, transfer ownership or manage department containers. Department membership grants no container access.

- Camp leads **cannot** manage another camp's containers — `ContainersCaller` verifies the user leads a season of the container's `CampId` (via `ICampService.GetCampsForEventAsync` + `Season.IsLead`).
- Barrio leads **cannot** place, clear, or annotate placements when the placement phase is closed for the requested placement event (`IsContainerPlacementOpen == false`), or unless they lead that camp in that event. All three placement mutation endpoints pass their route event to authorization. Container CRUD stays available to them year-round.
- Non-admins **cannot** toggle the placement phase open or closed.
- Non-admins **cannot** access `/CityPlanning/ContainerMap/{eventId}` — they get a 403 — when the placement phase is closed or they lead no camp in that event.
- Regular authenticated humans **cannot** write any container data.

## Triggers

- Images uploaded during Create/Edit append to the gallery. An upload past the five-image cap rejects the whole write. Uploads are staged before any database write. Creation saves the container and gallery rows together; editing commits metadata, gallery additions/removals and legacy-image clearing together in one repository save. After that save commits, gallery hydration for the returned result completes independently of request cancellation. A failed upload leaves the existing container/gallery unchanged and creates no new container. A later upload failure cleans previously staged files without caller cancellation; cleanup faults are logged, all files are attempted, and the original upload failure is preserved. No pre-existing file is removed on upload failure or an uncommitted metadata failure.
- Ticking an image's "Remove" checkbox deletes its file from disk and its `container_images` row — or, for `Guid.Empty`, nulls the three legacy columns on `containers`. File cleanup follows the committed metadata write and best-effort audit attempt, attempts every distinct path without request cancellation, and logs failures without reversing the successful edit.
- Container deletion commits the container/gallery/placement removal and writes its audit before attempting gallery, legacy and every event's placement-image file cleanup. The repository returns the paths from the rows it deleted only after the database save succeeds. A failed or lost deletion acknowledgement triggers a fresh parent lookup; existing or unverifiable metadata retains files. Gallery, legacy and every event's placement paths are captured before deletion so a confirmed commit can finish cleanup without the save result. Gallery updates likewise verify legacy/gallery references after persistence and audit failures. Update and deletion share one best-effort file cleanup implementation: every distinct image path is attempted independently without request cancellation; unexpected failures are logged as errors and do not reverse the committed change.
- Placement save (`SavePlacementAsync(containerId, eventSettingsId, geoJson)`) upserts a `ContainerPlacement` row, preserving any existing notes/image. The service first validates a Polygon Feature with finite numeric center/rotation properties and nonempty, closed rings of at least four numeric positions. Center and vertex latitude must lie between −90 and 90 degrees, and longitude between −180 and 180. Invalid input returns a refusal key before any write or audit; callers cannot bypass validation.
- Placement-image replacement saves the new file before committing metadata; removal clears metadata before deleting the old file. Cleanup runs after the write and audit attempts, including their failures, and deletes only paths proven absent from persisted placement metadata, independently of request cancellation. Cleanup failures are logged and leave an orphan file, while the committed placement remains usable. An uncommitted replacement preserves the previous file; a lost acknowledgement after commit still cleans superseded files.
- Failed gallery or placement metadata writes re-read references without caller cancellation before deleting new files confirmed unlinked. A committed write or failed verification retains referenced or unverifiable uploads. Cleanup faults are logged and never replace the original write failure.
- Placement clear (`ClearPlacementAsync(containerId, eventSettingsId)`): if notes/image are absent, the row is deleted; otherwise `LocationGeoJson` is set to null and the row is preserved.

## Cross-Section Dependencies

- **Teams:** `ITeamService` resolves department owners and validates assignments. Both owner IDs are bare references. The inventory picker includes camps from all known event years and the existing owner even outside those years.

- **Audit actions:** declared on `ContainersAuditActions` (`src/Sections/Humans.Containers/ContainersAuditActions.cs`), one `AuditActionDefinition` each, written through `IAuditLogService`: `ContainerCreated`, `ContainerUpdated`, `ContainerDeleted`, `ContainerPlacementSaved`, `ContainerPlacementCleared`, `ContainerPlacementNotesUpdated`, `ContainerPlacementEventStamped` (the event-ids handover).
- **Camps:** `ICampService` — `GetCampBySlugAsync`, `GetCampsForEventAsync` — camp lookups and lead verification for authorization (lead status derived via LINQ over `GetCampsForEventAsync` + `Season.IsLead`). `Container.CampId` is a bare Guid pointing at `camps.Id`.
- **City Planning:** `ICityPlanningService` — `IsContainerPlacementOpenAsync` (placement phase gate, for the request's event or the active one from `ISettingsService`), `IsCityPlanningTeamMemberAsync` (Map Admin check). `ExportPlacementsAsGeoJsonAsync` builds the container GeoJSON export, every camp's for a Map Admin and only led camps' for a lead. The container API endpoints (prefix `api/city-planning`: `GET containers/{eventId}`, `GET containers/{eventId}/export.geojson`, `PUT containers/{id}/placement/{eventId}`, `PUT containers/{id}/placement/{eventId}/notes`, `DELETE containers/{id}/placement/{eventId}`) are hosted in `CityPlanningApiController` because the placement editing experience is a City Planning concern.
- **Settings:** `ISettingsService.GetActiveEventSettings` — the active event, for authorization when the target names no event and for the camp container page (no active event: 404). `GetAllEventSettingsAsync` — resolves a route's event and which event owns a legacy year-only placement.
- **Audit Log:** `IAuditLogService.LogAsync` on every write, under the literal entity types in `Services/ContainersAuditSubjectTypes.cs`.
- **Users:** `IUserService`, injected by `ContainerController` for `HumansControllerBase`'s current-user resolution, and by `ContainersCaller` to resolve the caller's account to its survivor.
- **Auth:** `ISystemRoleService` — `ContainersCaller` reads Admin and CampsAdmin from the caller's active roles.

## Architecture

`Service` owns camp/all/individual container reads, per-event placements, the admin overview and the gallery/placement projection it reuses after mutations. The overview returns `ContainerCampGroup` rows directly, including camps with no containers; CityPlanning owns display ordering.

**Owning services:** `Service` (`Humans.Containers.Services`)
**Owned tables:** `containers`, `container_images`, `container_placements`

- `Service` (`Humans.Containers.Services`) never imports `Microsoft.EntityFrameworkCore`.
- `IContainerRepository` / `Repository` (`Humans.Containers.Data`, `IDbContextFactory<ContainersDbContext>`) is the only code path that touches `containers`, `container_images` and `container_placements` via `DbContext`.
- **DbContext** — `ContainersDbContext` (`Data/ContainersDbContext.cs`, `internal sealed`) is the section's own per-section EF model: maps only `containers`, `container_images` and `container_placements`, with its own `__EFMigrationsHistory_Containers` table and migrations under `Data/Migrations/`. Same database and connection as every other section context — the split partitions the EF model, not the database.
- Images are written through the shared `IFileStorage` under the `uploads/containers/` key prefix (`memory/architecture/one-ifilestorage`). There is no container-specific storage interface.
- **Decorator decision — no caching decorator.** Small dataset, admin/lead facing, low write frequency.
- DI: `Section.Register` (project root, discovered by Shell) registers `IContainerRepository` (Singleton), `ContainersCaller` and `IContainerService` (Scoped) and `ContainerAuthorizationHandler`. Nothing is added to Shell.
- **`Contracts/` is a folder, not a project.** Every consumer outside the section — `CityPlanningController` and `CityPlanningApiController` — sits in `Humans.CityPlanning`, which references this project directly, so no downward carve is needed. The reverse edge is the leaf only: this project references `Humans.CityPlanning.Contracts` (the authorization handler and the list page gate on the placement phase), and that leaf references `Humans.Base` alone, so the pair stays acyclic. The folder is unusually wide for the same reason: City Planning drives container CRUD from its own controllers and views, so the service interface, its DTOs, the authorization requirement/target, the form model and the card model are all cross-section surface. Narrowing it means moving the `/CityPlanning/BarrioMap/Admin/Containers` pages into this section, a URL change.
- **The camp index model stays internal.** `ContainerIndexViewModel` lives under `Models/` and is used only by `ContainerController` and `Views/Container/Index`. City Planning uses its own index model; the shared form/card models and service DTOs remain public. Rendering, model fields, authorization and mutation behavior are unchanged.
- **Shared card partials live here.** `Views/Shared/_ContainerCardRow.cshtml`, `_ContainerCardModals.cshtml` and `_ContainerFormFields.cshtml` are rendered by both this section's `Container/Index` and City Planning's `CityPlanning/Containers`, over `ContainerCardModel` (the DTOs plus the host's form routing). They stay in the section rather than in Base precisely so they can localize from `ContainersResource`; a Base partial cannot see a section's resource set and would have to take every label in on its model.
- **Resources.** The `Containers_*` keys, including `Containers_Map*`, are all in `ContainersResource` — the map page is City Planning's URL over Containers' data, so the vocabulary stays in this set. `Humans.CityPlanning`'s `_ViewImports` binds an `IStringLocalizer<ContainersResource>` alongside its own, so which set a key comes from is visible at the call site. `ContainerController` injects the same localizer for its flash messages. Writes return `ContainerMutationResult<T>` — a DTO or a refusal key and arguments — which host controllers localize; dependency faults propagate. Form annotations use the shared validation localizer.
- **Audit discriminators are literals** (`Services/ContainersAuditSubjectTypes.cs`), not `nameof`. `Camp` in particular is not nameable from this assembly.
