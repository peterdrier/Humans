---
name: Admin and domain-admin roles are supersets
description: When writing role checks/lists, include Admin (system-wide) and the domain's *Admin role (TeamsAdmin/CampsAdmin/TicketsAdmin) — never one without the other.
---

**Admin** can do everything in the entire system that any other role can do. Hard rule, no known exceptions.

Each domain-specific `*Admin` role is a superset of all capabilities within its domain:
- **TeamsAdmin** — everything under `/Teams`
- **CampsAdmin** — everything under `/Camps`
- **TicketsAdmin** — everything under `/Tickets`

Each lives in its section's `<Section>Roles` class (`CampsRoles.CampsAdmin`), never in Base.

**Why:** These are administrative roles scoped to their domain. They should never be locked out of functionality within their own area.

**How to apply:**

When writing a policy or role check, always include `Admin`. Within a domain area, also include the relevant `*Admin` role. When reviewing existing authorization, flag any place where Admin or a domain admin is excluded from capabilities in their area. Use the section's role predicates (`CampsRoles.IsCampsAdmin`) or its `<Section>Policies.Read`/`.Manage` instead of hand-maintained role-name lists.

**Kept (not derivable, no analyzer):** no test or analyzer checks that every policy admits Admin and the domain admin.
