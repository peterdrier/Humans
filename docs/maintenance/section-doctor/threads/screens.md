# Screens

Runs as a subagent, `opus low` (`doctor-reader`), once the PR's preview is up (README Phase 7c).

The section's pages as a person meets them, not as the markup reads. Your prompt lists each screen
with its route, persona, screenshot paths (`<name>-{desktop,mobile}[-fold].png`) and the view file
behind it, plus the capture's `report.json`. Read `tools/look-audit/rubric.md` and
`docs/design/DESIGN.md` first, then Read every screenshot: the fold shot for what a person meets
first, the full shot for the rest. A screen you did not open as an image is `not looked at`, never
judged from its `.cshtml`.

Per screen, each as its own check:

1. **Is it the page?** `report.json` gives the status and where the page landed. A redirect to
   sign-in, an access-denied page or an error page is reported as that and judged no further.
2. **Score.** The rubric's `overall`, per width, against the run's own shot of `/Budget`. No phone
   score for an admin-shell page.
3. **Design rules broken.** Name the `DESIGN.md` rule and the element: the three questions (where
   am I, what matters here, what do I do next), the layout rules, the "Use what exists" table.
4. **What the page does not offer** and a person doing its job would reach for: a list that cannot
   be sorted, filtered or searched at the length it shows; no way back or onward; an empty state
   that reads as broken; an action with no feedback; a figure with no unit or date. Say who needs
   it and for what.
5. **Screen against the docs.** What the target or the section doc says this page shows or lets a
   person do and the screen does not, or the reverse.
6. **From the capture.** Sideways overflow above zero, and each serious axe finding with its
   element.

Before saying a page lacks something, read its view file: a control below the fold, behind a
`<details>`, or rendered only when there is data is not missing.

Each finding: the screen, the width, `bug` / `ux` / `polish` (the rubric's tags), the element by
its visible label or position, and the smallest change that would fix it. At most five per screen,
worst first. An empty list caused by thin test data is not a finding unless the empty state itself
looks broken.

**Pattern candidates.** Where the same gap shows on two or more screens and `DESIGN.md` has no rule
for it (when a table must sort, when a list needs search), return it once as a candidate rule in
one sentence, naming the screens that show it. A candidate is never applied as a rule.

**The screenshots show real members.** Never quote a name, email, phone number, address or any
other text that identifies a person; name the element instead ("the third row's name cell").
Never copy, move or attach an image.

Dispositions are per screen, not per file: `looked at`, or `not looked at: <why>`.
