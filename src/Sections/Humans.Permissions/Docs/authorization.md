<!-- freshness:triggers
  src/Sections/Humans.Permissions/Authorization/**
  src/Sections/Humans.Permissions/Controllers/**
  src/Humans.Base/Permissions/PermissionRequirement.cs
  src/Sections/Humans.Permissions/Contracts/PermissionsPolicies.cs
-->

# Permissions — Authorization

| Controller | Scope | Roles / Policy | Notes |
|---|---|---|---|
| `PermissionsController` (`/Permissions/Admin`) | Class | `RolesAdmin, Board, Admin` (`PermissionsPolicies.Read`) | Read-only overview of declared permissions and active grants |

| Handler | Requirement | Resource | Rule |
|---|---|---|---|
| `PermissionHandler` | `PermissionRequirement` | `Owner`, or none | Resolves the cookie's user id to the surviving account (a merged-away id still works; a missing account is denied), then succeeds when `IPermissionLookup.HoldsAsync` grants the requirement's key on the owner. With no `Owner` resource (a plain `[Authorize(Policy = …)]`) the permission must be system-wide and is checked without an owner |

Sections authorize with their own `PermissionRequirement` instances (for example `TeamPermissionRequirements.Manage` in Teams, on the team's owner) and list them in their own maps. A system-wide permission's requirement is registered as a named policy by its section (`EarlyEntryPolicies.Roster`).
