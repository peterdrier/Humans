<!-- freshness:triggers
  src/Sections/Humans.Roles/**
  src/Sections/Humans.Teams/Services/TeamService.cs
-->
<!-- freshness:flag-on-change
  Who manages an owner's roles (coordinator of the owner or an ancestor, Admin, RolesAdmin; coordinator roles admin-only), the assign path asking the owner section first, and RemoveAsync before a membership ends.
-->

# Roles — Section Invariants

Standing responsibilities on an owner (a team today, camps next): Cantina coordinator, Cantina shift planner, Power lead. A role has slots; people sit in them.

## Concepts

- An **owner** (`Owner(Kind, Id)`, in Base) is what a role belongs to. The owner's section registers the kind (`IOwnerKind` for the tree, `IRoleOwner` for membership). Teams registers `Team`.
- A **role** has a name, a slug (made from the name, plus an optional custom slug), Markdown description, slot count with a priority per slot, period, estimated hours, public flag, and a list of permission keys.
- The **coordinator role** is the one role per owner whose holders hold every permission that applies to the owner. Its key list stays empty.
- A **system role** (Auth's roles, such as Admin, ShiftsAdmin) is tied to a section. A role is tied to an owner. Roles declares one system role, **RolesAdmin**.
- Roles are not per year: they carry over from event to event.
- A role's **email address** (optional) is a Google group on our domain that holds exactly the role's holders, so mail to it reaches them and nobody else on the owner (the Safer Space coordinators' address, for one).

## Pages

| Route | What | Who |
|---|---|---|
| `GET /Roles` | Roles board: every role the viewer can see, filled or not, with its holders; roles with open slots first, most needed first. Filters: owner, most needed, period. In the main nav. | Signed-in members |
| `GET /Roles/{kind}/{key}` | An owner's roles, plus the add form | Whoever manages that owner's roles |
| `GET /Roles/{kind}/{key}/{slug}` | One role: description, slots and holders, its email address and who to talk to, and what permissions the role grants (read-only for every viewer); for managers, assign, unassign, edit and delete | Anyone who can see the role |
| `GET /Roles/Admin` | Every active owner: its coordinators, role count, open slots, hidden flag. Each links to the manage page where the viewer manages it, else the owner's own page. The admin sidebar's Roles group. English only (admin page). | Admin, RolesAdmin, Board (`RolesPolicies.Read`) |

- An owner's roles card (`RolesCard.Component` with `RolesCardArgs(Owner)`, in Roles' contracts) is invoked by type from the owner's page; Teams shows it on non-system team pages. It renders nothing when the viewer sees no roles and can't manage them.
- `{key}` is the owner's own link key (a team's slug). `{slug}` matches the slug or the custom slug, and only within that owner.
- "Who to talk to" lists the holders of the nearest coordinator role, walking up from the owner.
- Refusals and messages are localized (`RolesResource`, 7 cultures). Owner sections return their refusals already localized.

## MCP

- `roles` reads the same visible roles as the board, most needed first. Filter by owner key/id (kind defaults to `Team`) or open slots. An id returns the description and holders. `managed=true` lists manageable active owners, including those without roles. New roles start hidden. Hour estimates follow the manager-only edit form. Holder details include only burner name, id and slot.
- `role_manage` is discovered only by someone who can manage an owner. `add` and `edit` can change name, description, slots, priorities, annual hours, period and public/draft visibility. Every call checks the target owner's manage rights and uses the existing create/update service with the caller as audit actor.
- Omitted edit fields stay unchanged, including custom slug, sort order, permission keys (those still declared) and coordinator status. Empty text clears a description or hours. New slots default to priority None. Coordinator-role edits remain Admin/RolesAdmin-only. Grants, appointments, assignments and deletion have no MCP action.
- [Planning tools specification](features/mcp-planning.md).

## Data Model

| Table | Columns |
|---|---|
| `role_definitions` (`Role`) | id, owner kind, owner id, name, slug, custom slug, description, slot count, priorities, sort order, period, estimated hours, public, coordinator, permission keys, Google group prefix, created, updated |
| `role_assignments` (`RoleAssignment`) | id, role id, user id, slot, assigned at |

The holder is a user, not a team member. Unassigning deletes the row; the audit log is the history.

## Actors & Roles

| Actor | Capabilities |
|-------|--------------|
| Admin, RolesAdmin | Create, edit, fill and delete any role, including every owner's coordinator role |
| Holder of an owner's coordinator role | Manage the other roles on that owner and every owner below it |
| Owner sections (Teams) | Make the person a member before an assign, or refuse; call `IRoleWrite.RemoveAsync` before ending a membership |

## Invariants

- Create, edit, delete, assign and unassign read the signed-in member themselves and refuse system and anonymous callers; only `IRoleWrite` remove and import take an actor, for Teams' cascades.
- Add/edit forms require explicit slot count, sort order, period, public visibility and coordinator flags. Binding errors (including malformed optional hours or priorities) never reach create/update: after resolving the actor and route owner (plus the role for edits), owner managers receive HTTP 400 with a Warning and non-managers receive 403. Valid writes retain service-owned coordinator authorization. Zero sort order, false flags, blank optional hours, an empty permission selection and default None priorities for new slots retain their form semantics.

- A role has one owner, of a kind a section registers.
- Name is unique per owner, ignoring case. Slug and custom slug are unique per owner across both, checked by the service (the database enforces uniqueness on ids only). Links use slugs, never the id.
- Page controls use the service's live authorization check shared with writes, including coordinator controls and the email field; cookie role claims do not decide these controls.
- At most one coordinator role per owner. Only Admin and RolesAdmin create, edit, fill, empty or delete it, and whether a role is the coordinator role changes only while it is empty.
- Who manages an owner's roles: Admin, RolesAdmin, and holders of the coordinator role on that owner or an ancestor, counted only on active, non-system owners. Never a parent or a sibling. Holding a narrow role never lets anyone manage roles.
- A permission key goes on a role only if a section declares it, it applies to the owner's kind, and, for a top-level-only permission, the owner is top level. A key the role already stores that no section declares any more (keys were renamed to `<Noun>.<Verb>` in 2026-12, with no aliases) grants nothing and is dropped by the role's next edit, whichever surface makes it; the audit entry shows it going. The shared add/edit form orders eligible permissions by title; the service returns them unordered.
- Creates and edits refuse names and normalized custom links over 100 characters, descriptions over 2000 characters, and slot priorities whose comma-separated representation exceeds 500 characters. Names and descriptions count Unicode characters. These checks precede persistence and leave refused edits untouched. After authorization, the service checks the projected priorities length before allocating slots, pads missing priorities with None and drops priorities beyond the slot count. Oversized counts are refused without padding.
- `RoleInfo.OpenCount` owns the open-slot count (slots minus holders), shared by browser totals, MCP filtering and Teams' import capacity check.
- One slot per person per role; an assign takes the lowest open slot. Assignment refuses missing or tombstoned people after authorizing the actor and resolves archived IDs to the survivor before checking duplicates, asking the owner, storing the holder and linking the audit entry.
- Owner lists and team cards select the most urgent open-slot priority directly by the shared priority rank; a fully filled role has no open-priority badge.
- Roles are added and edited only on active, non-system owners, in the browser and MCP alike (`RoleService.CreateAsync`, `UpdateAsync`); an inactive owner's page shows no add form. Deleting a role and emptying its slots stay open.
- Before an assign, Roles asks the owner's section (`IRoleOwner.EnsureMemberAsync`), which may refuse or add the member. Teams refuses system and inactive teams.
- Every create, edit, delete, assign and unassign is audited by Roles. An edit that changes the permission list or the email address says so in the audit text.
- **Email address**: set in the add/edit form by Admin and RolesAdmin only (the field shows only to them, English only, as admin content), since saving it makes the group's members the role's holders. It takes the full address on our domain or its local part (lowercase letters, numbers, hyphens, at most 64). Roles claims the group for the role's holders through `IGoogleGroupMembershipSource` (`RoleGoogleGroupSource`); Google creates the group and adds and removes members. Assign, unassign and leaving request a sync of the group; the hourly sync catches the rest. Saving refuses an address another role already uses; should two roles still share one, both claim it (the group holds the holders of both, and a claim from another section still pauses it) and the source logs an error. Clearing the address or deleting the role stops the claim, and Google leaves the group as it was.
- An address something else in Humans already uses (a team, workgroup, governance body, another role, a shift or camp list) saves with a warning: two claims on one group stop its sync until one lets go.
- GDPR: export lists the person's roles with owner names; erasure unassigns them everywhere; a merge moves their slots to the survivor and drops one where the survivor already holds that role.
- **Import** (`IRoleWrite.ImportAsync`, for Teams' `teams.move-roles`; goes with it): a role whose id is already here is left alone. A role of the same name on the owner (ignoring case) gets only the holders it lacks, in its free slots, and is refused when they don't fit. Otherwise the role is created with the old id, slots, holders and assigned times, an empty key list, priorities padded to the slot count with None, and the form's validation. Refuses inactive and system owners. The role and its holders save in one write; each is audited, as the acting admin or, with no actor, as the `RoleImport` job.
- **Seeding** (`IRoleSeeding`, dev and demo seeders only): gives an owner a coordinator role if it has none and seats the listed people, adding slots as needed. No audit, no membership check.

## Negative Access Rules

- A member **cannot** see a private role, or any role on a hidden owner, unless they manage that owner's roles or are Admin, RolesAdmin or Board. Nobody sees roles on an inactive owner, on the board or the role page.
- A member who can't manage an owner's roles **cannot** open its manage page (403).
- Only Admin, RolesAdmin and Board **can** open `/Roles/Admin`; coordinators cannot. It is read-only.

- A coordinator **cannot** manage roles on a parent or sibling owner.
- A coordinator **cannot** create, fill or empty a coordinator role, even their own.
- RolesAdmin **does not** hold any permission through being RolesAdmin.

## Triggers

- Teams calls `IRoleWrite.RemoveAsync` when a person leaves or is removed from a team, when account deletion revokes all their memberships, and for each member when a team is deactivated. A merge doesn't: Roles' own merge step moves the slots.

## Cross-Section Dependencies

- **Auth**: `ISystemRoleService.GetActiveForUserAsync` for Admin and RolesAdmin.
- **Google**: Roles is a group membership source; `IGoogleGroupSync.IsClaimedAsync` for the in-use warning and `RequestSyncAsync` after holder changes.
- **Permissions**: owner kinds (`IOwnerKind`) for the tree, section declarations (`ISectionPermissions`) for key checks. Roles registers itself as an `IPermissionSource`.
- **Owner sections**: found through DI (`IRoleOwner`, `IOwnerKind`, `IEntityNameContributor` for owner names). Roles references none of them.
- Roles has its own `RolePeriod` and `SlotPriority` and references no Teams project (`Teams.Contracts` stays transitive through Auth; Roles never reads it). Their badge rows register in `Section.cs`; their labels stay in `SharedResource` (`Enum_RolePeriod_*`, `Enum_SlotPriority_*`), looked up by type name.

## Architecture

**Owning services:** `RoleService`, behind `CachingRoleService`
**Owned tables:** `role_definitions`, `role_assignments`
**Status:** (A) Migrated — new section, 2026-11-21. Built beside Teams' old roles, which move here through `teams.move-roles` on `/Debug/Backfills`.

### Public contract

| Public interface | Notes |
|---|---|
| `IRoleService` | `GetRolesAsync`; whole, from the cache |
| `IRoleWrite` | `RemoveAsync(owner, userId, actorUserId)`; `ImportAsync(owner, RoleImport, actorUserId?)`, temporary, for `teams.move-roles` |
| `IRoleSeeding` | `SeedCoordinatorsAsync(owner, userIds)`: dev and demo seeders only |
| `RolesCard` | `Component` and `RolesCardArgs(Owner)`: the owner page's roles card; the component stays internal |
| `RolePeriod`, `SlotPriority` | Roles' own enums |
| `IRoleOwner` | Implemented by owner sections: `EnsureMemberAsync`, `ListAsync` (owner names, link keys, hidden flag, page URL) |
| `RolesPolicies` | `Read`: the policy name for `/Roles/Admin` |
| `RolesSystemRoles` | `RolesAdmin`: the system role name Roles declares |

- `CachingRoleService` holds every role; every write clears it. It is the permission source and carries GDPR and merge, and never injects the permission service.
- Tests: `tests/Humans.Roles.Tests/RoleServiceTests.cs`, `RolesControllerTests.cs`, `RolesBadgeRowsTests.cs`, `RolesMcpToolTests.cs`.
