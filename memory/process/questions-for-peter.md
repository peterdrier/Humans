---
name: Questions for Peter go on the item, labelled, as a full card
description: "A run needs Peter's judgment: one full card as a comment on the issue or PR it concerns, plus the `question` label. First check it is a real question and still true."
---

The [morning query](../../docs/maintenance/questions-for-peter.md) reads open `peterdrier/Humans` issues and PRs labelled `question`. Keep one card comment per decision on the relevant open fork item. Link the original upstream case where applicable. When authorized, file a fork issue for a decision with no open fork item. A non-empty Needs Peter block needs the label and full card too. Read-only workers hand the card to their publisher.

Before redirecting an older case, compare open and closed items, `needs-peter`, `question` and applicable local alerts. Preserve answers and link the existing decision instead of duplicating it. This procedure does not authorize moving or closing the old queues.

**Why:** Peter, 2026-12-02: questions sat in run reports, PR bodies, per-run report issues and memory notes, and he stopped answering them: "I'm fishing for things in my own pond." They usually do need his judgment (the default is often wrong), so they stay, but in one place, with context. Working through the pile that day, most of it was not a question at all.

**How to apply:**

- **The card** stands alone: what happens today, in plain words with one worked example (name people by what they do, never by a code label; check the code first); the question; what a yes does and what a no does; your recommendation. One question per card.
- **Before asking, check it is a question.** Not questions: the size of the work ([`work-size-never-needs-peter`](work-size-never-needs-peter.md)); how to slice work he already agreed to; whether to skip a tracker issue (skip it); anything a rule in `memory/` or the hard rules already answers; a doubt about a test or case you invented yourself (delete it).
- **Check it is still true.** Read the current code and the item's later comments. Never carry an "awaits Peter" note forward without re-checking; work moves on.
- **A click or a look only Peter can do** (a key scope, a console switch, a production page) uses the same comment and label, and says exactly what to click or look at and what each outcome leads to. The morning thread lists these apart from the judgment cards.
- **A design talk he has not started** is not a question. Leave the issue open without the label.
- Never file an issue whose only content is a run's report.

**Related:** [`ask-rulings-inline`](ask-rulings-inline.md), [`unattended-runs-never-prompt`](unattended-runs-never-prompt.md)
