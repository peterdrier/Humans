---
name: The API shows a person what the browser shows them
description: "Adding or changing an API or MCP read: it returns what the same person sees in the browser. A difference is a bug, except personal data may be held back from the API."
---

An API or MCP read gives a person the same data the browser gives them. If the two differ, that is a bug in one of them.

**Why:** Peter, 2026-12-02: "the underlying intention is that they match. The exceptional case would be PII we don't want to make easily exportable. It's a little bit less exported if we show something on the screen than if we let it out through an API to an LLM."

**How to apply:** Use the same service read and the same access check for both. The one allowed difference: personal data about other people may appear on screen and be left out of the API response, because the API makes bulk export easy. Never the other way round (the API showing more than the screen).

**Related:** [[mcp-person-export-allowlist]] — what may leave about a person.
