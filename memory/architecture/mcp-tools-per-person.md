---
name: Each person sees only the MCP tools they may use
description: Adding an MCP tool: gate it so only people allowed to use it see it. Reads go to whoever sees the same in the browser; writes only to those allowed to make them. Never ask Peter who should see a tool.
---

A person's MCP tool list holds exactly the tools they may use. A read goes to everyone who sees that data in the browser ([[api-matches-browser]]); a write goes only to people allowed to make that write. Split a section's tools by audience — a read tool for members, write tools for managers — rather than listing a tool and refusing inside it.

**Why:** Peter, 2026-12-07: "users only get the MCP tools that are allowed for them … seeing which tasks are available would go to everybody because that's a read-only thing … This should not have been a question to me."

**How to apply:** Gate each tool class with the narrowest `[Authorize]` policy that admits exactly its audience (Backdoor's scope gate hides and refuses a tool the caller's policy fails). If no policy expresses the audience, add one in the owning section. The service and its access checks still guard every call; the gate only decides who sees the tool.
