<!-- freshness:triggers
  src/Sections/Humans.Roles/Mcp/*.cs
  src/Sections/Humans.Roles/Authorization/*.cs
  src/Sections/Humans.Roles/Services/**/*.cs
  tests/Humans.Roles.Tests/RolesMcpToolTests.cs
-->
<!-- freshness:flag-on-change
  Check discovery, target permissions and what each planning action reads or changes.
-->

# Role planning through MCP

## Business context

Department planners need to inspect standing responsibilities and prepare role descriptions, staffing needs, priorities and effort estimates through the same assistant used for teams and shifts. Planning must retain the browser's visibility and management rules.

## Stories and acceptance

- As a signed-in human, I can list visible roles, select an owner by key/id and kind, filter open positions, and inspect one role's description, priorities, period and holders. Hidden and inactive owner behavior matches the Roles board. Holder exports contain only burner name, id and slot.
- As an owner manager, I can also read annual hour estimates, as on the browser edit form, and discover `role_manage`. Board membership alone gives read access, not management discovery.
- As a coordinator, I can add or edit ordinary planning roles on my owner and descendants. Unrelated owners remain forbidden. Only Admin and RolesAdmin may edit a coordinator role.
- On add, owner and name are required. On edit, id is required. Planning fields are name, description, slots, per-slot priorities, annual hours, period and hidden/public visibility. Edits preserve omitted values. Empty text clears a description or hours. Existing permission keys, custom slug, sort order, coordinator status and holders remain unchanged.
- No tool grants permissions, appoints coordinators, assigns people or deletes roles. Service validation still rejects invalid values or reducing slots below an occupied position. Successful writes leave the existing audit entries attributed to the actual caller.

## Data and workflow

No schema or lifecycle change. Both tools use `IRoleManagementService`; planning writes use `CreateAsync` and `UpdateAsync`, including cache invalidation and audit. New ordinary roles start with one slot, None priority, year-round, no estimated hours or permission keys. New roles start hidden. Set `hidden=false` to publish. MCP responses use compact projections rendered as Markdown by the gateway.

## Related

- [Roles invariants](../Roles.md)
- [Roles authorization](../authorization.md)