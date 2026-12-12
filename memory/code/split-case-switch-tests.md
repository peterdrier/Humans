---
name: A test that switches on the case becomes one test per case
description: "Writing or reviewing a test whose body branches on a case name to run different checks: with about 3 to 5 cases, write one test per case. Around 50 cases stays one test."
---

A test that takes a case and then switches on it to run different checks is several tests wearing one name. With a handful of cases (a small state machine, about 3 to 5), write one test per case, each named for its rule.

**Why:** Peter, 2026-12-02: "If we've got a 3 to 5 case state machine, then this makes sense. If we had 50, then it wouldn't. The gray area is a gray area in the middle." Generally, not always.

**How to apply:** A theory whose rows all run the same checks is fine and stays a theory. The rule is about a body that does different things per case. In the middle range, use judgment; don't ask.

**Related:** [`no-magic-theory-parameters`](no-magic-theory-parameters.md), [`test-names-one-rule`](test-names-one-rule.md)
