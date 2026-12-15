---
name: MCP exports a fixed set of a person's fields, whoever asks
description: "HARD RULE. An MCP tool or API returning anything about a person: only the export allowlist leaves, the same for every caller, Admin included. Never pass UserInfo through."
---

Data about a person leaves through MCP or the API only from this list, the same for every caller, Admin and Peter included:

- burner name and id
- public profile text: bio, pronouns, city, contribution interests, burner CV
- contact fields and emails the person set to visible to all active profiles
- their activity in the system: roles, teams, shifts, workshops, log messages, audit entries

Never private contact fields or emails, legal name, birthday, health, emergency contact, or anything else not listed.

**Why:** Peter, 2026-12-09: "we're allowed to show it on the screen, but we're not allowed to export it … even for full admin (me). hard rule." A service hands the code more than the screen may show, and the screen more than the front door may send.

**Exception, one tool only:** `holded_accounts` returns each Holded ledger account with the name Holded holds, including accounts named after a contact. Peter, 2026-12-14: "the accounts can/should come back with name. anyone who can use this tool has access to that info". It covers ledger account names in that tool and nothing else; do not stretch it to other tools or fields without Peter saying so.

**How to apply:** Build the response from a DTO that names only allowed fields; never serialize `UserInfo`, `ProfileInfo` or a service DTO wholesale. The filter does not consult the caller's roles. Search results carry no match field or snippet, since an admin-mode match could quote a private field. Test that a person with private data set returns none of it.

**Related:** [[api-matches-browser]], [[mcp-tools-per-person]]
