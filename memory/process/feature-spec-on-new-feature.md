---
name: Create a feature spec when implementing a new feature
description: When implementing a non-trivial new feature, create `Docs/features/<feature>.md` in the owning section, in the same PR. Covers create-new; `post-fix-doc-check` covers updates.
---

When implementing a non-trivial new feature, **create** a corresponding spec file at `src/Sections/Humans.<Section>/Docs/features/<feature-name>.md` — the owning section's own spec folder — in the same PR as the implementation. A spec that is genuinely cross-section goes in `docs/features/global/` instead.

**Why:** Feature specs are the durable record of *intent* — the business context, user stories, and acceptance criteria the code implements. Without one, the next person to touch the feature (human or agent) only sees the *what* (code) and not the *why* (intent), which leads to plausible-but-wrong refactors that satisfy the code surface but break the original product reasoning. The spec is also the diffable target for `/spec-review` and `/spec-check` skills.

**How to apply:**

- Trigger: a new controller action, new entity, new workflow / state machine, or new significant cross-section integration. Bug fixes and small refinements don't need a spec.
- Create the file in the section's `Docs/features/` folder using the same general shape as the specs already there:
  - **Business context** — why this exists; which stakeholder asked; what problem it solves.
  - **User stories** with acceptance criteria. Name the actor, triggering action and observable result. Work through a refusal, partial success or retry, including what was already saved. Context can carry across adjacent bullets.
  - **Data model** — link to the owning invariant for fields, relationships and transitions. Keep the effect on the reader here.
  - **Workflows** — cite the file path with the existing story ID or stable heading and link to a focused test when possible. A route or heading alone proves little. Check a meaningful outcome and the denied case where applicable.
  - **Related features** — cross-links to other spec docs and to the section's invariants doc (`Docs/<Section>.md`).
- Commit the spec in the same PR as the implementation, not as a follow-up. Splitting them defeats the point — a feature without its spec immediately drifts.
- If the change updates an *existing* feature, see [`post-fix-doc-check.md`](post-fix-doc-check.md) for the update-existing flow.

**Related:** [`post-fix-doc-check.md`](post-fix-doc-check.md), [`docs/sections/SECTION-TEMPLATE.md`](../../docs/sections/SECTION-TEMPLATE.md).
