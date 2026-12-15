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
4. A maintainer can test the reviewed commit on a GitHub-hosted runner. A preview needs a separate decision.

Either way, after review and QA we promote tested changes to production via a separate upstream PR.

### Testing a fork PR

The QA repository restricts Actions to maintainers. Leave the fork's own workflows blocked. Approving them would let the contributor choose a runner, including project hardware.

1. Review the diff, including workflow and build files, and copy the full 40-character commit SHA you reviewed.
2. In [Build and Test](https://github.com/peterdrier/Humans/actions/workflows/build.yml), choose **Run workflow** on **main**. Enter the PR number in `fork_pr` and the SHA in `fork_sha`. Leaving both blank runs the usual integration tests.
3. Check the Actions log for the reviewed SHA and the browser module and .NET unit test results. The run belongs to `main` and skips publishing and deployment. If the PR head changed before checkout, the build stops. Review each new SHA separately.

### Why Fork PRs Get No Preview Environment

A preview runs the image CI builds for the PR: once the tests pass, the **Build and Test** workflow pushes `ghcr.io/peterdrier/humans:pr-<N>` and tells Coolify to deploy it. CI builds no image for a PR whose head branch lives outside `peterdrier/Humans`, or for a draft. Fork code is untrusted, and the preview runs on our hardware against a database cloned from QA, so **collaborator status alone does not restore the preview — the branch has to live in `peterdrier/Humans`.**

Only after approving the code for project hardware and QA data, push the **exact tested SHA** to a new branch in `peterdrier/Humans` and open a PR from it. Check the workflow files before pushing because that branch can run trusted automation. Later commits on the fork stay separate.

To re-create a preview database, run **Preview Database** from `main` with the number of the open, ready, same-repository PR targeting `main`. Run it with no number to remove every preview whose PR is no longer open and ready; that sweep also runs daily.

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
