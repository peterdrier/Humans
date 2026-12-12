---
name: design-direction-for-views
description: "Adding a `.cshtml` page or changing a layout: read `docs/design/DESIGN.md`, build from shared components, run `screen-review` on the rendered page before done."
---

Before writing or reshaping a view, read [`docs/design/DESIGN.md`](../../docs/design/DESIGN.md) and build the page from the shared components it lists. Before calling the work done, look at the rendered page at desktop and phone width against `docs/design/screen-rules.md` and fix what you find.

**Why:** Peter, 2026-11-21: the new Tickets pages came out "kind of junky" because no direction was given; they scored 2.2 of 5 against the look rubric while the best pages score 4. Each page was valid markup in the house colours, but flat: equal-weight blocks, hand-built badges and stat cards, figures in sentences. Nobody had looked at them.

**How to apply:** New page or a layout change: use the `design-page` skill (it walks DESIGN.md), then the `screen-review` skill on a local demo run. A text or bug fix inside an existing layout needs neither. Findings left open are named in the PR's `## Screen review` block; nothing blocks the merge. Don't copy the layout of a neighbouring view without checking it against DESIGN.md: existing flat pages are debt, not precedent.

**Related:** [[burnername-is-the-display-name]], [[datetime-format-single-home]], [[base-ui-registries-are-section-populated]], [[localization-admin-exempt]]
