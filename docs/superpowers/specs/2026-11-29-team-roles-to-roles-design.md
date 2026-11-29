# Moving team roles into Roles — design

Status: draft for Peter's review. Nothing here is built.

## Problem

The Roles section shipped on 2026-11-21 beside Teams' old roles. In production the new roles are empty; every real role and its holders still sit in `team_role_definitions` / `team_role_assignments`. The Roles doc says departments move over "by hand". We want one reviewed, audited move instead, and then to delete the old roles from Teams.

Two things in the current build are wrong and get fixed on the way:

- **Roles depends on Teams.** It references `Teams.Contracts` for `RolePeriod`, `SlotPriority` and the `ITeamRolesPart` slot. Roles must not know Teams exists.
- **The coordinator is a flag, not a permission.** `Role.IsCoordinator` and `Holding.IsCoordinator` are a second authority mechanism beside the permission list, and "coordinator" is a Teams idea living in Roles and Permissions.

## Rules this design holds to

- Roles never reads Teams. Teams pushes its roles into Roles; Teams already references Roles (`IRoleWrite.RemoveAsync`, `IRoleOwner`).
- No data mutation in an EF migration and no unattended backfill. Moves go through `ISectionDataMigrations` on `/Debug/DataMigrations`: every row reviewed, Apply, audit entry.
- Authority is a permission, asked of Permissions. Nothing new reads `TeamMember.Role == Coordinator`.
- Nobody who holds a role today loses it.

## What exists today

| | Old (Teams) | New (Roles) |
|---|---|---|
| Role | `TeamRoleDefinition`: name, description, slot count, priorities, sort order, period, estimated hours, public, `IsManagement` | `Role`: the same fields plus owner, slug, custom slug, permission keys, `IsCoordinator` |
| Holder | `TeamRoleAssignment` → `TeamMember` → user, with slot index | `RoleAssignment` → user, with slot |
| Authority | `IsManagement` holders become `TeamMember.Role = Coordinator`; Teams' temporary permission source reports them as coordinator | Holders of the `IsCoordinator` role are reported as coordinator; other roles grant their listed keys |

Old roles carry no narrow grants: a role either is the management role (everything) or grants nothing. So the mapping needs no guessing.

Permissions declared on the Team owner kind today: `Teams.Manage`, `Teams.EarlyEntry`, `Shifts.Manage`, `Shifts.Approve`, `Budget.Edit`, `Expenses.Endorse`, `Google.ManageResources`, `Store.TeamOrders`, `Tasks.Manage`. `Budget.Edit`, `Google.ManageResources` and `Store.TeamOrders` are top-level only, which is why a sub-team manager doesn't get them.

## Design

### 1. Roles stops depending on Teams

- `RolePeriod` and `SlotPriority` move to Roles' contracts. They describe roles, not teams. Teams' old role code reads them from Roles until it is deleted.
- `ITeamRolesPart` and `TeamRolesCardViewComponent` go. Roles publishes one roles card for any `Owner`; the team page renders it for `Owner(Team, id)`.
- Roles drops its `Teams.Contracts` project reference. An architecture/analyzer check keeps it out.

### 2. Coordinator becomes a permission

- Teams declares **`Teams.Coordinate`** on the Team owner kind. A coordinator role is an ordinary role whose permission list contains it.
- `Role.IsCoordinator` and `Holding.IsCoordinator` are removed. A holding is an owner plus keys. Permissions loses its "coordinator holds everything" rule.
- Roles declares **`Roles.Manage`**: may manage the owner's roles. Today the flag answers that.
- "Who is the coordinator" — the who-to-talk-to list, the Coordinators system team, badges — becomes "who holds `Teams.Coordinate` on this team".
- The "at most one coordinator role per owner" rule disappears.
- Roles created since 2026-11-21 with `IsCoordinator` set are converted by a Roles data migration (`roles.coordinator-flag-to-permission`) before the column is dropped.

**Open, deferred (decide before building this step): how `Teams.Coordinate` carries the other permissions.** Permissions are flat today. Options:

| | How | Trade-off |
|---|---|---|
| Macro (recommended) | `Teams.Coordinate` is declared as including every permission of its owner kind | Nothing to maintain; no per-permission opt-out |
| Fixed list | Each permission declares "included in `Teams.Coordinate`" | Explicit, can opt out; every section must remember the line |
| Explicit keys | A coordinator role has every box ticked | A new permission reaches no coordinator until every team's role is edited |

A `Teams.*` name wildcard does not work: keys are named after the section that checks them (`Shifts.Manage`), not after Teams.

### 3. The move: `teams.move-roles`

Owned by Teams, registered through `ISectionDataMigrations`.

- **Reads** Teams' own role tables.
- **Writes** through one new `IRoleWrite` method (approved by Peter): an import taking the owner, the role's fields and its holders by user id and slot. Roles creates the role, seats the holders and audits each. Temporary: the retirement PR deletes it.
- **Mapping:** fields copy one for one. `IsManagement` → the role carries `Teams.Coordinate`. Every other role gets an empty permission list. Slot numbers, slot priorities and vacant slots are kept.
- **Idempotent** on (owner, role name ignoring case): a role already recreated by hand gets only its missing holders. A second Apply finds nothing.
- **Review screen** lists every (team, role, person) row. Rows that will not move are listed with the reason, never dropped silently:
  - role on a system team (membership is computed; Roles refuses these owners)
  - role on an inactive team
  - holder whose account is tombstoned
- **Done** means every movable old holder sits in the matching new role. Teams checks that through `IRoleService` — Teams reading Roles is the allowed direction.

Narrow grants ("Shift planner gets `Shifts.Manage`") are new capability, not migrated. Coordinators tick them on the role's edit form afterwards.

### 4. Retiring the old roles

After production's `/api/data-migrations` reports `teams.move-roles` done:

- Delete from Teams: `/Teams/{slug}/Roles/*`, the old roster card, role CRUD in `TeamService` / `TeamRepository`, the temporary permission source, `RoleDefinitions`, `ManagementRoleHolderUserIds` and the role snapshots in `Teams.Contracts`, the migration itself and the `IRoleWrite` import.
- Shifts' `WorkloadService` reads role hours from `IRoleService`.
- The system-team sync sets `TeamMember.Role` from the holders of `Teams.Coordinate` instead of from management assignments, so the existing coordinator reads keep working.
- A later PR drops `team_role_definitions` and `team_role_assignments` (destructive drop, needs Peter's approval).

### 5. Later: the coordinator column goes

These read `TeamMember.Role == Coordinator` directly rather than asking Permissions: Consent, Guide, Users (contact-field visibility, profile view, profile badges), Shifts (signup notifications, coordinator activity, profile shifts), Teams (message options, page composition, Coordinators system team). Each moves to a permission check or a Roles read; then `TeamMember.Role` and `TeamCoordinatorAccess` are deleted. Recorded as debt, burned down separately.

## Order of work

1. Roles stops depending on Teams (step 1).
2. Coordinator becomes a permission (step 2) — needs the deferred decision.
3. `IRoleWrite` import + `teams.move-roles`. Apply on QA, then production.
4. Retirement PR.
5. Drop PR.
6. Coordinator-column burn-down.

Steps 1–3 can share a PR or split; 4 and 5 wait on production.

## Open questions

1. **How `Teams.Coordinate` carries the other permissions** (step 2 table). Deferred.
2. **Who may hand out `Teams.Coordinate`.** Today anyone managing a team can fill its management role; in Roles only Admin and RolesAdmin fill a coordinator role. Without the flag the rule needs restating. Candidate: you may put a permission on a role, or fill a role carrying it, only if you hold that permission there yourself — which lets coordinators appoint co-coordinators. Or keep `Teams.Coordinate` admin-only.
3. **Drift between Apply and retirement.** Both role UIs are live in that window; a removal in the old UI doesn't reach the new one. Options: keep the window short and re-run Apply before retirement, or make the old role pages read-only for a team once its roles have moved.
4. **Sub-team managers.** A manager becomes the holder of `Teams.Coordinate` on the sub-team. Top-level-only permissions don't count there, matching today. Confirm nothing else distinguishes "manager" from "coordinator" beyond the Coordinators system team (departments only).
5. **Camps.** Camps has its own `CampRoleDefinition` / `CampRoleAssignment` and is "next" as an owner kind. Out of scope here; the import method and the roles card should not assume Team.

## Things to check during review

- Is any authority in the old world attached to a non-management role by name or id (hardcoded role names, early-entry roles, Google group membership by role)?
- Does anything outside Teams hold a `team_role_definitions` id (audit targets, notifications, links)? New roles get new ids and slug links.
- Old audit history stays in place under Teams' audit actions; the move writes new Roles audit entries.
- GDPR: export and erasure for roles already live in Roles; Teams' role export lines go at retirement.
- Demo story: `TeamsDemoStory` seeds old roles today and must seed through Roles after retirement.
