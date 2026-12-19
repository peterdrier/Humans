# Contributing to Humans

Thanks for your interest in contributing! This document explains our workflow so your changes can land smoothly.

## Workflow

Everything happens in [nobodies-collective/Humans](https://github.com/nobodies-collective/Humans): one repository, one `main`. A change is a branch and a pull request into `main`.

**With push access:** clone the repository, do not fork it. Push a feature branch and open a pull request into `main`. Once it is ready for review and its tests pass, it gets a preview environment with its own copy of QA's data.

**Without push access:** fork, branch, and open a pull request into `main`. A fork pull request runs no automation and gets no preview until a maintainer has reviewed it; that is deliberate, because previews run on project hardware against a copy of real data.

Merging deploys to QA. Production ships later, as a release.

What CI runs, where each environment lives, how a maintainer tests a fork pull request, and the rules the whole path keeps are in [`docs/architecture/build.md`](../docs/architecture/build.md).

## Development Setup

See the [README](../README.md#development-setup) for local setup instructions.

## Code Standards

- Start with [`AGENTS.md`](../AGENTS.md) and Peter's rules ([`docs/architecture/peters-hard-rules.md`](../docs/architecture/peters-hard-rules.md), [`docs/architecture/peters-working-rules.md`](../docs/architecture/peters-working-rules.md)), which win over everything else.
- Follow the project rules cataloged in `memory/INDEX.md` (atomic, one rule per file under `memory/<bucket>/`). The regulations behind the hard rules are in `docs/architecture/design-rules.md`; the reviewer reject rules are in `docs/architecture/code-review-rules.md`.
- Every user-facing string goes in the section's resx files, in all supported cultures (en, es, de, it, fr, ca, nl); admin-only pages are exempt
- Every new page must have a navigation link (no orphan pages)
- For new or reshaped views (`.cshtml`), follow [`docs/design/DESIGN.md`](../docs/design/DESIGN.md) and [`docs/design/screen-rules.md`](../docs/design/screen-rules.md), and build from the shared components at `/Development/Components` (do/don't examples at `/Development/ScreenRules`). Screenshots posted to PRs must come from local demo data, never QA or a preview (R91)
- Use `nameof()` and constants instead of magic strings
- Use NodaTime for all date/time handling
- Use Font Awesome 7 for icons (not Bootstrap Icons)

## Commit Messages

- Use concise, descriptive commit messages focused on *why*, not *what*
- Pull requests are squash-merged

## Questions?

Open an issue on [nobodies-collective/Humans](https://github.com/nobodies-collective/Humans/issues) or reach out in the project's communication channels.
