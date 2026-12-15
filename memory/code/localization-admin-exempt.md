---
name: Localization — admin and operator-only pages do not require it
description: "Admin/operator-only pages (`/Admin/*`, `/TeamAdmin/*`, `/Shifts/Dashboard`, `/Monitor/*`) need no new resx keys; public exceptions: `/About/Logos` and the section \"?\" help dialog."
---

**A page only admin or operator roles can reach does not require localization.** Existing localized strings there can stay, but do not add new `@Localizer[...]` calls or resource keys for them until further notice.

**The test is the gate on the view, not where it is routed.** If every role that can open it is an admin or operator role, the page is exempt wherever it lives. ("Member" is no help here — the glossary makes every person in the system one, Board and UsersAdmin included.) Known surfaces:

- `/Admin/*` and `/TeamAdmin/*`
- `/Shifts/Dashboard` — coordinator-facing, an admin function
- `/Monitor/*` — `BoardOrAdmin` and `UsersPolicies.Read` operator pages
- City Planning's map-admin surfaces (`CityPlanningMapAdmin`: Admin, CampsAdmin, or the city-planning team) — a section's managing team are that section's admins (Peter, 2026-09-25)

The access pill (`_AuthorizationPill`, its role titles and `IDescribedRequirement.Admits` labels) is admin content and stays English on every page it appears on (Peter, 2026-10-29, peterdrier/Humans#2187).

That list is illustrative, not the gate: a new operator-only page is exempt without being added to it, and one of these moving to another route stays exempt.

**Named public exceptions:**

- `/About/Logos` (the logo library), Peter's call (2026-11-27): a side page whose content is model commentary. Entry notes are English only and the page takes no new resx keys; its existing keys can stay.
- The section "?" help dialog (`SectionHelpViewModel`: its guide, glossary and access table), Peter's call (2026-12-13, peterdrier/Humans#1576): reference documentation, English only like the Guide handbook (`Humans.Guide/Docs/Guide.md`). Its tab names and buttons stay localized; the localization sweep skips its content.

**Otherwise, a view without that gate is never exempt**, wherever it is routed — including a partial or modal opened from an admin page. The gate on the rendered markup decides, not the page that opened it. An `<img alt>` is a user-facing string too: screen readers read it.
