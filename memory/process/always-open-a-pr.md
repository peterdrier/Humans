---
name: Always open the PR, never ask first
description: "Open authorized QA PRs without asking. Follow the attribution template and request `@codex review` once at ready. Check promotion and nightly runner exceptions."
---

For authorized implementation and delivery, push the completed branch and open its QA PR without routine confirmation. Keep explicit task limits, assigned checkouts and host permissions. A question calls for an answer and a review-only task ends with findings. Report any conflicting constraint and continue the permitted work.

**Why:** a pushed branch with no PR is invisible to review, gets no preview environment (`https://{pr_id}.n.burn.camp`) and never reaches the review bots. Since [`no-direct-to-main`](no-direct-to-main.md) means every change arrives as a PR anyway, asking costs a round-trip for a decision never in doubt. Peter, 2026-08-23: "you always can open a PR".

**How to apply:**

- Finished: `git push -u origin <branch>`, then open the PR against `main` on `peterdrier/Humans`, body from `.github/pull_request_template.md`.
- For AI work, use the attribution option in the [PR template](../../.github/pull_request_template.md) for the actual client. Use the no-link form if no URL is available.
- Ready for review (opened ready, or a draft marked ready): post one `@codex review` comment on it at once, so Codex reviews it. Never again after that ([`pr-review-feedback-handling`](pr-review-feedback-handling.md)). Peter, 2026-12-07: "remember to add a '@codex review' comment to new PRs (when they're ready)".
- More pushes still to come: open it as a draft ([`wip-prs-as-draft`](wip-prs-as-draft.md)), still without asking.
- Unrelated work gets its own branch and PR.

**Exceptions:**

1. Production promotion (`peterdrier/Humans:main` → `nobodies-collective/Humans:main`) needs an explicit go from an [authorized decision-maker](authorized-decision-makers.md) and goes through `/pr-prod`.
2. The nightly Codex debt agent only commits. Its wrapper owns publication, including the [documented draft cases](../../.codex/README.md).
