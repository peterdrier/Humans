---
name: no-one-off-styling-in-views
description: "Writing or reviewing `.cshtml` markup: no hand-picked styling (`style=`, `display-*` off headings, `fa-2x`+, `fs-*`, hard colours), and no new page-local CSS class to replace it."
---

Build views from what exists: shared components (`<page-header>`, `<empty-state>`, `_StatTile`, …), Bootstrap components, and the standard utilities the app already uses (`text-muted`, `small`, `mb-3`, `fw-semibold`, grid and flex). Never hand-pick a value in a view, and never add a `site.css` class to dress one view either.

**Why:** Peter, 2026-12-06, on #2948: a hero icon sized with `display-4`, then `fa-3x`, inside a hand-built centred block. One-offs drift from the app's look and bypass the tokens and high-contrast theme. Swapping slop for a one-off class is still slop — it just moves to `site.css`.

**How to apply:** Flag in a view: `style=` setting a real property (only `style="--custom-prop: …"` is fine), `display-1`–`6` on anything but a heading, `fa-lg`/`fa-xl`/`fa-2x`+, `fs-*`, `text-white`, `bg-white`/`bg-dark`/`bg-light`, `*-subtle`, `text-bg-*`, `opacity-*`, `lh-*`. Fix by reaching for the shared component or a standard utility. If the existing set truly can't express something several sections need, that is a shared component and needs Peter's approval. HUM0057 (screen rule R76) suggests all of these but `fa-lg`/`fa-xl`, `opacity-*` and `lh-*`, and warns from 2027-01-22; existing hits are debt the section doctors burn down, never precedent.

**Related:** [[design-direction-for-views]]
