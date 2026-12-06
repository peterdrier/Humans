<!-- freshness:triggers
  src/Sections/Humans.Users/Controllers/ProfileViewController.cs
  src/Sections/Humans.Users/Views/Shared/_HumanPopoverPublic.cshtml
  src/Sections/Humans.Users/Models/PublicPopoverViewModel.cs
  src/Humans.Base/ViewComponents/HumanViewComponent.cs
  src/Humans.Base/Views/Shared/Components/Human/Default.cshtml
  src/Sections/Humans.Teams/**
  src/Humans.Web/wwwroot/js/site.js
-->
<!-- freshness:flag-on-change
  Public popover gating (active coordinator on IsPublicPage && ShowCoordinatorsOnPublicPage team), reduced-partial fields, or the AllowAnonymous endpoint contract — review when any of these shift.
-->

# Public Coordinator Popover

Anonymous visitors to a public team page can recognize its coordinators without signing in. The reduced hover card exposes only what the public coordinator listing already shows.

Resolves [nobodies-collective/Humans#771](https://github.com/nobodies-collective/Humans/issues/771).

## User Stories

### US-PCP.1: Anonymous hover popover on public team page
**As an** anonymous visitor on `/Teams/{slug}`
**I want to** hover the coordinator card and see a small popover with the coordinator's name, avatar, and role
**So that** I can recognize who is responsible without having to sign in

**Acceptance Criteria:**
- Anonymous `GET /Profile/{id}/PublicPopover` returns 200 with the reduced partial when the target user is a coordinator on an active, non-hidden team with `IsPublicPage && ShowCoordinatorsOnPublicPage`.
- Returns 404 in every other case so anonymous probes cannot enumerate users.
- Reduced partial surfaces only: avatar (72px), BurnerName, role labels formatted as a localized coordinator label followed by `" · {TeamName}"`.
- Partial NEVER renders city/country, the full team list, languages, tier badge, or suspended badge.
- On `/Teams/{slug}` while logged out, hovering the coordinator card fires the popover.
- 404 from the endpoint disposes the popover silently (no error tooltip).

### US-PCP.2: Authenticated popover unchanged
**As an** authenticated viewer
**I want to** keep seeing the full `_HumanPopover` content
**So that** the existing hover behavior is preserved

**Acceptance Criteria:**
- Authenticated `GET /Profile/{id}/Popover` continues to return the existing full partial.
- `<vc:human>` with `link="InsideControl"` or `link="Kiosk"`, or any signed-out viewer, gets no link and no popover by default.
- `<vc:human popover-public="true">` opts in to the reduced popover when there is no link.

## Functional contract

[Users: people discovery](../Users.md#people-discovery) owns the public endpoint's gate, reduced fields and component opt-in. The shared hover/focus request behavior is documented in [Users' profile invariants](../Users.md#invariants). [Teams](../../../Humans.Teams/Docs/Teams.md) owns public-page and coordinator-publication settings.
