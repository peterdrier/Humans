<!-- freshness:triggers
  src/Humans.Web/wwwroot/css/tokens.css
  src/Humans.Web/wwwroot/css/site.css
  src/Humans.Base/TagHelpers/**
  src/Humans.Base/Views/Shared/**
  src/Humans.Base/ViewComponents/**
  tools/look-audit/rubric.md
-->
<!-- freshness:flag-on-change
  Tokens, shared components and the look rubric this file names: review the "Use what exists" table and the layout rules when they change.
-->

# Design direction

How a Humans page should look and read. Read it before writing or changing a view. The tokens are in `src/Humans.Web/wwwroot/css/tokens.css`, the components in `src/Humans.Base`, live examples at `/Development/Components`. Where this file and those disagree, the code is right and this file needs a fix.

## The look

A Renaissance workshop ledger: parchment, aged ink, a little gold. Calm, warm, bookish. Serif display type (Cormorant Garamond) for titles, big numbers and field labels, a plain sans (Source Sans 3) for everything else you read or click. Colour is rare, so it means something: gold marks the one main action, sage / amber / rust mark state.

Not this: Bootstrap blue, pink `code`, grey cards, a page of equal boxes, a dashboard of everything.

## Who is looking

- **A member on a phone**, once, in a hurry (buying a ticket, signing up for a shift). One job per page. They read top to bottom and stop at the first button.
- **An admin on a laptop**, often (sales, finance, rosters). They scan for the number or the row that is wrong.

Decide which one the page is for before laying it out. A page for both is two pages.

## Every page answers three questions, in this order

1. **Where am I?** One `<page-header>`: title, optional subtitle, status badge beside it, actions on the right.
2. **What matters here?** The one number, state or choice the page exists for, as the most prominent thing under the title. Totals and counts are `_StatTile`s in a `.stats` grid, never a sentence of figures joined by dots.
3. **What do I do next?** One primary button (`btn-primary`) per screen. Everything else is `btn-outline-*` or a link. On a member form the primary button is large and is the last thing on the page.

Then detail, most used first. Reference text, explanations and rarely used actions go last or behind a `<details>`.

## Layout

- **Group by meaning.** A card is one topic with one heading. Keep the count low and rank them: one card is primary, the rest recede. Many blocks of equal weight mean the page needs splitting or ranking.
- **Reading width.** Forms and prose do not span the page: `col-lg-8`, or `col-lg-6` for a short form. An input is as wide as what goes in it: a name is not a full-width field. Tables and dashboards may use the full width.
- **Member forms**: the summary of what you are getting and what it costs sits beside the form on desktop (`col-lg-4`, sticky) and directly above the pay button on a phone. The total is display type (`.display`, or the `.stat .value` scale), not a bold line in a paragraph.
- **Admin pages**: stat tiles, then one `_Table` per question, each with its empty message (`.Empty("...")` on the builder). A hand-written table never shows a header row over nothing. Row actions are a button group or a menu, not a run of text links. A table whose rows get worked through one after another (approve, reject, toggle) opts into `.ActInPlace()`: row POSTs then swap in just that table, keeping the reader's place; its actions must redirect back to the page. Add `.Id(...)` where tables render conditionally — without one the table is matched by position.
- **Spacing** comes from Bootstrap's scale (`mb-3` inside a group, `mb-4` between groups). No inline `style=`, except a component's own custom property (`style="--stats-cols: 3"` on a `.stats` grid).
- **No one-off styling, and no one-off fixes for it.** Use the standard utilities the app already uses (`text-muted`, `small`, `mb-3`, `fw-semibold`, grid and flex). Never hand-pick a value in a view: no `display-*` on a non-heading, no `fa-2x`+ or `fs-*` sizing, no hard colours (`text-white`, `bg-dark`, `*-subtle`). A scrolling pane or list caps its height with a height step (`mh-280`, `mh-500`), never a hand-set value. Don't add a `site.css` class to dress one view either; something several sections need is a shared component, with Peter's approval ([`no-one-off-styling-in-views`](../../memory/code/no-one-off-styling-in-views.md)).
- **Phone first for member pages**: at 390px nothing scrolls sideways, tap targets are at least 40px (the house `.btn` height on phones), and the primary button is reachable without hunting. Admin-shell pages are desktop only.

## Use what exists

| Need | Use | Not |
| --- | --- | --- |
| Page title and actions | `<page-header>` | a bare `<h1>`/`<h2>` and a button row |
| The centred title of a landing page (home, about, welcome) | `<page-hero>` with its `<page-hero-title>` (optional `icon`) | `display-*` on a bare `<h1>`, a hand-sized icon |
| A message page (not found, access denied, link expired, thank you): big icon or code, title, short text, one button | `<page-hero>` with `icon` or `code` and `tone` (`danger`, `warning`, `success`, `muted`) | a centred card with an `fa-3x` icon, `display-1` on a code, `text-danger` on a title |
| A state (order, sale, sync) | `<status-badge value="@enum" />` with an `EnumBadgeMap` row from the section | `<span class="badge bg-success">`, raw `@Model.Status` |
| A key number | `<partial name="_StatTile" />` in `<div class="stats">` | a hand-built card, a dot-joined sentence |
| A list of rows | `_Table` via `TableModel.For(...)`, `_Pager`; `.GroupBy(...)` for heading rows, `.Detail(...)` for an expandable row, `.NoHeader()` for a headerless list; `.Phone(...)` on the columns of a member page's table so it reads as cards on a phone | a hand-written `<table>` |
| Nothing to show | `<empty-state>` for a block; `.Empty("...")` for a `_Table` (never `<empty-state>` inside a table) | "None." in a paragraph |
| A person | `<vc:human>` | a name string |
| Money | `amount.ToEuro()` | a local `Eur()` helper, `ToString("C")` |
| A date or time | `DateFormattingExtensions` | an inline format string |
| An icon | Font Awesome 7 (`fa-solid`) | Bootstrap Icons |
| A colour, radius, shadow | a `--h-*` token | a hex value |
| A technical value (key, URL, id) | `<code>` styled from tokens | Bootstrap's default pink |

Plain Bootstrap forms, grid and cards need no component. A page needs a reusable widget this table lacks: one section uses it, it is a partial or view component in that section; several sections share it, it goes in Base with Peter's approval for the new surface. Either way it gets a gallery card ([`widget-gallery-up-to-date`](../../memory/process/widget-gallery-up-to-date.md)) and, when shared, a row here. The same hand-built block pasted into a second view is debt.

## Words

Short labels, sentence case, no jargon a first-time buyer would not know. Mark optional fields with "(optional)" after the label, never an asterisk; put `role="alert"` on error alerts and `role="status"` on other alerts; skip filler words ("Please", "Sorry", "Oops", "successfully", "!"). Say a thing once: "VIP ticket, 400 €", not the amount in the label and again in the hint. An error says what to do next. Member-facing strings are localized in every culture; admin pages are exempt, and any admin-gated page belongs on a controller registered in `ISectionAdminNav` (R92).

## Check your work by looking

Reading the markup does not tell you how a page looks. Before calling a view done, run the `screen-review` skill: it captures the page at 1440px and 390px on local demo data (admin-shell pages at 1440px only), has fresh reviewers look at it, then check it against [`screen-rules.md`](screen-rules.md), the yes/no checklist cited by number. A view is done when it passes the rules, or the PR says which it breaks and why. Nothing blocks a merge on it. Rubric scores (`tools/look-audit/rubric.md`) belong to the whole-app audit.
