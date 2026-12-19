# Questions for Peter

The one place Peter is asked things. Each morning this thread gathers what the runs left for him, drops what is no longer a question, and asks the rest one at a time. Runs leave their questions as cards on issues and PRs with the `question` label ([`questions-for-peter`](../../memory/process/questions-for-peter.md)); nothing else is a queue.

Peter's words for it (2026-12-02): "a flashcard session in the morning that has all the ask me's from the day before, so that they're in one place. They come with context."

## 1. Gather, before saying anything

1. List every open issue and PR labeled `question`: `gh issue list --label question --state open --limit 100` and `gh pr list --label question --state open`. Add the fork-era ones while any remain: `gh issue list --repo peterdrier/Humans --label question --state open`.
2. **Check each one against today's code and its own later comments.** Drop it when Peter has already answered, the work has merged, a rule in `memory/` now answers it, or it fails the checks in the atom (size of work, how to slice, a tracker, a case the agent made up). Dropping means: a one-line comment saying why, and the label comes off. Act on the obvious answer yourself.
3. Sort what is left into **cards** (a judgment call) and **to-dos** (a click or a look only Peter can do).
4. Rewrite each card if it needs it. A card stands alone, in plain words, with no code labels: what happens today with one worked example, the question, what a yes does, what a no does, the recommendation. Read the code before describing who does what.

If nothing is left, say so in one line and resolve the thread.

## 2. Ask

- Post a one-line count, then the first card. **One card per message.** Wait for the answer before the next.
- After each answer:
  - Write the answer as a comment on the issue or PR, in Peter's words, and remove `question`. If the answer means work, ask the coordinator for a build thread; never leave it as a note.
  - Say in one line why it had to be asked: which intention was missing. If his answer is a rule that would have answered it, add it to this session's rule list.
- "Skip" or "later" leaves the card labeled and adds the comment `Skipped by Peter YYYY-MM-DD`. A card with three such comments is asked differently: should this work be dropped?
- After the last card, post the to-dos as one short numbered list, each with what to click or look at and what each outcome leads to. They stay labeled until he says they are done.

## 3. Close

- New rules from the session go into `memory/` atoms with their INDEX lines in one commit ([`memory/META.md`](../../memory/META.md)), by PR ([`no-direct-to-main`](../../memory/process/no-direct-to-main.md)). Never edit Peter's two rules files.
- Yesterday's thread, if it is still open, is finished: its unanswered cards are still labeled, so today's thread has them. Don't post in it.
- Resolve the thread when every card is answered or skipped.
- Update your row in `docs/architecture/maintenance-log.md` (Last Run, Next Due, one-line note). It rides the `memory/` commit if there is one; otherwise skip it.

## Limits

- This thread asks. Work goes to a build thread.
- Database drops and merges are approved per case, in his words, on the card for that case. A general yes never carries over.
- Never bundle several questions into one card, and never point at a PR body or a doc in place of the question ([`ask-rulings-inline`](../../memory/process/ask-rulings-inline.md)).
