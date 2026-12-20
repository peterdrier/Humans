---
name: Clear a ReSharper warning on deliberate code in its settings, not the code
description: "A ReSharper warning flags a name or pattern chosen on purpose: teach the tool (abbreviation list, tests-only severity) rather than renaming or rewriting; no need to ask."
---

When a ReSharper warning fires on something chosen on purpose, clear it in ReSharper's settings, not by changing the code, and don't ask Peter first.

**Why:** Peter, 2026-12-20, on peterdrier/Humans#2582: taught ReSharper `LLM` and `ICAL` as abbreviations instead of renaming `LLMsService` or `ICalFeedService`, and turned two warnings off under `tests/` only because the flagged pattern is the test's point. Both cards only had to be asked because no rule said this; he had already kept the `ICal*` names on 2026-12-01.

**How to apply:**
- **An acronym in a name** (`InconsistentNaming`): add it to the abbreviations in `Humans.slnx.DotSettings`.
- **A pattern that is a test's point** (a fake reading a flag the test flips; explicit caller-info arguments in logging tests; disposed captured variables): severity `none` in the `[tests/**.cs]` block of `.editorconfig`, with a one-line reason. It stays on for `src/`.
- **Not for** real defects, or for hits in `src/`: those get fixed, or listed on the issue for Peter's sign-off.

**Related:** [[names-short-no-and]]
