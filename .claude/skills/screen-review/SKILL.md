---
name: screen-review
description: "Review Humans screens by looking at them: capture phone and desktop on local demo data, a blind look, a pass against the screen rules, numbered findings, re-check by number. Use before opening or updating a PR that changes how a page looks or flows, and when asked to review a screen or a UI PR. Argument: the pages, or a PR number."
argument-hint: "<page...> | <pr number>"
---

# Screen review

A screen is done when someone has looked at it. Reading the code does not count.

- Rules: `docs/design/screen-rules.md` (R1 to R94, each tagged with who checks it). Cite them by number.
- Direction: `docs/design/DESIGN.md`.
- Capture: `tools/look-audit/local.sh`; its README says what it writes and measures.
- Briefs for the two reviewers: `reviewer-brief.md`, beside this file.

No visible change (a rename, a refactor that renders the same markup)? Skip the review and write
`Screen review: not needed: <reason>` in the PR body.

## 1. Scope

List the pages the change touches. Given a PR number: its changed `.cshtml` files
(`gh pr view <n> --json files`), then the route of each through its controller action. For each page name the
persona that sees it (`volunteer`, `coordinator`, `board`, `admin`, ... or `anon`; one per way the page differs)
and the state that matters. The demo seed is the only data; a state it does not reach is said, not faked.

Phone (390px) and desktop (1440px). Admin-shell pages (`/Admin/*`, `/TeamAdmin/*`, ...) are desktop only; the
capture knows which. There is no dark theme.

## 2. Capture

Once per machine, in `tools/look-audit`: `npm install`, then `npx playwright install chromium`. Then, from the repo
root:

```bash
tools/look-audit/local.sh <outName> <persona> <name=/path>... [<persona> <name=/path>...]
```

`outName` is `pr-<n>` or the branch name, with `-r2`, `-r3` on later rounds. Names are unique across personas
(`teams-vol=/Teams`). Three to six minutes; it builds this checkout, seeds demo data, and removes its container and
app at the end. Output: `tools/look-audit/out/<outName>/`, starting at `index.md`.

Open `index.md` first. A page that landed somewhere else, or did not return 200, is not the page: fix the scope or
the persona and capture again.

## 3. Blind pass

Start a fresh agent with `reviewer-brief.md` part 1. It gets the image paths and nothing else: no rules, no code,
no diff, no `index.md`. Save its reply as `out/<outName>/blind.md`.

## 4. Rule pass

Start a second fresh agent with `reviewer-brief.md` part 2: the rules, DESIGN.md, `index.md`, the images, the blind
notes and the changed markup. Save its reply as `out/<outName>/findings.md`. Every finding cites a rule number, a measured
fact or a named image.

Both are fresh because you have read the code and see what you meant, not what is there. Spawn each with
`subagent_type: "general-purpose"` and `model: "sonnet"`; the repo blocks a spawn without an explicit model. The
blind pass finishes before the rule pass starts. One reviewer takes about ten pages.

A single page may use one reviewer for both passes: part 1 first, then part 2 sent to the same agent
(`SendMessage`) once its blind notes are in.

## 5. Triage

Findings are hypotheses. Check each against its image yourself, and the markup where it cites markup. A measured
fact is a measurement, not a verdict: open the part it names and confirm it. Decline what is wrong, outside the
change, or a capture artefact (a sticky bar drawn mid-page in a full-page image, a sidebar that stops at the
first screen), and write down why.

Older screens break R53, R59 and R76 everywhere. On a page the change only touches, those are out of scope unless
the change reshapes the layout (see "Screens that predate the rules" in the rules file).

## 6. Fix the class, not the instance

A clipped label on one card is usually every card; a missing `role` on one alert is usually the partial. Fix where
the class lives (the shared partial, the tag helper, the section's layout) and say so.

## 7. Re-check by number

Capture again (`<outName>-r2`). A fresh rule reviewer gets the earlier `findings.md` and marks each number `fixed`,
`partly` or `still`, with the image that shows it; new findings take new numbers. Numbers never change. Stop at no
`blocker` and no open `fix`, or after three rounds, and say what is open.

## 8. Publish and report

```bash
tools/look-audit/publish.sh <pr-number> <outName> [<name>-<desktop|mobile>[:<screen>]...]
```

One comment with at most 6 images; a re-run replaces it. Name the screens that show the change (`config-desktop:5`
for a block that sits on the fifth screen); with none named it takes each capture's first screen. Captures left out
get a line of text. Images go nowhere else: not in the PR body, not in a second comment. It refuses anything that is not a local demo run (R91). Never
attach or post images from QA, a preview or production: they show real people.

Then put this block in the PR body. No check reads it; Peter reads it.

```
## Screen review
Captured: <page> as <persona>, ... (phone and desktop, local demo data). Images: the "Screens" comment.
Measured facts: <n, or none>; <n> confirmed in the images.
Blind pass: <n> notes. Rule pass: <n> findings (<n> blocker, <n> fix, <n> nit).
After round <n>: fixed <numbers>; declined <number: reason>; open <number: why>.
Rules: not covered <one line each, or none>; misfired <one line each, or none>.
```

## 9. Feed the rules (R90)

Each "not covered" and "misfired" line becomes a proposed edit to `docs/design/screen-rules.md` in the same PR, or
an issue. A new rule takes the next free number; numbers are never reused or moved, and a rule's wording changes
only through such an edit.

## What goes wrong

- Reviewing from the code. Open the images.
- Citing a rule that only half fits. Write `no rule`; that is how the rules grow.
- Taking a measured fact on trust. Confirm it in the image, or decline it as an artefact.
- Closing the one case and leaving the class.
- Screenshots from anywhere but `local.sh`.
- The same images posted twice: in the PR body, or in a comment of your own beside "Screens".
