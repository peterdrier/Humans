---
name: "Analyzer exceptions: fix the structure"
description: "HARD RULE. An architecture analyzer (HUM*) fires: fix the structure, never suppress or allowlist it. `[DontFix]` is Peter-only."
---

When a Humans architecture analyzer fires, fix the architecture: move the service to its section, break the DI cycle, add the missing interface member. If the structure is genuinely incoherent at that point, report it; the PR does not ship until it is fixed.

**Never silence one.** No `#pragma warning disable HUM…`, no `[SuppressMessage]`, no `// ReSharper disable`, no `.editorconfig` severity override, no baseline `.txt` entry, no allowlist of names inside the analyzer. No memory atom that rationalises a specific suppression either. Language-level warnings (CS0414 and the like) follow normal C# practice.

**Permanent exceptions:** `Humans.Base.Attributes.DontFixAttribute` is Peter-only. Agents never add it; if a rule seems wrong, report it. An analyzer emits nothing for a matching `[DontFix]` declaration. There is no temporary downgrade attribute: architecture violations remain errors.

**Why:** centralised exception lists conflict on every merge and hide the debt away from the code. A suppression defeats the rule it silences.

**Related:** [`surface-budget-owner-applied`](../code/surface-budget-owner-applied.md) · [`brief-before-retiring-guardrails`](brief-before-retiring-guardrails.md) · [`our-rules-are-movable`](our-rules-are-movable.md)
