---
name: Documentation has one source of truth
description: "Writing or moving documentation: each fact lives in one doc. Other docs link to it or give a different view; they never restate it. Two copies is usually one too many."
---

Every fact about the system is written down in exactly one place. A second doc that needs it links there. Finding the same thing in two docs means one of them is deleted, not synced.

**Why:** Peter, 2026-12-02: "we want to have a single source of truth for even documentation, so things are not duplicated in multiple places. We might have different views of things, use cases in some places and functional docs in others, but we don't want things copied in 5 places that need to be kept in sync. Even 2 places for most things is too many."

**How to apply:** Before writing, find where the fact already lives ([`META.md`](../META.md) says what belongs where; a section's invariants live in its `Docs/<Section>.md`). A different view of the same thing is fine when it adds something the source does not have: a use case, a how-to, a help guide in member language. A paragraph that says the same thing in other words is a copy. Copies found in passing go in the debt ledger or are deleted in a docs-only PR.

**Related:** [`no-derived-aggregates-in-docs`](no-derived-aggregates-in-docs.md)
