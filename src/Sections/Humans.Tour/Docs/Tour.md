<!-- freshness:triggers
  src/Sections/Humans.Tour/**
  src/Humans.Web/Views/Home/Dashboard.cshtml
  src/Sections/Humans.Onboarding/Views/Welcome/Index.cshtml
  tests/Humans.Tour.Tests/**
  tests/Humans.Integration.Tests/Controllers/TourPageRenderTests.cs
-->
<!-- freshness:flag-on-change
  Anonymous reachability of /Tour, the entry points that lead to it, and the capability claims made in its copy — review when the Tour controller, view, layout or nav contribution changes, when the Welcome link or the dashboard card moves, or when a capability the page advertises is added or removed elsewhere in the app.
-->

# Tour — Section Invariants

Public marketing page: what Humans is, in plain language, for visitors evaluating the platform.
Styled as a long-form landing page in the nobodies.team visual language (own `_TourLayout`,
full-bleed hero, scroll animations) rather than the Shell chrome.

**What good looks like.** Someone from another burn who has never signed in reads one page and
knows what Humans does, that it is real and used, and how to reach the team. Every capability
the copy names exists in the app today.

**Deliberate choices.** English only; static copy, never live numbers; its own layout, not the
member chrome; no data, no services. The headline numbers (humans, sections, languages) are
hand-maintained and stay visible: on a public page they carry weight, so they are updated by
hand as they change rather than dropped.

**Out of scope.** Per-burn configuration, sign-up or contact forms, live statistics,
translations.

## Concepts

- The **Tour page** is the anonymous-reachable capability overview at `/Tour`. Static content;
  the section owns no domain vocabulary beyond it.
- The section ships its own layout (`Views/Shared/_TourLayout.cshtml`) and static assets
  (`wwwroot/` css/js/img, served at `/_content/Humans.Tour/`). The layout's fixed header bar
  links back to `/` — the page must always offer the way back into Humans.
- **Entry points.** A signed-out visitor gets a `Tour` link in the top nav (an
  `ISectionNav` contribution visible only while anonymous) and a "New here?" link on the
  Welcome landing page (Onboarding's `Views/Welcome/Index.cshtml`, by URL). A signed-in member
  gets a dashboard action card (an `ISectionMemberDashboard`
  contribution rendering `TourCardViewComponent` into the `member-dashboard` slot) and no nav slot — the
  signed-in nav is too busy for one.
- Photos are event photography reused from the nobodies.team site (same organization).
- Copy names the event **Elsewhere** only — never "Nowhere" (no legal rights to that name).

## Data Model

None — content-only section. No tables, no DbContext, no repository, no migrations.

## Actors & Roles

| Actor | Capabilities |
|-------|--------------|
| Anonymous visitor | View `/Tour`. |
| Any authenticated human | Same — the page has no privileged state. |

## Invariants

- The anonymous nav entry uses the shared localized Tour title; the destination page remains English only.

- `/Tour` renders anonymously: `[AllowAnonymous]` at class scope on `TourController`.
- The page shows no member data and calls no services — `TourController` injects nothing and
  the view reads no model. Stats in the hero are static marketing copy, not live queries.
- The nav link is offered only while signed out (`SectionNavTests`); a member reaches the page
  from the dashboard card the section contributes (`SectionMemberDashboardTests`).
- The fixed header bar renders on every Tour page with a link back to `/`.
- All destination-page copy is deliberately hardcoded English, because the audience is external visitors evaluating the platform;
  the section carries no resource set and binds no localizer.
- The page degrades to fully visible content without JavaScript: the scroll-animation hidden
  state applies only under the `tour-js` class the layout's inline script sets. That script is
  CSP-legal only because `Views/_ViewImports.cshtml` registers `Humans.Base`'s tag helpers,
  whose `NonceTagHelper` stamps the request nonce on every `<script>`.

The rendered page, its header bar, the inline script's nonce, the Welcome link and the
dashboard card are pinned by `TourPageRenderTests` in `Humans.Integration.Tests`, a PR check.

## Negative Access Rules

- Every actor may view the page — it is fully public by design. The section exposes no write
  surface at all.

## Triggers

None — this section is a pure read surface with no side effects.

## Cross-Section Dependencies

None — the project references only `Humans.Base`. The page links to Shell's `/About` by URL;
no service calls.

## Architecture

**Owning services:** None — one anonymous controller over static views.
**Owned tables:** None.
**Status:** (A) Migrated — the whole section lives in `src/Sections/Humans.Tour`.

### Cross-section read interface

| Read interface | Methods | Notes |
|---|---|---|
| — | — | Section is not cross-section-consumed |
