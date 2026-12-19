---
name: An upgrade that breaks a library swaps the library, without asking
description: "A dependency upgrade breaks a component and a better-maintained one does the same job: swap it in the upgrade work. Peter owns the behaviour, not the library."
---

When upgrading a dependency breaks something built on it, and a maintained replacement keeps the same behaviour, the replacement is part of the upgrade. It is not a question for Peter.

**Why:** Peter, 2026-12-19, on jQuery 4 breaking the unobtrusive validation script (nobodies-collective/Humans#1381): "We don't have to use jQuery. The functionality is what we want. I don't care the implementation as long as it's good. Like, don't give a shit to replace something that was working. But if upgrading from 3 to 4 means we have to switch to this thing that's actually better, then why are we even having this conversation?"

**How to apply:**

- The bar is the behaviour users get. Keep it whole (the instant browser check, in that case) and the library choice is yours.
- Don't replace something that works for its own sake. The trigger is an upgrade that needs it.
- Holding back an upgrade because a dependent part breaks is a stopgap: file the swap as work, never as a `question`.
- A new vendored library still updates the About page ([`about-page-license-attribution`](about-page-license-attribution.md)).
