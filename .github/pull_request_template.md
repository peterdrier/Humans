<!--
Made by an AI? The next line names who asked for the work and links the session that did it, so a reviewer can click through. First match wins:
- T3 Code ($T3CODE_THREAD_ID is set; any model, Claude or Codex): https://app.t3.codes/threads/<env>/<thread>. <env>/<thread> come from t3_thread_read on $T3CODE_THREAD_ID (its t3-thread://v2/<env>/<thread> link). Never paste the t3-thread:// link itself.
- Claude Code on the web: the session URL, https://claude.ai/code/session_…
- Codex cloud: the task URL, https://chatgpt.com/codex/tasks/task_…
- No session URL (local CLI): drop the link, keep the name.
<name> is the person who asked, not the model. Never leave a placeholder in. Not made by an AI? Delete the line.
Delete every <!-- --> comment in this template, this one included, before opening the PR: they end up in the squash commit message.
-->
_Requested by **<name>** · [session](<link>)_

<!--
Thanks for the PR! The checklist below mirrors the durable rules in `memory/INDEX.md`.
Tick items as you go, or strike through (`~~item~~`) with a reason if a row genuinely does not apply.
-->

## What

<!-- One or two sentences. Issue links go in the "Closes" section at the bottom, not here. -->

## Why

<!-- The motivation. Skip if obvious from the linked issue. -->

## Existing surface checked

<!-- List existing services/components/helpers/routes/DTOs considered before adding new surface. Use "No new durable surface" when true. -->

## UI changes

<!-- What a user sees change, in words. Images go only in the "Screens" comment that the screen-review skill posts (tools/look-audit/publish.sh), from a local seeded demo run ONLY (`tools/look-audit/local.sh`), never QA, a preview or production (R91: those show real people); never here. For new or reshaped views, include the `## Screen review` block from `.claude/skills/screen-review/SKILL.md`. Delete this section if there are none. -->

## Checklist

- [ ] **Review tier** stated: `tier:lightweight`, `tier:standard` or `tier:thorough` — see `REVIEW.md`.
- [ ] **No migration edited by hand** — every migration file was written by `dotnet ef migrations add`; no merged migration was edited, deleted, renamed or regenerated (`memory/architecture/no-hand-edited-migrations.md`).
- [ ] **No NOT NULL column added to an existing table** without Peter's explicit permission, linked here (`REVIEW.md` hard rule 2).

- [ ] **Section labeled** — issue and PR carry a `section:<name>` label.
- [ ] **Branched off `origin/main`, targeting `main`** — `memory/process/no-direct-to-main.md`.
- [ ] **Issue refs are qualified** (`owner/repo#N`) — `memory/process/issue-refs-qualified.md`.
- [ ] **NuGet packages updated?** If yes, `Views/About/Index.cshtml` updated with new versions + licenses — `memory/process/about-page-license-attribution.md`.
- [ ] **New project rule?** Captured as a `memory/<bucket>/<name>.md` atom **in this PR**, with a one-line entry added to `memory/INDEX.md`. See `memory/META.md`.
- [ ] **Reuse-first checked** — no unnecessary new files, public types, interface methods, service/repository methods, DTOs/view models, helpers, endpoints, dependencies, or DI registrations. See `memory/process/reuse-first-change-discipline.md`.
- [ ] **Build + test pass locally**: `dotnet build Humans.slnx -v quiet` and `dotnet test Humans.slnx -v quiet`.
- [ ] **Nav coverage** — any new page is reachable from navigation (no orphan pages).
- [ ] **UI / screen rules** — any new or reshaped `.cshtml` follows `docs/design/DESIGN.md` and `docs/design/screen-rules.md` (shared components from `/Development/Components`, local-demo `screen-review` run; no QA/preview screenshots per R91).
- [ ] **No magic strings** — `nameof()` / constants used where applicable.
- [ ] **Dates/times via NodaTime**, icons via Font Awesome 7.

## Reviewer notes

<!-- Anything that would help review: areas that look bigger than they are, risky touch points, things you want a second opinion on. Delete if none. -->

## Closes

<!-- One issue per line, each with its own "Closes" keyword — GitHub only auto-closes the first issue of a comma-separated list. Qualify every ref: memory/process/issue-refs-qualified.md -->

Closes nobodies-collective/Humans#NNN
