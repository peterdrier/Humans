# CODEX

Repo-local instructions for Codex sessions in this repository.

Start with [AGENTS](AGENTS.md), both of Peter’s source texts linked there and the matching [memory rules](memory/INDEX.md). For reviews follow [REVIEW](REVIEW.md) and this client’s thread instructions. Keep the assigned scope and permissions.

## PR Review Scope

- Treat a request to "review a PR" as a review of the full PR, not just the patch.
- Before giving any approval, release verdict, or merge recommendation, read and reconcile:
  - the PR description
  - existing issue comments
  - review comments
  - inline comments
  - prior findings that are still unresolved or still credible
- Do not contradict an earlier credible finding without addressing it explicitly.
- If you cannot reliably inspect the PR thread and prior findings, say so instead of pretending the review is complete.

## Related Rules

- Follow `REVIEW.md` (tiers, security pass, output format, and its hard rules).
- See `docs/architecture/code-review-rules.md` for the detailed code-review reject rules.
- See `memory/INDEX.md` for atomic project rules (one rule per file under `memory/<bucket>/`). `docs/architecture/coding-rules.md` is now a stub redirecting here. Scan INDEX descriptions; fetch the atom body when a description's trigger matches the change under review.
