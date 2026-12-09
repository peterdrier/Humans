---
name: audit-pii-subject-allowed
description: An audit description may carry personal data only of the entry's own subject; name anyone else through the target id, never in the text.
type: code
---

An audit description may contain personal data only of the entry's **subject** (Peter, 2026-08-19). "Bob's phone number changed to X" is Bob's data on Bob's row, even when Peter made the change. Anyone else the entry is about goes in `targetId`/`targetType`, never in the text: the audit pages render subject and target as people from their ids, so a name in the prose is redundant, and it is the part that leaks. Unmasked is fine for the subject's own data: "Peter set Dani's IBAN to ES12…" stays, because tracing a wrong value typed on someone's behalf needs what was typed.

**Why:** a person's GDPR export carries the descriptions of rows that name them as subject or target, so a third party's name or address in the text is disclosed to them, and erasure deletes rows by id, so data with no id behind it outlives the person. An unmasked carve-out: a member changing their own data keeps the masked convention (nobody needs to trace it). This is the one exception to [`iban-mask-in-logs`](iban-mask-in-logs.md), and it covers audit only, never logs or error messages.

**How to apply:**

- Subject is a team, line, request or other thing: name the person with `targetId: userId, targetType: AuditSubjectTypes.User` and leave the name out ("Added to {team} by system sync", `SystemTeamSyncJob`).
- An account known only by address (a Workspace account): resolve its linked human and make them the subject; fall back to `Guid.Empty` only when nobody is linked (`GoogleAdminService.TryFindLinkedUserIdAsync`).
- Names of things (teams, products, events) are not personal data and may stay.
- No analyzer (Peter, 2026-08-19): section-doctor's conformance thread checks it (`audit-description-subject-pii` in `docs/architecture/section-conformance.yml`).

Live example of the carve-out: `ExpensePayeeIban.DescribeIbanChangeAsync`.
