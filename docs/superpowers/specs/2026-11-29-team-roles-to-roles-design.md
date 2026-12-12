# Moving team roles into Roles — design

> **Historical proposal · checked 2026-12-12.** [Teams](../../../src/Sections/Humans.Teams/Section.cs) registers `teams.move-roles`. [Tests](../../../tests/Humans.Teams.Tests/Services/TeamRoleMoveTests.cs) cover repeat application. Verify completion separately for each deployment and retain the [upgrade path](../../architecture/database-changes.md#other-deployments).

Status: design agreed with Peter 2026-11-29. Nothing here is built. Revised 2026-11-29 after review (cut back on Peter's instruction: nothing new in Permissions, no new permissions, no new hooks; then tightened against the codebase for card visibility, Step 2 read/UI sites, dev seeding, migration edge cases, and PR #2805 retirement).

## Problem

The Roles section shipped on 2026-11-21 beside Teams' old roles. In production the new roles are empty; every real role and its holders still sit in `team_role_definitions` / `team_role_assignments`. The Roles doc says departments move over "by hand". We want one reviewed, audited move instead, and then to delete the old roles from Teams.

One thing in the current build is wrong and gets fixed on the way: **Roles depends on Teams.** It references `Teams.Contracts` for `RolePeriod`, `SlotPriority`, `TeamOwner.Kind` and the `ITeamRolesPart` slot. Roles must not know Teams exists.

## Rules this design holds to

- Roles and Permissions work as they do today. The coordinator role stays a flag (`Role.IsCoordinator`); Admin and RolesAdmin set it up and fill it; its holders manage the other roles.
- Roles never reads Teams. Teams pushes its roles into Roles; Teams already references Roles (`IRoleWrite.RemoveAsync`, `IRoleOwner`).
- No data mutation in an EF migration and no unattended backfill. The move goes through `ISectionDataMigrations` on `/Debug/DataMigrations`: every row reviewed, Apply, audit entry.
- Nobody who holds a role today loses it.
- A role is in the old tables or in Roles, never both.
- Retiring and dropping follow `docs/architecture/database-changes.md` (PR #2805): other deployments must have moved too.

## What exists today

| | Old (Teams) | New (Roles) |
|---|---|---|
| Role | `TeamRoleDefinition`: name, description, slot count, priorities, sort order, period, estimated hours, public, `IsManagement` | `Role`: the same fields plus owner, slug, custom slug, permission keys, `IsCoordinator` |
| Holder | `TeamRoleAssignment` → `TeamMember` → user, with slot index | `RoleAssignment` → user, with slot |
| Authority | Filling or emptying the `IsManagement` role sets `TeamMember.Role` at once; the system-team sync repairs it. Teams' temporary permission source reports coordinators | Holders of the `IsCoordinator` role hold everything; other roles grant their listed keys |

Old roles carry no narrow grants: a role either is the management role (everything) or grants nothing. At most one management role per team, the same as one coordinator role per owner. Names are unique per team ignoring case and the field lengths match Roles (checked in code). Old roles have no slugs.

## Design

### 1. Roles stops depending on Teams

- Roles gets its own `RolePeriod` and `SlotPriority` in its contracts, and `Humans.Roles/Section.cs` registers their `EnumBadgeMap` rows (with a `RolesBadgeRowsTests` matching `TeamsBadgeRowsTests`; the map keys on runtime enum type, so without this `<status-badge>` in Roles falls back to `bg-secondary` with warnings). `SharedResource`'s `Enum_RolePeriod_*` and `Enum_SlotPriority_*` keys stay: lookup is by enum type name, not namespace. The copies in `Teams.Contracts` stay for now: the old role snapshot there uses both, and `Teams.Contracts` cannot reference Roles (Roles → Auth → `Teams.Contracts` would be a circle). Files importing both contracts namespaces (`Teams` services/tests, `WorkloadService`) qualify or alias `RolePeriod`/`SlotPriority` to avoid `CS0104`. The move maps one to the other. Tasks and Backdoor keep using the `Teams.Contracts` `SlotPriority` for task priority; this design does not touch them.
- `ITeamRolesPart` and `TeamRolesCardArgs` go; `TeamRolesCardViewComponent` (and `Views/Shared/Components/TeamRolesCard`) is renamed to internal `RolesCardViewComponent` (it injects `internal IRoleManagementService`, so making the component class `public` would fail `CS0051` or force new surface on `IRoleService`; `SectionViewComponentFeatureProvider` already discovers internal section view components). `Humans.Roles.Contracts` publishes `RolesCard` (`Component` returning `typeof(RolesCardViewComponent)`) and `RolesCardArgs(Owner Owner)`; the team page invokes `Component.InvokeAsync(RolesCard.Component, new RolesCardArgs(TeamOwner.Of(id)))` (Teams already references Roles). Extend `ViewComponentSlotContractTests` (or add a test in `Humans.Web.Tests`) so `RolesCardArgs(Owner)` binding is verified alongside `ISectionContribution` seams.
- Roles drops its direct `Teams.Contracts` project reference (note `Teams.Contracts` remains transitive via `Roles → Auth → Teams.Contracts`, so "Roles never reads Teams" rests on review/convention) and updates `dependency-graph.md`, `Roles.md`, and `Teams.md`.

### 2. The move: `teams.move-roles`

Owned by Teams, registered through `ISectionDataMigrations`.

- **Reads** Teams' own role tables.
- **Writes** through one new `IRoleWrite` method (approved by Peter): an import taking the owner, the role's id and fields, its holders by `(userId, slot, assignedAt)`, and a nullable/system actor (ready for PR #2805's headless startup runs without a second contract change). Roles pads `Priorities` to `SlotCount` with `SlotPriority.None` (matching `RoleService.Apply`, since `RolesController` indexes `Priorities[slot]` unguarded while old rows default to `''`), preserves each holder's `AssignedAt` (used by GDPR export), persists the role and all its holders in a single `RolesDbContext` save, and audits each.
- **Mapping:** fields copy one for one. The new role keeps the old role's id, so its audit history stays joinable by id (old entries use subject type `TeamRoleDefinition`, new ones `Role`). `IsManagement` → `IsCoordinator`. Every role gets an empty permission list. For newly created roles, slot numbers, slot priorities (padded) and vacant slots are kept.
- **A role moves once.** After a role and its holders have landed in Roles, Apply deletes that role's rows from the old tables. The old tables then hold only what is still to move. Later edits on the new pages are never undone by a second Apply, and "done" stays done.
- **Crash-safe retry & hand-made roles:** match by `Id` first — if a role with the old `Id` already exists in Roles, treat it as already landed and only delete the old rows (so a rename or unassign in Roles between a crash and retry never hits a duplicate PK or re-seats an unassigned holder). Otherwise, if a role was recreated by hand under a different `Id` (same owner, same name ignoring case), seat only its missing holders into any free slots, then delete the old rows.
- **Review screen** lists every `(team, role, person)` row to move, plus one row (e.g. `(vacant)`) for roles with zero filled slots so empty roles are reviewed and counted toward Done. A row that cannot move yet stays in the list with the reason, and Apply skips it:
  - the role's name gives no link, or the same link as another old role on the team ("Shift lead" / "Shift-lead"), or collides with an existing hand-made role's `Slug` or `CustomSlug` under a different name: rename the old role (or change the hand-made role's slug)
  - a hand-made role with the same name has too few free slots for the missing holders, or differs on `IsCoordinator` or `IsPublic`: fix the new role
  - the team already has a hand-made coordinator role under a different name than the old management role: reconcile on the new page
- **Stale and merged holders:** assignments whose `TeamMember.LeftAt != null` (possible on a previously deactivated/reactivated team since `GetAllRoleDefinitionsByTeamAsync` does not filter `LeftAt` and deactivation leaves assignments behind) are skipped rather than seating a former member. Archived/merged holder user ids are resolved via `IUserService.GetUserInfoAsync` and deduplicated per role so two merged accounts don't collide on `(RoleId, UserId)`. A holder whose account is tombstoned is not seated; the role still moves.
- Roles on system teams and inactive teams are not moved and not listed: Roles takes neither owner. They stay in the old tables until the drop PR, which lists them.
- **Done** means nothing is left in the list (once PR #2805 Phase 3 splits `BlockedRows` from `PendingRows`, skipped rows move to `BlockedRows`).

**What must change in the same release**, because moved roles leave the old tables:

- The system-team sync sets `TeamMember.Role` to Coordinator when the person holds an old management assignment or sits in the team's coordinator role in Roles (read through `IRoleService`, filtered to `Owner.Kind == TeamOwner.Kind && IsCoordinator`). Without this the sync would demote every moved coordinator.
- Teams' temporary permission source counts old management-role holders only, not the column. Moved coordinators get their rights from Roles' own source, so removing one on the new page removes the rights at once.
- **Dev and demo seeding (`IRoleSeeding`):** `DevPersonaSeeder` currently grants both the Coordinator persona (`EnsureCoordinatorTeamsAsync`) and the City Planning persona (`EnsureCityPlanningTeamAsync`) status only via `TeamMember.Role = Coordinator` (no old management role and no Roles coordinator role), so dropping the column from Teams' permission source would immediately strip their permissions in dev and PR previews. Add a small permanent `IRoleSeeding` contract in `Humans.Roles.Contracts` (mirroring `ITeamSeeding`: dev/demo seeders only, kept off `IRoleWrite`) and a `Development → Roles` reference. Update `DevPersonaSeeder` (both personas) and `TeamsDemoStory` to seed coordinator roles through `IRoleSeeding`, so dev permissions keep working and demo DBs show roles on `/Roles` without leaving pending `teams.move-roles` rows.
- Shifts' `WorkloadService` adds role hours from `IRoleService` (filtered to `Owner.Kind == TeamOwner.Kind` and active teams in `allTeams`) to the hours from the old roles still left (direct Shifts → Roles project reference; already transitive via Teams).
- The team page takes a sub-team lead's role name from the coordinator role in Roles (preserving the `IsPublic` guard so a private coordinator role name doesn't leak), falling back to the old management role.
- `/Teams/Summary` (`AdminTeamSummary.RoleSlotCount`) sums role slots from `IRoleService` plus remaining old `RoleDefinitions`, so the column does not drop to `0` after Apply.
- **Prevent split-brain writes on the old pages after Apply:** once a team has no old roles left, the Team Management sidebar's "Manage Roles" link points to `/Roles/Team/{slug}` instead of `/Teams/{slug}/Roles` (`_RosterSection.cshtml`'s link disappears automatically when old roles empty), `GET /Teams/{slug}/Roles` redirects there, and `TeamService` refuses new old-role creates, assigns, and `IsManagement` toggles once a team has moved (blocking direct POSTs, not just the GET). `/Teams/Roster` redirects to `/Roles` once no unmoved old roles remain.

Known lag: after a coordinator is added or removed on the new page, the things that read the column (badges, contact-field visibility, the Coordinators system team) follow at the next sync run. Permissions follow at once.

Narrow grants ("Shift planner gets `Shifts.Manage`") are new capability, not migrated. They are ticked on the role's edit form afterwards.

### 3. Retiring the old roles

Nothing is retired before the #2805 design is built: until then "production reports done" says nothing about other deployments. `teams.move-roles` needs services, so it is a code migration; under #2805 it runs by itself on other deployments and both the migration and its fallbacks stay until the next checkpoint.

Once #2805 is in and production's `/api/data-migrations` reports `teams.move-roles` done:

- **Pre-checkpoint cleanup (UI only):** delete `/Teams/Roster` (and the Roster button on `/Teams`), the old `_RosterSection` card, and old-role creation and assignment endpoints. Keep the temporary permission source, the sync / `WorkloadService` / `/Teams/Summary` / sub-team lead fallbacks, and a rename/delete path for any remaining unmoved old roles until the checkpoint — so on any other deployment where a blocked old management role is still sitting in the old tables, its holders never lose coordinator rights or get demoted, and an admin can still rename it to unblock the move before the checkpoint.
- **At the checkpoint (e.g. '27 cleanup):** delete `/Teams/{slug}/Roles/*`, `teams.move-roles`, the `IRoleWrite` import, the temporary permission source, all old-role fallbacks (sync, `WorkloadService`, `/Teams/Summary`, team page read Roles only), `RoleDefinitions`, `ManagementRoleHolderUserIds`, the role snapshots, `Teams.Contracts.RolePeriod` (keep `Enum_RolePeriod_*` and `Enum_SlotPriority_*` in `SharedResource`, which Roles uses), and the old role entities.

### 4. Drop

Its own destructive PR with Peter's approval, after the checkpoint: `team_role_definitions` and `team_role_assignments`. The PR lists every row still in them, and names this drop migration as `Before` on `teams.remove-governance-body-roles` (a handover declaring both role tables on #2805's branch, so `HandoverRegistrationTests` passes).

### 5. Later: the coordinator column goes

These read `TeamMember.Role == Coordinator` directly rather than asking Permissions: Consent, Guide, Users (contact-field visibility, profile view, profile badges), Shifts (signup notifications, coordinator activity, profile shifts), and Teams (message options, page composition, Coordinators system team). Each moves to a permission check or a Roles read; then `TeamMember.Role` and `TeamCoordinatorAccess` are deleted. Recorded as debt, burned down separately.

## Order of work

1. Roles stops depending on Teams (step 1).
2. `IRoleWrite` import + `IRoleSeeding` + `teams.move-roles` + the same-release changes (step 2). Apply on QA, then production.
3. UI retirement (step 3), gated on #2805; full fallback/migration retirement at the checkpoint.
4. Drop (step 4).
5. Coordinator-column burn-down (step 5), any time after 2.

Steps 1 and 2 can share a PR or split.

## New public surface

| What | Where | Why |
|---|---|---|
| Import method on `IRoleWrite` (approved) | Roles | The move; temporary; preserves `AssignedAt`, pads `Priorities`, nullable/system actor for #2805 |
| `IRoleSeeding` | Roles contracts | Dev/demo seeder surface (mirrors `ITeamSeeding`, kept off `IRoleWrite`) for `DevPersonaSeeder` and `TeamsDemoStory` |
| `RolesCard` (`Component` + `RolesCardArgs(Owner)`) | Roles contracts | Replaces `ITeamRolesPart` while keeping `RolesCardViewComponent` and `IRoleManagementService` internal |
| `RolePeriod`, `SlotPriority` | Roles contracts | Roles' own copies |
| Development → Roles project reference | Development | `DevPersonaSeeder` seeds dev coordinator roles via `IRoleSeeding` |
| Shifts → Roles project reference | Shifts | Role hours in the workload report (already transitive via Teams) |

## Decided

Peter, 2026-11-29:

1. Apply deletes a role's old rows once the role has landed in Roles.
2. Roles gets its own copies of `RolePeriod` and `SlotPriority` now.
3. Nothing new in Permissions, no new permissions, no new hooks; the coordinator flag stays.
4. Keep fallbacks until the checkpoint / '27 cleanup rather than retiring them early.

No open questions. Not in scope: Camps as an owner kind. Nothing above assumes Team.

## Things to check while building

- One change people will notice: in the old pages a coordinator can add a co-coordinator. In Roles only Admin and RolesAdmin fill the coordinator role (Peter, 2026-11-21).
- Sub-team managers: a manager becomes the holder of the sub-team's coordinator role; top-level-only permissions don't count there, matching today. The Coordinators system team counts top-level teams only. Confirm nothing else tells "manager" from "coordinator".
- Checked in review: no authority hangs on a role name; outside Teams only Shifts' workload report reads old roles; only the audit log holds old role ids (subject type changes from `TeamRoleDefinition` to `Role`, joinable by id).
- GDPR: export and erasure for roles already live in Roles; Teams' role export lines go at retirement.
- `docs/architecture/database-changes.md` currently lives on #2805's branch until #2805 merges.
