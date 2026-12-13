<!-- freshness:triggers
  src/Sections/Humans.Permissions/**
  src/Humans.Base/Permissions/**
-->
<!-- freshness:flag-on-change
  The rules in PermissionService (coordinator holds all, reaches down the tree, top-level only, inactive and system owners, admin roles, system-wide holdings and permissions) and the DI rule on owner kinds and sources.
-->

# Permissions — Section Invariants

Answers one question for the whole app: may this person do this, on this owner or system-wide?

Permissions is the one place that decides whether a person may act on a team, a work group or, later, a camp, or do something that belongs to no owner (a system-wide permission such as `EarlyEntry.Roster`). It stores nothing: the section that checks an action names it, the sections that own teams and work groups say how they nest and which are closed, and the sections that hand out roles say who holds what — Auth included, for the permission keys each system role carries. Good looks like every guarded action in the app asking this section, and the admin page showing exactly what those checks would answer. Out of scope: storing grants, editing roles (Roles edits owner roles; Auth stores and edits system roles and the keys they carry).

## Concepts

- An **owner** (`Owner(Kind, Id)`, in Base) is what a role, task or permission belongs to: a `Team` or a `Workgroup`, later a `Camp`. The owner's section registers its kind.
- A **permission** (`Permission`) is something a person may do on an owner, such as `Shifts.Manage`. The section that checks it declares it through `ISectionPermissions`. Its title and blurb are keys in the declaring section's resource set (`Resource`), so they show in every culture.
- A **system-wide permission** is a `Permission` with no owner kinds, such as `EarlyEntry.Roster`. It is checked without an owner (`IPermissionService.HasAsync(userId, key)`), and its `PermissionRequirement` works as a plain named policy on a controller.
- An **owner kind** (`IOwnerKind`) gives the tree of owners of that kind: id, parent, active, system.
- An owner kind's **key** (`Team`) is chosen by its section and declared as a const there (`TeamOwner.Kind`, `WorkgroupOwner.Kind`); a section that checks permissions on another section's owners and cannot reference it keeps its own copy (`SurveysPermissions.WorkgroupKind`). A section registers a kind only when something else points at its things as owners; nothing gets a key for its own sake. Owners are stored as plain `OwnerKind` and `OwnerId` columns, never a database foreign key.
- A **permission source** (`IPermissionSource`) says what a person holds on which owners, and why: Roles, later Tasks, Workgroups (its members and coordinators), for now Teams (today's coordinators, until departments move to Roles), and Auth (system roles). A holding is either the owner's coordinator role (every permission) or a list of keys. A **system-wide holding** has no owner (`Holding.Owner` is null): its keys count on every owner and for system-wide permissions; Auth reports one per active system-role assignment whose role carries keys.
- A **system role** (Auth's roles: Admin, ShiftsAdmin, FinanceAdmin…) is tied to a section, not an owner. Admin holds every permission. A permission lists in code the system roles that hold it on every owner (`AdminRoles`, Board among them where it applies); any other system role holds it once Admin ticks the key onto the role on Auth's system role permissions page.

## Pages

| Route | What | Who |
|---|---|---|
| `GET /Permissions/Admin` | Read-only overview of every declared permission (system-wide ones shown as "System-wide") and every active grant (global: admin roles and system roles carrying keys; owner-scoped holdings), filterable by permission, owner (including inherited parent holdings and global grants), or person. Admin sidebar's Permissions group. English only (admin page). | Admin, Board, RolesAdmin (`PermissionsPolicies.Read`) |

## Data Model

None. Nothing is stored in the database. `PermissionHolders` (singleton) keeps, per owner, who holds each permission there, with holdings on a parent already reaching every active owner below; a check is one owner lookup. It is built from the owner kinds and sources and built again when any of their `Version`s moves (each is its caching singleton's `TrackedCache.Generation`). Admin and the permission's admin roles come from Auth's per-person role cache on each check.

## Actors & Roles

| Actor | Capabilities |
|-------|--------------|
| Any section | Declares permissions; asks `IPermissionService` or authorizes with `PermissionRequirement`. EarlyEntry declares the system-wide `EarlyEntry.Roster` and gates its roster with it; Shifts declares and checks `Shifts.Manage` and `Shifts.Approve`; Budget declares and checks `Budget.Edit`; Expenses declares and checks `Expenses.Endorse`; Google declares and checks `Google.ManageResources`; Store declares and checks `Store.TeamOrders`; Surveys declares and checks `Surveys.Run` and `Surveys.Results` on work groups; Tasks declares and checks `Tasks.Manage`; Teams declares and checks `Teams.Manage` and `Teams.EarlyEntry` |
| Owner sections (Teams, Workgroups) | Register an owner kind |
| Roles, later Tasks; Teams for now; Workgroups (members hold `Surveys.Run`, coordinators every key); Auth (system-wide holdings for system roles carrying keys) | Register a permission source |

## Invariants

- A permission key is declared by exactly one section; a second declaration fails the first check.
- An owner kind key is 1 to 50 letters or digits, is registered once (ignoring case), and never changes once owners are stored under it. The architecture test `OwnerKindKeyTests` enforces this at build time; the app itself never refuses to boot over it.
- Checking an undeclared key throws, and so does checking a permission that applies to owners without one: both are programming errors. Checking a system-wide permission on an owner answers no.
- `IPermissionService` checks the caller from `ICurrentUserContext`: nobody signed in holds nothing; a system caller holds every declared permission on every owner of its kinds, and every system-wide one.
- What another person holds is read through `IPermissionLookup`, an internal contract only `PermissionHandler`, `BackdoorApiKeyService` and `ShiftSignupService` (for auto-confirm on the volunteer's own right) may take (HUM0054). Other users of it are debt in their `CallerBaseline.txt`.
- Admin, every system role in a permission's `AdminRoles`, and a system-wide holding of its key (a system role carrying it) hold it on every owner of its kinds, inactive and system owners included, top-level-only or not. These are the only ways to hold a system-wide permission.
- A system role holds nothing as data until Admin ticks a key onto it: nothing is seeded.
- The coordinator role on an owner holds every permission that applies to that owner's kind, including ones declared later.
- A holding reaches the owner and every owner below it, never a parent or a sibling.
- A `TopLevelOnly` permission counts only holdings on a top-level owner.
- Holdings on inactive or system owners count for nothing, and nothing but an admin role grants anything on an inactive owner.
- Keys a source returns that no section declares are ignored.
- Owner kinds and sources are implemented on their sections' caching singletons and never inject `IPermissionService` or `IAuthorizationService`.

## Negative Access Rules

- A narrow holding **cannot** reach a parent or sibling owner.
- A system role **cannot** grant a permission it isn't listed for in code or doesn't carry as data.
- A holding on an owner **cannot** grant a system-wide permission, and a coordinator holding grants none.

## Triggers

None. Permissions writes nothing; audit happens where a holding changes (Roles, Auth).

## Cross-Section Dependencies

- **Auth**: `ISystemRoleService` (`GetActiveForUserAsync` for checks, `GetActiveUserIdsInRoleAsync` for the admin overview). Auth is also a permission source, found like the others through DI; it cannot reference Permissions, which references it.
- **Owner sections and sources**: found at runtime through DI (`IOwnerKind`, `IPermissionSource`, `IEntityNameContributor` for owner names); Permissions references none of them.

## Architecture

**Owning services:** `PermissionService` (an orchestrator); `PermissionOverviewService` serves `/Permissions/Admin`
**Owned tables:** None.
**Status:** (A) Migrated — new section, 2026-11-21.

### Public contract

The contracts live in `src/Humans.Base/Permissions/` (namespace `Humans.Permissions.Contracts`), so a section declares, checks or sources permissions with no reference to this project, and Auth can be a source. Only `PermissionsPolicies` stays in the section's `Contracts/` folder.

| Public interface | Methods | Notes |
|---|---:|---|
| `IPermissionService` | 4 | `HasAsync` on an owner, `HasAsync` system-wide (no owner), `GetOwnersAsync` (empty for a system-wide permission), `RequireAsync` (throws `AccessDeniedException`); all about the caller |
| `IPermissionLookup` | 2 | `HoldsAsync` on an owner, `GetOwnersOfAsync`: what a given person holds. Internal contract. It has no system-wide read: a system-wide permission is checked only for the caller (`IPermissionService.HasAsync(key)`) |
| `PermissionsPolicies` | — | `Read`: the policy name for `/Permissions/Admin` (Admin, Board, RolesAdmin; registered in Shell's `AuthorizationPolicyExtensions` because Permissions doesn't reference Roles, which owns RolesAdmin) |
| `ISectionPermissions`, `IOwnerKind`, `IPermissionSource` | — | Implemented by other sections (`IPermissionSource.GetHoldingsAsync()` returns every active holding with `UserId` and `Source`, a null `Owner` marking a system-wide holding; `Version` moves when what they serve may have changed) |
| `PermissionRequirement` | — | The resource is the `Owner`; a system-wide permission's requirement takes none and works as a named policy. On an owner, its handler resolves the cookie id to the surviving account first, so a merged-away id still works and a missing account is denied; with no owner it asks `IPermissionService.HasAsync(key)` for the caller |

- No caching decorator: `PermissionHolders` is the index (owners, plus system-wide holders by key), and "which owners may I ..." still walks every owner in it (cache that per person only if it gets called a lot).
- Tests: `tests/Humans.Permissions.Tests/PermissionServiceTests.cs` (the rules, table-driven, system-wide included).
