# Contributing to Humans

Thanks for your interest in contributing! This document explains our workflow so your changes can land smoothly.

## Two-Repo Workflow

We use two GitHub repositories:

| Repo | Purpose |
|------|---------|
| **[peterdrier/Humans](https://github.com/peterdrier/Humans)** | QA / staging — auto-deploys on push to `main` |
| **[nobodies-collective/Humans](https://github.com/nobodies-collective/Humans)** | Production |

All changes go through QA before reaching production. **Do not open PRs directly against `nobodies-collective/Humans`** — they will be redirected.

### How to Submit a Change

There are two paths, and which one you take depends on whether you have **push access** to `peterdrier/Humans`. Check before you start — the wrong path silently costs you the preview environment:

```bash
gh api repos/peterdrier/Humans --jq .permissions.push   # true = collaborator, false = outside contributor
```

**Collaborators (push access):**

1. **Clone** `peterdrier/Humans` directly — do not fork
2. **Create a feature branch** from `main` and push it to `peterdrier/Humans`
3. **Open a PR** against `main` on `peterdrier/Humans`
4. Your PR gets a **preview environment** at `https://{pr_number}.n.burn.camp`

**Outside contributors (read access):**

1. **Fork** `peterdrier/Humans` (not the upstream repo)
2. **Create a feature branch** from `main` on your fork
3. **Open a PR** against `main` on `peterdrier/Humans`
4. **No preview environment** — see below. A maintainer can deploy one by hand if the change needs QA

Either way, after review and QA we promote tested changes to production via a separate upstream PR.

### Why Fork PRs Get No Preview Environment

A preview runs the image CI builds for the PR: once the tests pass, the **Build and Test** workflow pushes `ghcr.io/peterdrier/humans:pr-<N>` and tells Coolify to deploy it. CI builds no image for a PR whose head branch lives outside `peterdrier/Humans`, or for a draft. Fork code is untrusted, and the preview runs on our hardware against a database cloned from QA, so **collaborator status alone does not restore the preview — the branch has to live in `peterdrier/Humans`.**

To get a preview of a fork PR, a maintainer who has read the code pushes the fork's branch to `peterdrier/Humans` and opens a PR from it; that PR gets its image, database and preview like any other. Each new fork commit needs pushing again. The **Preview Database** workflow can also be run by hand (Actions → Run workflow, with the PR number) to re-create a preview's database.

### Why Not PR Directly to Production?

- QA auto-deploys every push to `main` on `peterdrier/Humans`: CI builds the image and Coolify runs it
- Preview environments are only provisioned for PRs on the QA repo
- We review, test, and batch changes before promoting to upstream

## Development Setup

See the [README](../README.md#development-setup) for local setup instructions.

## Code Standards

- Start with [`AGENTS.md`](../AGENTS.md) and Peter's rules ([`docs/architecture/peters-hard-rules.md`](../docs/architecture/peters-hard-rules.md), [`docs/architecture/peters-working-rules.md`](../docs/architecture/peters-working-rules.md)), which win over everything else.
- Follow the project rules cataloged in `memory/INDEX.md` (atomic, one rule per file under `memory/<bucket>/`). The regulations behind the hard rules are in `docs/architecture/design-rules.md`; the reviewer reject rules are in `docs/architecture/code-review-rules.md`.
- Every user-facing string goes in the section's resx files, in all supported cultures (en, es, de, it, fr, ca, nl); admin-only pages are exempt
- Every new page must have a navigation link (no orphan pages)
- Use `nameof()` and constants instead of magic strings
- Use NodaTime for all date/time handling
- Use Font Awesome 6 for icons (not Bootstrap Icons)

## Commit Messages

- Use concise, descriptive commit messages focused on *why*, not *what*
- For PRs with multiple commits, we squash-merge on the QA repo

## Questions?

Open an issue on [nobodies-collective/Humans](https://github.com/nobodies-collective/Humans/issues) or reach out in the project's communication channels.
