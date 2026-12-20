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

**Exception, the finance read tools:** `holded_accounts`, `sepa_transfers` and `creditor_ledger` return the legal name Holded holds (account name, payee, contact), as their pages show it. Peter, 2026-12-14: "the accounts can/should come back with name. anyone who can use this tool has access to that info"; 2026-12-20: "anybody doing this finance bit needs their real name because they're comparing things against the bank account … we don't need to obscure names here." It covers names in finance tools and nothing else: no email, phone, address or tax code, and no other tool, without Peter saying so.

**How to apply:** Build the response from a DTO that names only allowed fields; never serialize `UserInfo`, `ProfileInfo` or a service DTO wholesale. The filter does not consult the caller's roles. Search results carry no match field or snippet, since an admin-mode match could quote a private field. Test that a person with private data set returns none of it.

**Related:** [[api-matches-browser]], [[mcp-tools-per-person]]
