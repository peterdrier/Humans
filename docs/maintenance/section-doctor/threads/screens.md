# Screens

Runs as a subagent, `opus low` (`doctor-reader`), once the section's pages are captured (README
Phase 7c).

The section's pages as a person meets them, not as the markup reads. Your prompt lists each screen
with its route, persona, images and the view file behind it, plus the capture's `index.md`, and
says whether the capture is local demo data or the PR's preview.

Do the rule pass of `.claude/skills/screen-review/reviewer-brief.md` (part 2), steps 1 to 7, with
its severities and its finding format. There are no blind notes and no earlier findings. A screen
that did not return 200, or landed on another page, is reported as that and judged no further. A
screen you did not open as an image is `not looked at`, never judged from its `.cshtml`.

Then, per screen, two checks the rule pass does not carry:

1. **What the page does not offer** and a person doing its job would reach for: a list that cannot
   be sorted, filtered or searched at the length it shows; no way back or onward; an action with no
   feedback; a figure with no unit or date. Say who needs it and for what. Cite the rule that
   covers it; otherwise write `no rule`.
2. **Screen against the docs.** What the target or the section doc says this page shows or lets a
   person do and the screen does not, or the reverse.

Before saying a page lacks something, read its view file: a control below the fold, behind a
`<details>`, or rendered only when there is data is not missing.

At most five findings per screen, worst first. An empty list caused by thin data is not a finding
unless the empty state itself breaks a rule.

**Not covered by the rules.** A `no rule` finding seen on two or more screens is returned once, as
a proposed rule in one sentence, naming the screens that show it. It is never applied as a rule:
Peter rules on it (R90).

**A preview capture shows real members.** Never quote a name, email, phone number, address or any
other text that identifies a person; name the element instead ("the third row's name cell").
Quote labels, headings and button text only. Never copy, move or attach an image.

Dispositions are per screen, not per file: `looked at`, or `not looked at: <why>`.
