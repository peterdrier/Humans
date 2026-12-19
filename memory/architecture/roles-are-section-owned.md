---
name: Roles are section-owned
description: "A grantable role is a `<Section>Roles` constant declared via `ISectionRoles` in its section; Base's `RoleNames` holds only Admin and Board; a rename ships an Auth handover."
---

Only `Admin` and `Board` live in `Humans.Base.Constants.RoleNames`. Every other role belongs to one section: the constant and its predicates sit in that section's Contracts (`CampsRoles.CampsAdmin`, `CampsRoles.IsCampsAdmin`), and `Section.cs` declares it through `ISectionRoles` as a `RoleDefinition` — name `<Section><Role>`, title, blurb, icon, `OpensAdminShell`. Auth composes the declarations into the `RoleCatalog` singleton, which every consumer (role assignment, Staff page, authorization pill, dev personas, Guide titles, `AnyAdminRole`) reads.

**Renaming a role:** in the same PR that changes the constant, register a `Handover` (`ISectionHandovers`) in Auth, already `Retired`: one `UPDATE` per table with the fixed list of old and new names, over `auth_role_assignments` (active and ended rows alike) and `auth_role_permissions` (model: `Data/RoleRenamesHandover.cs`). Rows are read under their stored name only; start-up runs a retired handover before the app serves, so no deployment serves with the old name stored. Never reuse a name an Auth handover rewrites or ends. `tests/Humans.Web.Tests/Sections/SectionRolesTests.cs` lists the names rows are stored under and fails when one stops resolving; move the old name out of `ShippedStoredNames` in that PR.

**Why:** a role named after its section is readable without a lookup, and a section that declares its own role can be added or retired without a Base or Shell edit. The handover exists because `auth_role_assignments` rows outlive deploys and a lost name silently strips the role from everyone holding it; plain SQL can express the rewrite, so it reaches every deployment the same way ([[no-data-backfills]]).

**How to apply:** new role → constant in `<Section>Roles`, a `RoleDefinition` in `Section.cs`, a line in `ShippedStoredNames`. Cross-section checks use the owning section's predicate or a `PolicyNames` policy, never a hand-written role list. Related: [[narrow-admin-role-needs-anyadminrole]], [[section-contribution-seams]].
