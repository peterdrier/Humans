---
name: enforcer-must-see-the-bug
description: Proposing an analyzer or arch test: it must flag the bug itself. A proxy check whose hits are mostly harmless is not built; review enforces the rule.
---

An analyzer or architecture test is built only when it can tell the bug from harmless code. If the check can only see a proxy (who injects a type, which file a call sits in) and most of its hits would be fine code, don't build it: the written rule stays, and review enforces it.

**Why:** Peter, 2026-12-08, peterdrier/Humans#2869: a "only the cached service may inject the repository" analyzer would have hit about 40 classes, mostly read-only siblings, while the real bug is a write that skips the cache. Since an Error analyzer ships only after every hit is fixed ([`universal-enforcement-over-per-section`](universal-enforcement-over-per-section.md)), a noisy proxy forces reshaping sections for nothing. He closed it: "Yes, drop it and close".

**How to apply:** before proposing an enforcer, count its hits on main and sort them into real bugs and harmless cases. Mostly harmless: drop the enforcer, no question needed.
