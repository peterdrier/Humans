<!-- freshness:triggers
  src/Sections/Humans.Permissions/Authorization/**
  src/Sections/Humans.Permissions/Contracts/PermissionRequirement.cs
-->

# Permissions — Authorization

No controllers.

| Handler | Requirement | Resource | Rule |
|---|---|---|---|
| `PermissionHandler` | `PermissionRequirement` | `Owner` | Resolves the cookie's user id to the surviving account (a merged-away id still works; a missing account is denied), then succeeds when `IPermissionService.HasAsync` grants the requirement's key on the owner |

Sections authorize with their own `PermissionRequirement` instances (for example `TeamPermissionRequirements.Manage` in Teams) and list them in their own maps.
