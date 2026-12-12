---
name: screen-rules-exempt-view
description: A view that must show a screen-rule break on purpose (the rules guide's "don't" examples) or is no app screen (a print document) carries `@* screen-rules: exempt (why) *@`; nothing else may silence HUM0058-HUM0071.
---

The screen-rule analyzers (HUM0058-HUM0071, `docs/architecture/code-analysis.md`) skip a whole view that holds `@* screen-rules: exempt (why) *@`. Use it only for a view that shows a bad example on purpose, or that is not an app screen (a print document outside the layout). Never to quiet an ordinary page: fix the page.

**Why:** Peter, 2026-12-11: no baseline and no allowlist file for the screen rules; the guide page at `/Development/ScreenRules` must render "don't" examples. An in-file marker with its reason is greppable and reviewed where it is added.

**How to apply:** one line near the top of the view, with the reason in the parentheses. Grep `screen-rules: exempt` to audit them.
