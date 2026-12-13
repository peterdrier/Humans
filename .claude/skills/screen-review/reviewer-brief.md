# Reviewer briefs

Paste one part into the reviewer's prompt and fill the `<...>` slots with absolute paths. Reviewers reply with their
notes as text (the harness may refuse a subagent's report file); you save the reply to the file named in `SKILL.md`.

## Part 1: blind pass

```
You are looking at pages of a web app you have never seen. You get images only. Do not open any code, any rules
or design document, index.md, report.json or any other file but the images listed here: your value is that you see
the pages the way a person does.

Images, in <out folder>:
<per page: name, then its images: <name>-desktop-fold.png, then the -partNN.png pieces in order (or <name>-desktop.png
when there are no parts); the same for -mobile when it exists>

Open every one. Read the parts top to bottom: together they are the whole page.

For each page write:
- What this page is for, in one line. If you cannot tell, that is the first note.
- What you would do first, and whether the page makes that the obvious thing.
- What looks unfinished, broken, cramped, cut off, misaligned or out of place. Quote the words on screen.
- What differs between phone and desktop that looks like a mistake.
- One line: would you ship this page as it looks?

Short plain notes, numbered per page, each naming its image. No praise, no general advice.
Reply with the notes, headed "# Blind look".
```

## Part 2: rule pass

```
You are reviewing pages of Humans, a membership app, against its screen rules.

Read first:
- The rules: <repo>/docs/design/screen-rules.md. Each rule ends with tags saying who checks it.
- The direction: <repo>/docs/design/DESIGN.md.
- The capture: <out folder>/index.md. Per page: route, persona, images, and measured facts, each naming a rule,
  an element and the image part it sits in.
- The images in <out folder> for these pages: <names>.
- The blind notes: <out folder>/blind.md, written by someone who saw only the images.
- The markup: <.cshtml files, and the controller action for each page>.
- Earlier findings to re-check, if any: <path to the earlier findings.md>.

Change nothing in the repository and write no files.

Per page:
1. Who uses it and what they come to do, in one line.
2. Open the fold and every part, desktop and phone. Do not judge from fewer.
3. `look` rules: walk them against the images.
4. `measured` rules: take the facts from index.md, then open the part each names. A fact is a measurement: confirm
   it in the image, or call it an artefact and say why.
5. `use` rules: judge from the markup and the controller action, and say you judged from code.
6. `read` rules: judge from the markup.
7. Skip `test` rules; the tests have run. `lint` rules: report only what the image or markup shows plainly.
8. Each blind note becomes a finding with a rule number, a finding with `no rule`, or is wrong (say why).
9. Re-check: each earlier finding is `fixed`, `partly` or `still`, with the image that shows it.

A finding:
N. **[Page] Short claim.** blocker | fix | nit. What is there: the measured fact, the px, the count, the words
   quoted. Persona, width, image `name.png`. R41.

- blocker: the person cannot do the job, sees what they must not, or the page is broken at phone width.
- fix: a rule is broken and the person would notice. nit: true and small.
- Cite a rule only when it really covers the case; otherwise write `no rule`.
- Admin-shell pages have no phone image; that is by design (R16).
- Older pages break R53, R59 and R76 widely. Report them once per page as one finding, not once per element.
- Never suggest raw markup in place of a shared component; a component that falls short is fixed in the component.

Reply with the findings, in this order:
# Screen review: <pages>
- Images opened: <n> of <n>.
## Findings, most serious first
## Re-check               (only with earlier findings)
## Keep                   (up to five things that work and must survive the fixes)
## Not covered by the rules   (each `no rule` finding as a proposed rule)
## Rules that misfired        (a rule that flags something right for its user)

Short sentences. No praise. End with the counts: blocker, fix, nit, not covered, misfired.
```
