---
name: Always qualify GitHub issue/PR refs with repo
description: "Bare #N is ambiguous: the retired QA fork's numbers overlap this repo's. Always write `nobodies-collective/Humans#N`, or `peterdrier/Humans#N` for a fork-era item."
---

Always write GitHub issue and PR references as `owner/repo#N`, or at minimum `owner#N` — never bare `#N`.

- This repository: `nobodies-collective/Humans#586`.
- The retired QA fork, for anything filed or merged there: `peterdrier/Humans#292`.

Applies everywhere: commit messages, PR bodies, issue comments, chat responses, triage output, sprint plans, release notes — and code comments and doc comments: a bare `#1065` in source is equally unfollowable.

**Why:** Until 2026-12-19 work was split across two repositories with overlapping numbers ([`build.md`](../../docs/architecture/build.md), History). The history, the docs and the open fork issues are full of both, and this repository's numbers are still climbing through the fork's range. A bare `#310` has caused real chaos — wrong issues closed, wrong commits linked. Peter has had to untangle this repeatedly.

**How to apply:**

- Before writing any issue/PR number, decide which repository it belongs to, then prefix it. If you don't know, ask — don't guess. A bare `(#NNN)` in an old commit subject is a fork PR when the commit predates 2026-12-19.
- Inside a checkout `gh` already targets this repository. Pass `--repo peterdrier/Humans` only to reach a fork-era item.
- Auto-close keywords follow the same rule: `Closes nobodies-collective/Humans#N`.
