# Tour — Target Shape

## 1. What the section does

One public page that answers "what is Humans, and could it run my burn?" for someone who
has never signed in — a Board member from another burn, a regional org still on
spreadsheets, a curious volunteer handed the link. It reads like a promo site rather than a
membership tool: a photo hero with a one-paragraph pitch and its headline numbers,
plain-language chapters (people, organize, camps and the site, money, govern, communicate,
at the gate) each with a short feature list, full-bleed photo interludes, an honest
paragraph about modularity and the per-burn roadmap, an engineering-credibility strip, and
a closing invitation to write to the team or read the source.

Every visitor sees the same page. It shows no member data, asks nothing, stores nothing,
and calls nothing. The header bar is the way back into Humans; the pitch links onward to
the engineering story at `/About`, to the GitHub repository, and to the team's mailbox.

## 2. The shapes

| Question shape | Asked by | Answered by |
|---|---|---|
| "What is Humans, and is it for my burn?" | an outsider evaluating the platform | `GET /Tour` — one page, no parameters, anonymous |

One question, one page. Everything else in the section exists to get people to it or back
out of it:

| Direction | Where | Owner |
|---|---|---|
| in — signed-out top nav | `ISectionNav`, visible only while anonymous | Tour |
| in — Welcome landing page | `/Welcome` body link, by URL | Onboarding |
| in — member dashboard | `/` action card, contributed via `ISectionMemberDashboard` | Tour |
| out — back into Humans | fixed header bar, brand and "Open Humans" both `/` | Tour |
| out — the engineering story | `/About` (hero button, closing paragraph) | Shell |
| out — the team | `mailto:humans@nobodies.team`, the GitHub repository | — |

Vocabulary: none of its own. The copy speaks the product's language (Volunteers, teams,
shifts, tickets, Board) and names the event **Elsewhere**.

## 3. Structure

The shape implies almost nothing: one anonymous controller with one action that returns a
view; that view; the section's own layout, because a promo page has no use for the
member chrome; one stylesheet and one script for the page's motion; the photographs; the two
contributions that lead people in (the signed-out nav link and the member dashboard card,
with the card's view component); and an empty `Section` whose only job is to make the
assembly a section for discovery. No service, no view model, no repository, no resource set,
no contracts leaf.

That is what is built. Both entry points the section owns are contributed through their
seams, so no Shell view names Tour by string.

## 4. Invariants

- `/Tour` renders for an anonymous visitor: `TourController` carries `[AllowAnonymous]` at
  class scope and nothing narrows it (`TourController.cs:6`).
- The page is static: the action takes no parameters, the controller injects nothing, and
  the view gets no model (`TourController.cs:11-13`). Every number in the copy is marketing
  text, not a query.
- The top-nav link is offered only while signed out (`Section.cs:26`); a signed-in member
  reaches the page from the dashboard card, never from the nav.
- Every Tour page carries the fixed header bar with a link back to `/`: every view under
  `Views/Tour/` takes `_TourLayout` (`_ViewStart.cshtml:2`), whose header links `/`
  (`_TourLayout.cshtml:25-33`).
- The page degrades to fully visible content when JavaScript is off or blocked: the
  hidden state for scroll animations applies only under the `tour-js` class
  (`tour.css:465-466`) that the layout's inline script sets (`_TourLayout.cshtml:22`).

## 5. Seams

- **Welcome link.** Onboarding's `/Welcome` links `/Tour` by raw URL, invisible to the
  activation scan. No seam is wanted while Tour is always on.
- **Per-burn configuration.** The page describes it as the roadmap. Nothing in this section
  builds it or should.

## 6. Deliberately not done

- **No localization.** The audience is external and English-speaking; the section carries no
  resx and binds no localizer, and an i18n sweep must not wire one in.
- **No service or view model.** A static page has no rule to enforce once.
- **No live statistics.** A public page must not query member data; the hero's numbers are
  copy, updated by hand as they change, and never dropped to avoid the upkeep.
- **Not on the Shell layout.** The member chrome (navbar, container, login partial) is
  what the page steps out of on purpose; the fixed header is its whole chrome.
- **No Contracts leaf.** Nothing outside the section names a Tour type.

## Load-bearing weirdness

- **`Views/_ViewImports.cshtml` is not inherited from Shell.** Both `@addTagHelper` lines
  are required; without `Humans.Base`'s, the layout's inline script loses the CSP nonce
  `NonceTagHelper` stamps on every `<script>`, the browser blocks it, and the page silently
  stops animating while staying visible. `TourPageRenderTests` pins the nonce.
- **The section ships its own layout**, and `Views/Tour/_ViewStart.cshtml` names it. The
  page never resolves Shell's `_Layout`.
- **Hardcoded English is a decision, not an omission.** The dashboard card that leads here
  is unlocalized too. The Welcome link is Onboarding's and is localized, with each culture
  saying the page is in English.
- **The event is named Elsewhere, never "Nowhere"**: the organization has no rights to that
  name. Nothing checks it; whoever edits the copy keeps it.
- **`TourController` is `internal sealed`** and still routes: the section's `ISection`
  entry point is what makes the assembly a section, and section controllers are discovered
  as internals.
- **The nav item's weight of 1000** sorts it last among contributed links, just before the
  Shell's own Legal link.
- **Google Fonts are loaded from the CDN**, as the Shell, Admin and Gate layouts do; the
  Shell's Content-Security-Policy allows the Google Fonts hosts.
- **Hero slides two and three lazy-load** via `data-bg`; only the first carries an inline
  background so the page paints without the script.

## History

| Run | Date | Headline | PR |
|---|---|---|---|
| 1 | 2026-09-06 | First doctoring: CI-run tests for a section that had none; docs and comments cut to the current state | peterdrier/Humans#1611 |
| 2 | 2026-11-08 | Invariants cite where they are enforced; a false localization claim corrected; the dashboard card's component pinned | peterdrier/Humans#2345 |
| 3 | 2026-12-04 | The CSP nonce the page needs to animate is now pinned by a test; one rule per render test | peterdrier/Humans#2895 |
