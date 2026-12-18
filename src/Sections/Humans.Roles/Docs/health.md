<!-- freshness:triggers
  src/Sections/Humans.Roles/**
  tests/Humans.Roles.Tests/**
-->

# Roles — Target Shape

The shape this section is converging on, regenerated every section-doctor run and diffed
against the previous run's copy. Not a history: what the section *should* be today.

## 1. What the section does

Teams (and later camps) have standing jobs that outlast one event: the Cantina coordinator, the
shift planner, the power lead. This section keeps those jobs, how many people each wants and how
urgently, and who is doing them. Members browse every job they may see on one board, most needed
first, and open a job to read what it involves and who to talk to. The people who run a team (its
coordinators, or the coordinators of a team above it) add, edit, fill and empty its jobs; admins
and the Roles Admin also look after each team's coordinator job, which grants every permission on
that team. A job can carry a few permissions, and it can have its own email address that reaches
exactly the people doing it.

Planners can do the same reading and planning through the assistant. Leaving a team takes a person
out of its jobs; deleting or merging an account cleans up after them.

## 2. The shapes

| Shape | Members | What the caller is asking |
|---|---|---|
| **What jobs exist, who does them?** | `IRoleService.GetRolesAsync` (other sections), `IRoleManagementService.GetVisibleRolesAsync`, `GET /Roles`, `GET /Roles/{kind}/{key}/{slug}`, `RolesCard`, MCP `roles` | Every role with its holders, filtered to what the viewer may see. |
| **May I run this team's jobs?** | `IRoleManagementService.CanManageAsync`, `GetManagedOwnersAsync`, `GetOwnersAsync`, `GET /Roles/{kind}/{key}`, `RolesManagerHandler` | Admin, RolesAdmin, or a coordinator on the owner or above. |
| **Change a job** | `CreateAsync`, `UpdateAsync`, `DeleteAsync`, the Add/Edit/Delete posts, MCP `role_manage` | Validated, authorized, audited writes. |
| **Fill or empty a slot** | `AssignAsync`, `UnassignAsync`, `IRoleWrite.RemoveAsync` | Seat or unseat a person; the owner's section is asked first. |
| **Who to talk to** | `GetContactsAsync` | Holders of the nearest coordinator role, walking up. |
| **Tell other sections** | `IPermissionSource` (holdings), `IGoogleGroupMembershipSource` (`RoleGoogleGroupSource`), `IUserDataContributor`, `IUserMerge` | Fan-outs Roles answers for Permissions, Google, GDPR and merges. |
| **One-off moves** | `IRoleWrite.ImportAsync`, `IRoleSeeding.SeedCoordinatorsAsync` | Teams' old roles moving in; dev and demo fixtures. |

## 3. Structure

```
Contracts/                 the public face: IRoleService, IRoleWrite, IRoleSeeding, IRoleOwner, RolesCard, enums, policy and system-role names
Services/RoleService.cs    every rule: visibility, management, validation, writes, audit, GDPR, merge, import, seeding
Services/CachingRoleService.cs   the decorator: holds every role, serves GetRolesAsync and holdings, clears on any write
Services/RoleGoogleGroupSource.cs   a role's email group as one more group membership source
Data/                      RolesDbContext, RoleRepository (singleton, context factory), two tables
Controllers/, Models/, Views/, ViewComponents/   /Roles pages and the owner page's card
Mcp/                       the roles and role_manage tools
Authorization/             the policy that gates role_manage discovery
Section.cs                 DI, the RolesAdmin system role, nav, policies, badge colours
```

- One service holds every rule; the controller, the view component and both MCP tools only
  translate.
- Owner sections are reached only through DI fan-outs (`IOwnerKind`, `IRoleOwner`,
  `IEntityNameContributor`); Roles references no owner section.

## 4. Invariants

- Create, edit, delete, assign and unassign act as the signed-in member and refuse system and
  anonymous callers — `RoleService.RequireCallerAsync`, `RoleServiceTests.Writes_NoCaller_AreDenied`.
- Managing an owner's roles takes Admin, RolesAdmin, or the coordinator role on that owner or an
  ancestor that is active and not a system owner; never a parent's or sibling's —
  `RoleService.Coordinates`, `RoleServiceTests.CanManageAsync_Coordinator_ManagesOwnerDownward`.
- Only Admin and RolesAdmin create, edit, fill, empty or delete a coordinator role —
  `RoleService.CanTouchAsync`, `RoleServiceTests.CreateAsync_OnlyAdminsCreateTheCoordinatorRole`,
  `RolesMcpToolTests.Edit_CoordinatorRole_RequiresRolesAdmin`.
- At most one coordinator role per owner, it carries no permission keys, and a role changes
  coordinator status only while empty — `RoleService.InputRefusal`, `RoleService.UpdateAsync`,
  `RoleServiceTests.CreateAsync_RefusesASecondCoordinatorRole`,
  `RoleServiceTests.UpdateAsync_HeldRoleTurnsCoordinator_Refused`.
- Names are unique per owner ignoring case; slug and custom slug are unique per owner across both —
  `RoleService.InputRefusal`, `RoleServiceTests.CreateAsync_RefusesBadInput`.
- Values that would not fit the stored columns are refused before anything is saved —
  `RoleService.InputRefusal`, `RoleServiceTests.SaveAsync_RefusesValuesThatExceedStoredLimits`,
  `RoleServiceTests.SaveAsync_OversizedSlotCount_RefusesBeforePadding`.
- A permission key goes on a role only if a section declares it for the owner's kind, and a
  top-level-only key only on a top-level owner — `RoleService.InputRefusal`,
  `RoleServiceTests.CreateAsync_RefusesBadInput`.
- Roles are added and edited only on active, non-system owners — `RoleService.OwnerStateRefusal`,
  `RoleServiceTests.CreateAsync_InactiveOrSystemOwner_Refused`, `RoleServiceTests.UpdateAsync_InactiveOwner_Refused`.
- A slot count never drops below an occupied slot — `RoleService.UpdateAsync`,
  `RolesMcpToolTests.Edit_OccupiedSlots_RefusesShrinking`.
- An assign seats a live person (an archived id resolves to its survivor) in the lowest open slot,
  after the owner's section agrees — `RoleService.AssignAsync`,
  `RoleServiceTests.AssignAsync_OwnerAllows_TakesLowestOpenSlot`,
  `RoleServiceTests.Assign_ArchivedId_UsesSurvivor`,
  `RoleServiceTests.AssignAsync_StopsWhenTheOwnerRefuses`.
- One slot per person per role and one person per slot — the unique indexes in
  `RoleAssignmentConfiguration.Configure`.
- Leaving an owner takes the person out of that owner's roles only —
  `RoleService.RemoveAsync`, `RoleServiceTests.RemoveAsync_TakesThePersonOutOfThatOwnersRolesOnly`.
- The board, the role page, the card and MCP `roles` show private roles and hidden owners' roles
  only to managers, Admin, RolesAdmin and Board, and nobody sees an inactive owner's roles —
  `RoleService.GetVisibleRolesAsync`,
  `RoleServiceTests.GetVisibleRolesAsync_PrivateHiddenOrInactive_IsLeftOut`,
  `RolesMcpToolTests.Roles_Visibility_MatchesBrowser`.
- Only Admin and RolesAdmin set or change a role's email address, and no two roles share one —
  `RoleService.GroupChangeAsync`, `RoleServiceTests.UpdateAsync_CoordinatorSetsGroupAddress_Refused`,
  `RoleServiceTests.UpdateAsync_AddressOnAnotherRole_Refused`.
- A role's email group holds exactly that role's holders —
  `RoleGoogleGroupSource.GetExpectedAsync`, `RoleServiceTests.GroupSource_RoleAddress_ClaimsHoldersOnly`.
- Every write through the decorator clears the cache, even when the write throws after
  committing — `CachingRoleService.MutateAsync`,
  `CachingRoleServiceTests.AssignAsync_InnerThrows_ClearsCache`.
- `/Roles/Admin` opens only for Admin, RolesAdmin and Board — `RolesPolicies.Read`, `Section.cs`.

## 5. Seams

- **Camps as an owner kind.** `Roles.md` names camps as the next owner; only Teams registers an
  `IRoleOwner`. Not built.
- **Demo story.** `Section.cs` carries `NoDemoStory`; Teams' demo story seeds coordinator roles
  through `IRoleSeeding`. No Roles story of its own.

## 6. Deliberately not done

- **No per-year roles.** Roles carry over from event to event.
- **No history table.** Unassigning deletes the row; the audit log is the history.
- **No localization of the email address field or `/Roles/Admin`.** Admin-only content
  (`memory/code/localization-admin-exempt.md`).
- **No grants, assignments or deletion through MCP.** `role_manage` plans roles only.

## Load-bearing weirdness

- **`CachingRoleService` and `RoleService` never inject the permission service.** Roles is a
  permission source, so that would be a DI loop; permission keys are checked against the
  sections' declarations (`ISectionPermissions`) instead.
- **The inner `RoleService` reads the repository, not the cache.** Only `GetRolesAsync` and the
  holdings are served from memory; every other read opens a scope and reads both tables.
- **`IRoleWrite.ImportAsync` is temporary.** It exists for Teams' `teams.move-roles` and goes
  with it.
- **`RolePeriod` and `SlotPriority` labels live in `SharedResource`.** Looked up by type name, so
  Roles keeps its own enums without a Teams reference.

## History

| Run | Date | Headline | PR |
|---|---|---|---|
| 1 | 2026-12-18 | Docs triggers fixed, admin page asks once, merge audit counts only moved slots | [#3214](https://github.com/peterdrier/Humans/pull/3214) |
