<!-- freshness:triggers
  src/Sections/Humans.Permissions/**
  tests/Humans.Permissions.Tests/**
-->

# Permissions — Target Shape

The shape this section is converging on, regenerated every section-doctor run and diffed
against the previous run's copy. Not a history: what the section *should* be today.

## 1. What the section does

It answers one question for the whole app: may this person do this thing here? "Here" is an
owner such as a team or a work group. The sections that check an action say which actions
exist and who may always do them; the sections that own teams and work groups say how those
are nested and which are closed; the sections that hand out roles say who holds what where.
This section puts those answers together on every call and stores nothing.

People who look after roles, the Board and admins can open one read-only page that lists every
declared permission and every grant in force, and narrow it to a permission, an owner or a
person to see what that person may do and why.

## 2. The shapes

| Shape | Members | What the caller is asking |
|---|---|---|
| **May they, here?** | `IPermissionService.HasAsync` (the caller), `IPermissionLookup.HoldsAsync` (a given person), `PermissionRequirement` + `PermissionHandler` | "Can this person do this on this owner?" — the check every guarded action runs. |
| **Where may they?** | `IPermissionService.GetOwnersAsync`, `IPermissionLookup.GetOwnersOfAsync` | "Which owners can this person do this on?" — lists to scope a page, and "anywhere at all" as a non-empty list. |
| **Tell the section** | `ISectionPermissions`, `IOwnerKind`, `IPermissionSource` | Other sections declare permissions, register an owner tree, report holdings. |
| **Who holds what?** | `/Permissions/Admin` via internal `IPermissionOverviewService` | The admin overview: catalog, grants, filters. |

## 3. Structure

```
Contracts/                     the public face: service, requirement, policy name, the three contribution interfaces, records
Services/PermissionService.cs  the engine: catalog, trees, holdings, admin roles; the one holding rule
Services/PermissionOverviewService.cs + IPermissionOverviewService.cs   the admin overview, internal
Authorization/PermissionHandler.cs   resolves the signed-in account, then asks the engine
Controllers/, Models/, Views/  /Permissions/Admin, English only
Section.cs                     DI and the admin nav link
```

- The overview reuses the engine's holding rule and tree walk rather than restating them, so
  the page cannot show a grant the check would refuse.
- No data layer: no `DbContext`, repository or migrations.

## 4. Invariants

- A permission key is declared by one section; a second declaration throws on the first
  catalog read — `PermissionService.BuildCatalog`,
  `PermissionServiceTests.Permissions_RefusesAKeyDeclaredTwice`.
- Checking a key no section declares throws — `PermissionService.Find`,
  `PermissionServiceTests.HasAsync_RefusesAnUndeclaredKey`.
- A permission is never held on an owner of a kind it does not list, nor on an owner its kind's
  tree does not contain, admin included — `PermissionService.HasAsync`,
  `PermissionServiceTests.HasAsync_UnlistedOwnerKind_ReturnsFalse`, `PermissionServiceTests.HasAsync_FollowsTheRules`.
- Admin, and each system role a permission lists, hold it on every owner of its kinds,
  inactive ones included; no other system role does — `PermissionService.HoldsAdminRoleAsync`,
  `PermissionServiceTests.HasAsync_FollowsTheRules`.
- A holding grants a key only when its owner is active and not a system owner, the key is not
  top-level-only or the owner is top level, and the holding is the coordinator role or lists the
  key — `PermissionService.HoldingGrants`, `PermissionServiceTests.HasAsync_FollowsTheRules`.
- A holding reaches its owner and everything below it, never a parent or sibling; an inactive
  target is reached only by an admin role — `PermissionService.SelfOrAncestorIn`,
  `PermissionService.HasAsync`, `PermissionServiceTests.HasAsync_FollowsTheRules`,
  `PermissionServiceTests.GetOwnersAsync_ReturnsOwnerWithDescendants`.
- The check runs as the signed-in id as it is, with no lookup: a merge moves every holding to the
  survivor, so a merged-away id holds nothing — `PermissionHandler.HandleRequirementAsync`,
  `PermissionHandlerTests.Handle_OwnerResource_ChecksSignedInId`.
- The overview shows the grants the engine's holding rule allows and nothing else —
  `PermissionOverviewService.BuildScopedGrants`, `PermissionServiceTests.GetOverviewAsync_ProjectsActiveGrants`.
- `/Permissions/Admin` opens only for RolesAdmin, Board and Admin —
  `PermissionsControllerTests.Controller_RequiresPermissionsReadPolicy`, `AuthorizationPolicyExtensions`.
- Owner kind keys are short ASCII letters or digits and unique ignoring case —
  `OwnerKindKeyTests.OwnerKindKeys_Each_IsShortLettersOrDigits`,
  `OwnerKindKeyTests.OwnerKindKeys_IgnoringCase_AreUnique`.

## 5. Seams

- **Tasks as a permission source.** Named in `Permissions.md`; Tasks declares and checks
  `Tasks.Manage` but reports no holdings. Not built.
- **Camps as an owner kind.** Named in `Permissions.md`. Not built.

## 6. Deliberately not done

- **No stored grants.** Every answer is worked out from the sources' caches and Auth's roles.
- **No caching decorator.** Each check reads caches the sources and Auth already keep.
- **No write interface and no audit.** The section writes nothing; holdings change and are
  audited in Roles, Teams, Workgroups and Auth.
- **No localization on `/Permissions/Admin`.** Admin-only page
  (`memory/code/localization-admin-exempt.md`).
- **No demo story.** The section owns no data; the grants it shows come from other sections'
  demo data.

## Load-bearing weirdness

- **Owner kinds and permission sources never inject `IPermissionService` or
  `IAuthorizationService`.** The engine depends on them, so either would be a DI loop. That is
  also why Roles checks keys against the sections' declarations itself instead of asking this
  section's catalog.
- **`PermissionsPolicies.Read` is registered in the Shell** (`AuthorizationPolicyExtensions`):
  its RolesAdmin role belongs to Roles, which depends on Permissions.
- **Surveys carries its own copy of the `Workgroup` owner kind key.** Surveys cannot reference
  Workgroups; a test keeps the two equal.

## History

| Run | Date | Headline | PR |
|---|---|---|---|
| 1 | 2026-12-10 | First doctor pass: the admin overview now applies the engine's own holding rule, the tests pin inactive targets, unknown owners and unlisted kinds, and the docs name every owner kind and source | peterdrier/Humans#3024 |
