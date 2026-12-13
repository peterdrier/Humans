# Copy Last Event's Shifts Implementation Plan

> **Historical proposal · checked 2026-12-12.** The Admin copy page exists. Select an earlier event explicitly, even when the most recent event comes first. See [Shifts](../../../src/Sections/Humans.Shifts/Docs/Shifts.md). Unchecked tasks record the original plan. Reconcile remaining work with the current issue before starting.

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** An Admin copies every active team's rotas and shifts from a past event into the active event as hidden drafts, and each team's coordinators are told.

**Architecture:** A new `CopyEventRotasAsync` on the internal `ShiftManagementService` reads the source event's rotas from the rota cache, builds new `Rota`/`Shift` entities and saves them through one new repository method; `CachingShiftService` wraps it and refreshes the new rotas. The coordinator notice helper in `ShiftSignupService` gains an action URL and is reached through a new internal `IShiftSignupService` method. A new Admin-only controller and page at `/Shifts/Admin/Copy` drive it.

**Tech Stack:** .NET 10, ASP.NET Core MVC, EF Core (Shifts' own DbContext), NodaTime, xUnit + NSubstitute.

**Spec:** `docs/superpowers/specs/2026-12-06-shifts-copy-event-design.md`

## Global Constraints

- Before any dotnet command: `export DOTNET_ROOT=~/.dotnet PATH=~/.dotnet:$PATH DOTNET_CLI_TELEMETRY_OPTOUT=1`; always `-v quiet`.
- Copied rotas: `IsVisibleToVolunteers = false`.
- Never copied: signups, signup blocks, availability, day-offs, camp set-up markers, `IsShiftBrowsingOpen`.
- A team is skipped if it is inactive or already has any rota in the target event.
- A shift is dropped if its `DayOffset` is outside `GetRotaDayOffsetBounds(rota.Period, targetCalendar)`.
- Knob row: created from the source's four `SubPeriod*Start` values only when the target has none.
- Page and POST: `[Authorize(Policy = PolicyNames.AdminOnly)]`. Admin page — no localization keys.
- Notice copy is user-facing: keys in all 7 cultures (en, es, de, it, fr, ca, nl).
- No new public (Contracts) surface, no migration.
- Test names `Method_Condition_Result`, ≤10 words, no "And" (HUM0043).
- Comments only for why/warning/contract.

## Review Focus

1. Source event = target event (Admin picks the active event as source) → refuse, nothing written. Test in Task 2.
2. Target event not active / no active event → refuse with a message, nothing written. Test in Task 2.
3. Source rota on a system team or a team missing from Teams → skipped as inactive, not thrown. Test in Task 2.
4. Shift with signups in the source → copy has zero signups (proves no personal data). Test in Task 2.
5. Notice failure for one team → copy and audit still stand; other teams still notified. Test in Task 3.

---

### Task 1: Repository bulk insert

**Files:**
- Modify: `src/Sections/Humans.Shifts/Data/ShiftRepository.cs` (+ its `IShiftManagementRepository` interface)
- Test: `tests/Humans.Shifts.Tests/Data/ShiftRepositoryAddRotasTests.cs` (or the existing repository test file if one exists)

**Interfaces:**
- Produces: `Task AddRotasAsync(IReadOnlyList<(Rota Rota, IReadOnlyList<Guid> TagIds)> rotas, CancellationToken ct = default)` — adds each rota with its `Shifts` collection, attaches tags by id from the same context, one `SaveChangesAsync`.

- [ ] **Step 1: Failing test** `AddRotasAsync_RotaWithShiftsAndTag_PersistsAll`: one rota with two shifts and one existing tag id → reloading via `GetRotaRowsAsync([id])` returns 1 rota, 2 shifts, tag present.
- [ ] **Step 2:** Run `dotnet test tests/Humans.Shifts.Tests -v quiet --filter AddRotasAsync` → FAIL (method missing).
- [ ] **Step 3:** Implement as above.
- [ ] **Step 4:** Re-run → PASS.
- [ ] **Step 5:** Commit `Shifts: repository bulk-adds rotas with shifts and tags`.

### Task 2: Copy step in ShiftManagementService

**Files:**
- Modify: `src/Sections/Humans.Shifts/Services/IShiftManagement.cs`, `Services/ShiftManagementService.cs`, `Services/CachingShiftService.cs`, `ShiftsAuditActions.cs`
- Create: `src/Sections/Humans.Shifts/Services/Dtos/RotaCopyResult.cs`
- Test: `tests/Humans.Shifts.Tests/Services/ShiftManagementCopyEventTests.cs`; add `"ShiftsCopiedFromEvent"` to `tests/Humans.Web.Tests/Infrastructure/AuditActionNameStabilityTests.cs`

**Interfaces:**
- Consumes: `AddRotasAsync` (Task 1); `IShiftRotaRows.GetRotaRowsAsync`; `GetRotaDayOffsetBounds`; `calendarResolver.GetAsync` / `GetActiveAsync`; `TeamService.GetTeamsAsync`.
- Produces:
  - `Task<RotaCopyResult> CopyEventRotasAsync(Guid sourceEventId, Guid actorUserId, CancellationToken ct = default)` on `IShiftManagement` (target = active event).
  - `internal sealed record RotaCopyResult(string? Refusal, IReadOnlyList<TeamCopyOutcome> Teams, IReadOnlyList<DroppedShift> Dropped)` with `IReadOnlyList<Guid> CreatedRotaIds`.
  - `internal sealed record TeamCopyOutcome(Guid TeamId, string TeamName, string TeamSlug, TeamCopyStatus Status, int Rotas, int Shifts)`; `enum TeamCopyStatus { Copied, AlreadyHasRotas, Inactive }`.
  - `internal sealed record DroppedShift(string TeamName, string RotaName, int DayOffset)`.
  - `ShiftsAuditActions.ShiftsCopiedFromEvent = new("ShiftsCopiedFromEvent", AuditKept.Forever)`.
  - `CachingShiftService.CopyEventRotasAsync` → `WriteAsync(..., () => result.CreatedRotaIds)` (capture pattern as in `CreateRotaAsync(CreateRotaInput)`).

Behaviour: refuse (`Refusal` set, nothing written) when no active event, source not found, or source = target. Group source rotas by team; inactive/system/missing team → `Inactive`; team with any rota in target → `AlreadyHasRotas`; else copy each rota (fields per spec, new ids, `CreatedAt/UpdatedAt = now`, hidden) and each in-bounds shift; out-of-bounds → `Dropped`. If target knob row missing, create it with the source's sub-period starts (new private helper next to `EnsureKnobsRowAsync`). One `AddRotasAsync` call. One audit per copied team: `"Copied {r} rotas and {s} shifts from {source} to {target}"`, entity `nameof(Rota)`, entity id = team id, actor.

- [ ] **Step 1: Failing tests** (harness: copy `ShiftManagementServiceTests` setup; seed two calendars in `Calendars`, source active=false, target active=true):
  - `CopyEventRotas_SourceRota_KeepsDayOffsetsInTarget`
  - `CopyEventRotas_CopiedRota_IsHiddenFromVolunteers`
  - `CopyEventRotas_SourceTags_AreCopied`
  - `CopyEventRotas_SourceSignups_AreNotCopied`
  - `CopyEventRotas_InactiveTeam_IsSkipped`
  - `CopyEventRotas_SystemTeam_IsSkippedAsInactive`
  - `CopyEventRotas_TeamWithTargetRotas_IsSkipped`
  - `CopyEventRotas_ShiftOutsideRotaPeriod_IsDroppedAndReported` (target `EventEndOffset` 4, source Event shift at day 5)
  - `CopyEventRotas_MissingKnobRow_CopiesSourceSubPeriods`
  - `CopyEventRotas_ExistingKnobRow_IsLeftUnchanged`
  - `CopyEventRotas_SourceIsTarget_RefusesWithoutWriting`
  - `CopyEventRotas_NoActiveEvent_RefusesWithoutWriting`
  - `CopyEventRotas_CopiedTeam_WritesOneAuditEntry`
- [ ] **Step 2:** Run `--filter CopyEventRotas` → FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run `--filter CopyEventRotas` and the stability test → PASS.
- [ ] **Step 5:** Commit `Shifts: copy a past event's rotas into the active event`.

### Task 3: "Shifts ready" coordinator notice

**Files:**
- Modify: `Services/ShiftSignupService.cs`, `Services/IShiftSignupService.cs`, `Services/CachingShiftService.cs` (pass-through), `ShiftsNotificationSources.cs`, `Services/ShiftManagementService.cs`, all 7 `ShiftsResource*.resx`
- Test: `tests/Humans.Shifts.Tests/Services/ShiftSignupServiceShiftsReadyTests.cs`; extend Task 2's test file

**Interfaces:**
- Consumes: `RotaCopyResult` (Task 2).
- Produces:
  - `SendCoordinatorNoticeAsync` gains `string actionUrl`; existing callers pass `$"/Shifts?departmentId={teamId}"` (behaviour unchanged).
  - `IShiftSignupService.NotifyShiftsReadyAsync(IReadOnlyList<TeamCopyOutcome> copied, string eventName)` — one notice per team, `ShiftsNotificationSources.ShiftsReady = new("ShiftsReady", MessageCategory.VolunteerUpdates, NotificationInboxGroup.Shifts)`, `NotificationClass.Actionable`, `NotificationPriority.Normal`, action `/Teams/{slug}/Shifts`. A failure for one team is logged and the loop continues.
  - `ShiftManagementService.CopyEventRotasAsync` calls it (resolved lazily via `serviceProvider`, like `Permissions`) after the save and audits, for `Status == Copied` teams; exceptions are caught and logged.
- Resource keys: `Shifts_Notification_ShiftsReadyTitle` = "Your shifts for {0} are ready to review"; `Shifts_Notification_ShiftsReadyBody` = "Last year's rotas were copied and are hidden from volunteers. Adjust them, then press Show to publish."; `Shifts_Notification_ReviewShifts` = "Review shifts". Translate into es, de, it, fr, ca, nl.

- [ ] **Step 1: Failing tests:**
  - `NotifyShiftsReady_CopiedTeam_NotifiesItsCoordinators` (asserts recipients = team coordinators, action URL `/Teams/{slug}/Shifts`)
  - `NotifyShiftsReady_OneTeamFails_OtherTeamsStillNotified`
  - `CopyEventRotas_NoticeThrows_CopyStillSaved`
- [ ] **Step 2:** Run → FAIL.
- [ ] **Step 3:** Implement; add resx keys in all 7 cultures.
- [ ] **Step 4:** Run `dotnet test tests/Humans.Shifts.Tests -v quiet` (whole project: existing notice tests and resx parity) → PASS.
- [ ] **Step 5:** Commit `Shifts: tell coordinators their copied shifts are ready`.

### Task 4: Admin page, reminder, docs

**Files:**
- Create: `src/Sections/Humans.Shifts/Controllers/ShiftCopyAdminController.cs`, `Views/ShiftCopyAdmin/Index.cshtml`, `Models/ShiftCopyViewModel.cs`
- Modify: `Views/ShiftDashboard/Index.cshtml` (reminder), `Docs/Shifts.md`, `docs/architecture/authorization.md` if it lists Shifts routes
- Test: `tests/Humans.Web.Tests/Authorization/EndpointAuthorizationTests.cs`; `tests/Humans.Shifts.Tests/Controllers/ShiftCopyAdminControllerTests.cs`

**Interfaces:**
- Consumes: `IShiftManagement.CopyEventRotasAsync`, `GetDepartmentsWithRotasAsync`, `GetRotasByDepartmentAsync`; `ISettingsService.GetAllEventSettingsAsync` via the existing resolver/settings path.
- Produces: `[Route("Shifts/Admin/Copy")] [Authorize(Policy = PolicyNames.AdminOnly)]` with `GET ""` → `Index` and `POST ""` (`[ValidateAntiForgeryToken]`, form field `sourceEventId`) → runs copy, stores result in TempData-free view (re-render Index with `RotaCopyResult`).

View model: source options (past events, default = latest whose gate opening is before the active event's), last result (if any), and per-team rows "N of M rotas published" for the active event (published = `IsVisibleToVolunteers`). Reminder on the Shifts dashboard, inside `authorize-policy="@PolicyNames.AdminOnly"`, shown when the active event has no rotas, linking to `/Shifts/Admin/Copy`. English-only text (admin page).

- [ ] **Step 1: Failing tests:**
  - EndpointAuthorizationTests rows: both actions → `PolicyNames.AdminOnly`.
  - `Index_ActiveEvent_DefaultsToLatestPastEvent`
  - `Index_TeamRotas_CountsPublishedOfTotal`
  - `Copy_Post_RendersResultFromService`
- [ ] **Step 2:** Run → FAIL.
- [ ] **Step 3:** Implement controller (translation only), view (follow `docs/design/DESIGN.md`, same layout as `ShiftWorkloadAdmin/Index`), reminder; update `Shifts.md` (route table, invariants: hidden copies, skip rules, rota-period drop, no personal data, notice, audit).
- [ ] **Step 4:** Run `dotnet test tests/Humans.Shifts.Tests -v quiet` and `dotnet test tests/Humans.Web.Tests -v quiet` → PASS.
- [ ] **Step 5:** Run the app locally, seed demo, log in as admin, copy, screenshot the page at desktop and phone width; log in as shifts-admin and board and confirm 403.
- [ ] **Step 6:** Commit `Shifts: admin page to copy last event's shifts`; push; open PR to peterdrier/Humans main referencing nobodies-collective/Humans#1312.
