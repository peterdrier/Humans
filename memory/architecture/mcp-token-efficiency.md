---
name: MCP token efficiency is the second requirement
description: Any change to MCP tools: token cost comes second only to working. Fewest tools (one per audience per section, with an action parameter, never one per button), terse schemas, Markdown results, and measured before/after numbers in the PR.
---

Every MCP change is judged first on whether it works and second on how many tokens it costs the agent using it. Count them unprompted, every time.

**Why:** Peter, 2026-12-07, after a Tasks build shipped 15 tools, one per page button: "the token efficiency of the MCP server is like the second most important thing beyond the functionality working … I shouldn't have to remind you every time."

**How to apply:**
- Fewest tools. A section gets one tool per audience ([[mcp-tools-per-person]]), and that tool takes an `action` parameter. Never mirror controller actions or buttons one-to-one. A new tool needs a reason a parameter on an existing one can't serve.
- Terse schemas. Short descriptions, no repeated prose, optional parameters with defaults the agent rarely has to set.
- Lean results. Use Markdown tables for lists and `key: value` lines for one record, never verbose JSON. Return only the fields the agent needs, with burner names and ISO dates.
- Measure. Give the tool-list and per-tool schema tokens before and after in the PR. `McpToolBudgetTests` is the floor, not the target. Raising a budget is Peter's call.
- Briefing a worker on MCP work: put these rules in the brief.
