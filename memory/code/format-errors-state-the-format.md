---
name: A format rejection states the expected format
description: "Rejecting a typed or imported value for its format (number, date, amount): the message gives the expected format with an example, and says comma or dot. Never a bare \"bad format\"."
---

Any message that rejects a value because of its format tells the person the format to use, with an example. For numbers and amounts it says whether a comma or a dot is the decimal mark.

**Why:** Peter, 2026-12-02: people have a Spanish-format computer and an American-format Excel, and paste what they get. "Any place we say bad format, we have to tell them what the format is, so we're not chasing ghosts."

**How to apply:** Applies to form validation, CSV and spreadsheet imports, and API errors alike. Build the example from the same culture or format the parser uses, so the message cannot drift from what is accepted ("Use a comma for decimals, for example 1.234,56"). One message per cause still holds ([`one-cause-messages`](one-cause-messages.md)).
