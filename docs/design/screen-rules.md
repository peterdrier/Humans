<!-- freshness:triggers
  docs/design/DESIGN.md
  src/Humans.Base/TagHelpers/**
  src/Humans.Base/Views/Shared/**
  tools/look-audit/shoot.mjs
  tools/look-audit/facts.mjs
  .claude/razor-lint.sh
-->
<!-- freshness:flag-on-change
  The design direction, shared components and checks this file names: review the rules that name them and the "How each rule is checked" tags when they change.
-->

# Screen rules

What every screen passes before it ships. Each rule is yes or no; cite it by number ("R24").

- **Where they come from:** the published design guidance of Apple, Microsoft, Google, IBM, GOV.UK and others
  (Sources, below), fitted to this app's look in [`DESIGN.md`](DESIGN.md). Not a list of past mistakes.
- **See the parts:** `/Development/Components` (every shared component) and `/Development` (tokens and type).
- **Look before you ship:** the `screen-review` skill.

When a rule makes a screen worse for its user, break it, say so in the PR, and propose a change to the rule.

Numbers are never reused or moved: findings, review comments and old PRs cite them. A new rule takes the next
number and sits with its topic.

## The ideas the rules come from

When no rule covers a case, decide by these, in this order.

1. **Reading order is the layout.** People read left to right, top to bottom, and scan the left edge. What they
   need first goes first.
2. **One screen, one job, one primary action.** If everything is emphasised, nothing is.
3. **Same thing, same look, same place, same word.** Consistency beats cleverness.
4. **Show, do not make people remember.** Labels stay visible, state stays on screen.
5. **Say what happened.** Every action gets visible feedback; every wait gets an indicator.
6. **Prevent, then forgive.** Constrain input and offer undo before reaching for warnings and confirmations.
7. **Interrupt only when a decision is needed.** Inline first, dialog last.
8. **Colour supports meaning, never carries it alone.**
9. **Plain words, the reader's words.** No jargon, no blame, no system internals.
10. **Less.** Fewer borders, fewer words, fewer options, fewer one-off styles.

## How each rule is checked

The word after a rule says who checks it today. A rule a machine checks costs a reviewer nothing, so a tag moves
up this table as checks get built.

| Tag | Checked by | When |
|---|---|---|
| `lint` | an analyzer in the build (the screen-rule analyzers are suggestions until 2027-01-22, then warnings), or the Razor lint when an agent commits | the build; the commit |
| `test` | a unit test | `dotnet test` |
| `measured` | the capture (`tools/look-audit/local.sh`), as a fact in its `index.md` beside the screenshots; a fact is checked against the image | looking at the page |
| `look` | a person, from screenshots at 1440px and 390px | looking at the page |
| `use` | a person, by doing the task as that member or admin | looking at the page, PR review |
| `read` | a person, from the markup or the plan | PR review |

## First look

- R1. Squint at the page: one thing stands out first, and it is what the person came for. At most three levels of
  emphasis: the title, the main content or action, everything else. `look`
- R2. The page has one reader: a member on a phone doing one job, or an admin on a laptop scanning for the row
  that is wrong. A page for both is two pages. `read` `look`
- R3. The pattern fits the job: reading and judging one thing (an application, an expense) is a detail page;
  comparing many records is a table; doing one thing to many items is a list of cards. No judgement in a
  spreadsheet, no comparison in cards. `look`
- R4. One level of container: page, then a card, then content. A card is one topic under one heading; one card is
  primary and the rest recede. No card in a card: inside one, separate with space or a rule line. `look`
- R5. Width is deliberate: forms and prose are capped at a reading width (`col-lg-8`, `col-lg-6` for a short
  form), tables and dashboards use the full width, and empty space looks intended. `look`
- R6. At most two heading levels show under the title. Secondary text is `text-muted`; bold is not a heading;
  hierarchy comes from weight and colour before size. `look`
- R7. It looks finished: edges align, gaps are even, nothing touches a container's edge or sticks out of its card,
  no identifying name is cut off, no empty box or leftover placeholder. `look`
- R8. Icons earn their place: one icon per meaning, used only where it speeds recognition. No row of decorative
  icons. `look`
- R9. Density fits the reader: a member page is generous, one idea per card; an admin page is compact, each row
  scans left to right and a column with no data is hidden. Key numbers are a few `_StatTile`s in a `.stats` grid,
  never a sentence of figures joined by dots. `look`

## Layout and reading order

- R10. Source order equals visual order equals task order: title, then context (status, filters), then content,
  then the actions that commit it. `look` `read`
- R11. One `<page-header>` gives the page its one `<h1>`: title, status badge beside it, actions on the right. A
  landing page (home, about, welcome) or a message page (not found, access denied, link expired, thank you) has a
  `<page-hero>` instead. The browser title names the page, and heading levels never skip. `lint` `measured` `read`
- R12. A control sits after, or to the right of, the thing it acts on. A filter goes above the list it filters; a
  Save button never sits above its fields. `look`
- R13. Group by nearness: more space between groups (`mb-4`) than inside one (`mb-3`). Space before borders,
  borders before boxes. `look`
- R14. Strong left edge: labels, fields, headings and text share one left line, and fields side by side share one
  label line. Centred text is for empty states, single-task cards, and a message or hero page built with
  `<page-hero>`. `look`
- R15. Most used first. Reference text, explanations and rare, advanced or dangerous actions go last, or behind a
  `<details>` or a menu. `look`
- R16. A member page is one column on a phone and works at 390px wide: nothing scrolls sideways, nothing is
  clipped, wide content scrolls inside its own wrapper. Admin-shell pages are desktop only. `measured` `look`

## Flow

- R17. After an action the person is where they were, at the changed item, with the message there. A table worked
  through row by row uses `.ActInPlace()`. `use`
- R18. No dead ends: every state (error, expired, empty, finished, not allowed) says what it is and offers one way
  forward. `use`
- R19. Every page is reached by a link and has a way back: on a member page below a record, a breadcrumb
  (`@section Crumbs`) above the title, never a back link at the bottom only; on an admin-shell subpage, a link in
  the page header that names its parent. A link's text matches the title of the page it opens.
  `lint` `use` `look`
- R20. A multi-step form shows the step ("Step 2 of 5"), offers Back, and names the outcome on its last button
  ("Submit application", never "Next"). Then a page says it is done and what happens next. `look`
- R21. Open before done: what is left to do comes before what is finished. `look`
- R22. Repeated work has a "next": after deciding one application, the next one is offered. `use`
- R23. Edits are not lost silently: they save as they are made, or the page warns before leaving. `use`

## Buttons and actions

- R24. One filled primary button (`btn-primary`) per screen, for the action the page exists for. Everything else
  is an outline button or a link, row actions included. A page whose job is navigation may have none. `look`
- R25. A button's label is a verb, or a verb and a noun, in sentence case: "Add team", "Save changes". Never "OK",
  "Yes", "Submit" or "Click here". `look`
- R26. On a page form the buttons sit under the last field at the left edge, primary first, then Cancel as a link.
  In a dialog they sit at the right, Cancel then primary. `look`
- R27. Danger style is only for actions that destroy or reject. It is never the primary and never touches the
  primary: Approve is primary and Reject is outline danger, not green beside red. `look`
- R28. "Cancel" only closes without doing anything. Cancelling a real thing names it: "Withdraw application",
  "Bail from shift". `look`
- R29. Going somewhere is a link; doing something is a button in a form. `read`
- R30. A control is shown only when it works for this person, on this view, now, and a shown control does
  something. A disabled button says why in visible text. `use` `look`
- R31. At most three buttons in a row; more go in a menu. Links that pick a view (a period, a report) are
  navigation, not a button row or a radio group: they may wrap on a phone. `look`
- R32. A button that creates, pays or sends does it once, however often it is clicked, and anything that takes
  over a second shows that it is working. `use`

## Forms

- R33. Every input has a visible label above it, tied to it. A placeholder is never the label, only an example of
  the format. `measured`
- R34. Radio and checkbox groups sit in a `<fieldset>` with a `<legend>`. `measured` `read`
- R35. A field that may be left empty says "(optional)" after its label, in words. Never an asterisk or colour
  alone. `lint` `look`
- R36. An error sits at its field, in words, and says what to do; a format error gives the format with an example.
  Everything typed, and every choice offered, is kept after a failed submit. A form longer than one screen adds a
  summary at the top. `use`
- R37. No error before the person has had a chance to answer: validate on submit and on leaving a field, never on
  each keystroke. The error clears as soon as the value is right. `use`
- R38. The right input for the value: `type="email"`, `tel`, `date`, `inputmode`, and `autocomplete` on personal
  data. Forgiving input is accepted (spaces in an IBAN or a phone number). `read`
- R39. One column on a member form. A field is as wide as what goes in it. One choice from up to about seven
  options is radios, from more a select; options ticked independently are checkboxes at any count. `look`
- R40. Sensible defaults, and never ask for what the app already knows. `use`
- R41. On a member form that costs something, what you get and what it costs sits beside the form on a laptop and
  directly above the pay button on a phone. The total is display type; the primary button is large and is the
  last thing on the page. `look`

## Messages

- R42. Every save, send, delete and submit gives visible feedback where the change happened. It stays when the
  controls that caused it close, and its arrival does not move the button just pressed. `use`
- R43. An error says what happened and what to do next, in plain words, without blame. Never exception text, an id
  or "An error occurred". A check's result, pass or fail, names what it compared. `look`
- R44. An error, or anything the person must act on, is never in something that disappears by itself. A toast is
  for a short success on a page a script updates, nothing else. `use`
- R45. An alert's tone matches its meaning: danger for an error, warning for a risk, info for a note, success for
  done. Errors carry `role="alert"`, the rest `role="status"`; a view a script refreshes says what changed in one
  short `role="status"` line, with the table outside it. `lint` `measured` `look` `read`
- R46. One alert per region; several problems become one alert with a list. `look`

## Empty states

- R47. Anything that can be empty says what belongs there and offers the next step, or says who can fill it:
  `.Empty("...")` on a `_Table`, `<empty-state>` elsewhere. Never a header row over nothing. `lint` `look`
- R48. Nothing yet, no matches for the filter, and could not load are three different messages. `look` `read`

## Asking first

- R49. Ask first only for what cannot be undone or reaches other people (delete, reject, send to many), once, with
  a `data-confirm` that names the thing and what will happen: "Delete the survey 'Intake 2027' and its 42
  responses?" `lint` `use` `read`
- R50. A reversible action does not ask "Are you sure?": it happens, says so, and shows how to reverse it. `use`
- R51. A dialog is for a short, focused task: a title that names the task as a statement ("Edit shift"), a Cancel
  path, closes on Escape, never opens a second dialog. More than about eight fields gets a page. `use`
- R52. Menus, dropdowns and dialogs open fully on screen and above everything else, close on Escape and on a click
  outside, and hand focus back to what opened them. `use`

## Tables and lists

- R53. A list of rows is a `_Table`, with its empty message. A table nested in a table or using `rowspan` is not
  a list of rows and stays hand-written; so does one a page script rewrites row by row or that opens a panel under
  a row, marked with `@* screen-rules: hand-written table (why) *@` directly above it. `lint` `read`
- R54. Text is left-aligned; numbers, money and counts are right-aligned with the same decimals down the column.
  Units go in the header, not in every cell: a `.Currency()` column names € in its header, and `ToEuro()` writes
  its own, so its header does not repeat it. `look`
- R55. The first column names the thing and is the link that opens it. `look`
- R56. Row actions sit in the last column as a button group or a menu, at most two visible. Never a run of text
  links. `look`
- R57. The default sort is the one the reader most likely wants: newest first for a log, by name for a directory.
  Sortable headers show their direction. A column sorts only when someone would want its other order: not a lone
  name column, whose other order is Z to A, nor a column of inputs, which the sorter cannot read (`.NoSort()`).
  `measured` `look`
- R58. On a member page a table reads as cards on a phone (`.Phone(...)` on its columns). `look`
- R93. A series over time shows every period, an empty one as a zero or a dash, or says which periods are left out
  and why. `look`
- R94. A filter group works one way: every filter applies as it changes, or all wait for one button. One that
  applies as it changes waits for a complete value and keeps focus where the person is typing, and the page's
  links carry the filter that shows. `use`

## Status

- R59. A state is a `<status-badge>` with a word. Status is never shown by colour alone. `lint` `look` `read`
- R60. A tone means the same thing everywhere: sage for done and good, amber for needs attention, rust for failed
  or rejected, plain for not started. Categories, types, counts and the sign of an amount are not coloured, except
  a count that asks for action: it may be amber (pending, gaps, unmatched, overdue), as
  `<span class="badge bg-warning text-dark">@Model.PendingCount</span>`, or red when it reports a failure or something
  urgent, as `<span class="badge bg-danger">@Model.FailedCount</span>`. A state is still a `<status-badge>`. `lint` `look`
- R61. A badge is one or two words, the same word for the same state on member and admin pages, and is not a
  button. `look`

## Navigation

- R62. The current place is marked in the navigation, by more than colour: `aria-current="page"` on the page's
  own item, `aria-current="true"` on the choice showing in a set of links. `measured` `read`
- R63. Tabs are sibling views of one thing: two to seven, short noun labels, never nested, never wrapping to a
  second row. Siblings keep the heading and filters in the same place under the same labels; what one view adds
  is said in a line under its heading. A view whose tab is showing gets no second button to it; a link that
  picks one report or record there stays. `look`
- R64. A page reached from an email link by someone who may not be signed in says who it is from and what it is
  for, in every state, expired and already-done included. `look`
- R92. A page gated by an admin policy sits in the admin shell and is reached from its nav: its controller has an
  admin nav item ([`admin-shell.md`](../sections/admin-shell.md)). `read`

## Words

- R65. Sentence case everywhere: headings, buttons, labels, tabs, badges. Only proper names are capitalised.
  `look`
- R66. One name per thing, the same on every page, and the glossary's ([`CONTEXT.md`](../../CONTEXT.md)) where it
  has one: "humans" for people in general, not "members", "volunteers" or "users"; "member" only for a
  relationship ("Board member", "camp member"), and "Volunteer" only for the Volunteers team or tier; "birthday",
  not "date of birth"; never "Nowhere". `read`
- R67. Short, active, second person: "You have 2 shifts". Say a thing once, in words a first-time visitor knows.
  `read`
- R68. No internals on screen: no enum names, ids, resource keys, raw timestamps or encoded characters. Every
  value has a label or reads as a sentence. `look` `read`
- R69. No "Please", "Sorry", "Oops", "successfully" or exclamation marks: "Team saved". `lint` `read`
- R70. On a member page every word comes from the section's resx, in every culture. Pages only admin or operator
  roles can reach are exempt. `test` `read`
- R71. A person is shown with `<vc:human>`, link kept; never as a name string. `lint`
- R72. Dates, times and money come from `DateFormattingExtensions` and `ToEuro()`, in the reader's culture and
  time zone ("14 Nov 2026"); no ISO date in front of a reader. A value a script reads is invariant.
  `lint` `read`
- R73. What the screen says is true: numbers, dates, counts and badges are the service's values, not worked out
  again in the view, and the copy promises only what the app does. `use` `read`

## Colour and type

- R74. Colour is rare, so it means something: gold marks the one main action; sage, amber and rust mark state.
  Nothing is coloured for decoration, and nothing is Bootstrap blue. `look`
- R75. The display serif is for titles, big numbers and field labels (the shared `.form-label`); the sans is for
  everything else read or clicked. `look`
- R76. No hand-picked styling in a view. Colours, radii and shadows come from `--h-*` tokens and spacing from
  Bootstrap's scale: no `style=` (a component's own custom property excepted), `fs-*`, `fa-2x` and up, `display-*`
  off a heading, hard colours (`text-white`, `bg-dark`, `*-subtle`) or hex values, and no CSS class added to dress
  one view. A message page's big icon or code is `<page-hero>`'s `icon` or `code`. `lint` `read`
- R77. Text contrast is at least 4.5:1, large text and control boundaries at least 3:1, in normal and high
  contrast. `measured`
- R78. Motion is short and stops under `prefers-reduced-motion`. No decorative animation. `read`

## Keyboard, touch and zoom

- R79. Everything works by keyboard, focus order follows reading order, and the focus ring is visible and not
  hidden under a sticky bar. `use`
- R80. On a member page, buttons and other standalone controls are at least 40px tall (the house `.btn` on a
  phone). Links inside a sentence are exempt; a row whose only purpose is one link or one checkbox is all target.
  `measured` `look`
- R81. No information or control that shows only on hover. A tooltip repeats, never replaces. `use`
- R82. An image has `alt`, a decorative icon is `aria-hidden`, and a button that is only an icon has an accessible
  name. `lint` `measured`
- R83. Text zooms to 200% without loss: no fixed height on a container of text. `use`

## Building blocks

- R84. Built from what exists (the table in [`DESIGN.md`](DESIGN.md)): `<page-header>`, `_Table`, `<status-badge>`,
  `_StatTile`, `<empty-state>`. A widget the table lacks becomes a partial or a shared component, never the same
  block pasted into a second view. `read`
- R85. Icons are Font Awesome 7 (`fa-solid`); `bi bi-*` renders as nothing. `lint`
- R86. No inline event handlers (`onclick=` and the like): the content security policy blocks them and the control
  does nothing. `lint`
- R87. A boolean attribute (`disabled`, `checked`, `selected`, `readonly`, `required`) gets a `bool` or `null`,
  never a string: `disabled="@flag"` is right, but `"False"` and `""` still switch it on. `lint`

## Process

- R88. Before markup, the plan says: who the page is for and the one or two things they come to do; the closest
  reference screen; the title; the one action; what the page shows when empty; the message after each action;
  where the person lands. `read`
- R89. The author looks at the rendered page at 1440px and 390px (admin-shell pages at 1440px only) before calling
  the work done: first asking what the page is for and what looks unfinished, then against these rules.
- R90. A finding no rule covers, or a rule that misfired, ends as a proposed edit to this file.
- R91. A screenshot that leaves the machine (a PR, an issue, a chat) comes from a local run with seeded demo data,
  never from QA, a preview or production: those show real people.

## References

Start a screen from one that does the same job, not from a blank page.

| For | Look at |
|---|---|
| Hierarchy and calm | `/Budget` and `/Finance`: 4 on the look rubric. They predate the shared components, so do not copy their markup |
| Markup | `/Development/Components` |
| Colour and type | `/Development` |

## Screens that predate the rules

- Older screens break R53, R59 and R76 in many places: about 400 inline styles, 400 raw badges and 80 hand-written
  tables when this file was written. That is debt, never precedent.
- A PR that changes an older screen's layout brings the whole screen to the rules. A PR that only fixes behaviour
  leaves the look alone and adds no new break.

## Sources

The rules consolidate the guidance below. Each was read on its own published pages in November 2026, when the
rules were first drawn up for a sister project; the books are from memory. Nothing was re-read for this file.

| Source | What was taken | Rules |
|---|---|---|
| Apple Human Interface Guidelines | One or two prominent buttons, destructive never primary, verb labels, alerts sparingly, undo over confirm, 44pt targets, 4.5:1 contrast, errors next to the field | R24, R25, R27, R36, R49, R50, R77, R80 |
| Windows User Experience Interaction Guidelines | Specific button labels instead of OK and Yes/No, no routine "are you sure", problem plus cause plus solution, no blame, words to avoid, disable only when the reason is plain, radios for 2 to 7 options, feedback from 2 seconds | R25, R30, R32, R39, R43, R50, R69 |
| Microsoft Fluent 2 | One primary per layout, a disabled button says why, message bar or toast, labels above fields, no nested dialogs | R24, R30, R33, R44, R51 |
| Google Material Design 2 and 3 | Filled button ideally once per page, confirming action nearest the edge, dialogs sparingly, snackbar limits, right-aligned numbers, label always visible, 48dp touch targets, sentence case | R24, R26, R33, R44, R51, R54, R65, R80 |
| Atlassian Design System | One primary per page, buttons left on page forms and right in dialogs, avoid disabled buttons, lozenge for status and tag for category, one form column, no dialog from a dialog | R24, R26, R30, R39, R51, R59, R60 |
| GOV.UK Design System | Primary button at the form's left edge, labels above, no placeholder as label, error next to the field plus a linked summary, error wording, back link at the top, tag colours stay consistent, mark optional fields, sentence case, "4 June 2017" dates | R19, R26, R33, R35, R36, R60, R65, R72 |
| US Web Design System | Lead with a verb, explain why an action is unavailable, confirm destructive actions, modals sparingly | R25, R30, R49, R51 |
| Adobe Spectrum | Most critical action last in a dialog, mark the less frequent of required and optional in words, status always has a label, badges are not actions, right-align numbers, no question as a dialog title | R26, R35, R51, R54, R59, R61 |
| Nielsen Norman Group; Laws of UX | Scanning patterns and left-side attention, confirmation overuse, error message rules, placeholders, single-column forms, validate after the field is left, empty states, the 0.1, 1 and 10 second limits | R10, R14, R32, R33, R37, R39, R43, R47, R48, R50 |
| WCAG 2.2 AA | 4.5:1 and 3:1 contrast, 24px target floor, reflow, focus not obscured, status messages, text alternatives, zoom | R16, R45, R77, R79, R80, R81, R82, R83 |
| IBM Carbon | One primary per page, primary left on page forms and right in dialogs, danger dialogs name the action, confirm deletes by impact, row overflow menu, mark the minority of required and optional, validate on blur, empty state types, when to show progress | R24, R26, R32, R35, R37, R48, R49, R56 |
| Shopify Polaris | Page header with a title and at most one primary action, no primary buttons in table rows, right-aligned numbers and money, badges are static and keep one tone per status, toasts for short success only, an empty state says why and what to do | R11, R24, R44, R47, R54, R60, R61 |
| Salesforce Lightning | Field errors inline plus a summary, an empty state's button answers "what next" | R36, R47 |
| Shneiderman, Tognazzini, Norman, Gestalt, Wroblewski, Tufte, Refactoring UI, Krug | The ten ideas, and through them every rule no other row names | R1, R3, R4, R6 to R8, R12, R13, R17, R18, R20 to R23, R28, R29, R31, R34, R38, R40, R42, R46, R52, R53, R55, R57, R62 to R64, R67, R68, R78, R93, R94 |

Rules that are this app's own, with where each is written down:

| Rules | From |
|---|---|
| R2, R5, R9, R15, R16, R41, R58, R74, R75, R84, R89 | [`DESIGN.md`](DESIGN.md) |
| R66 | [`CONTEXT.md`](../../CONTEXT.md), [`humans-terminology`](../../memory/product/humans-terminology.md) |
| R70 | [`localization-admin-exempt`](../../memory/code/localization-admin-exempt.md) |
| R71 | [`burnername-is-the-display-name`](../../memory/architecture/burnername-is-the-display-name.md) |
| R72 | [`datetime-format-single-home`](../../memory/architecture/datetime-format-single-home.md), [`machine-text-is-invariant`](../../memory/code/machine-text-is-invariant.md) |
| R73 | [`no-recomputing-a-pure-function-in-a-view`](../../memory/code/no-recomputing-a-pure-function-in-a-view.md), [`no-hallucinated-content`](../../memory/code/no-hallucinated-content.md) |
| R76 | [`no-one-off-styling-in-views`](../../memory/code/no-one-off-styling-in-views.md) |
| R85, R86, R87 | The analyzers in [`code-analysis.md`](../architecture/code-analysis.md) (R85 is HUM0055), `.claude/razor-lint.sh` |
| R88, R90 | How the rules are used: plan first, and feed findings back into this file |
| R91 | Previews are cloned from QA and show real members |
| R92 | [`admin-shell.md`](../sections/admin-shell.md), which picks the layout |

## Where the sources disagree, and where this app differs

| Topic | The sources | Here |
|---|---|---|
| How many primary buttons | Fluent, Atlassian and Carbon say one. Material says ideally one. Apple says one or two. Spectrum allows three | One (R24) |
| Marking required fields | NN/g: mark required. GOV.UK: mark optional, no asterisks. Spectrum and Carbon: mark the minority in words. Material, Fluent and Atlassian: an asterisk with a legend | "(optional)" in words (R35), already the commonest form in this app |
| When to validate | GOV.UK: on submit only. NN/g, Carbon and Atlassian: once the field is left. Nobody: on each keystroke | Submit, and on leaving a field (R37) |
| Disabled buttons | GOV.UK and Atlassian: avoid. Windows and Fluent: allowed when the reason is shown | Allowed with a visible reason (R30) |
| Toasts | GOV.UK and Apple have none. The rest allow them with limits, mostly not for errors | Short success on script-driven pages only (R44) |
| Text case | Lightning uses Title Case on buttons; everyone else says sentence case | Sentence case (R65) |
| Touch target | Apple 44pt, Material 48dp, WCAG 2.2 AA a floor of 24px | 40px, the house button height on a phone (R80). **Below Apple's and Google's figure** |
| Narrowest width | WCAG reflow is 320px | Checked at 390px (R16) |
| The confirm dialog | A styled dialog whose button repeats the verb ("Delete survey") | The browser's own dialog through `data-confirm`, with OK and Cancel (R49). A styled one would be a new shared component |

## Looked at and left out

- A fixed verb list (Add, Edit, Save, Delete, Remove): the app needs its own list first, in seven languages.
- Where a field's hint goes: GOV.UK puts it above the field, Bootstrap below. No rule until one is chosen.
- Dialog widths and a ban on uppercase: the house style already sets both.
- Dark mode: there is no dark theme. High contrast is covered by R77.
