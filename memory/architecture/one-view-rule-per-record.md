---
name: Whoever may view a record sees all of it
description: "Deciding which parts of a record (e.g. an expense report) a viewer sees: no per-field splits by role. Only secrets like a full IBAN are held back; masked is fine."
---

Permission to view a record shows the whole record. Don't split its fields by who is looking (payment half for the submitter, push half for finance). Only a secret identifier such as a full IBAN stays restricted; its masked form is shown to every viewer.

**Why:** Peter, 2026-12-05, on peterdrier/Humans#2834: "if you can, somebody can see somebody's expense report. There's no separation for payment. ... It should be the same rule across the board. The IBAN though, that's separate ... The obfuscated IBAN is fine, but the full IBAN should be restricted." The per-field splits had drifted between the browser and the API.

**How to apply:** One view check per record, used by the browser and the API alike ([[api-matches-browser]]). A new field-level restriction needs a secret of the full-IBAN kind, not a role preference.
