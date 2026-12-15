---
name: Holded contact PUT is a full replacement
description: "Never update a Holded contact with a partial body: `PUT /contacts/{id}` resets every omitted field and mints a new creditor account. Use a linked contact as is."
---
Never send `PUT /api/v2/contacts/{id}` with a partial body. Once a member is linked to a Holded contact, use that contact id as is; only a member with no contact gets a POST.

**Why:** Holded's v2 contact update is a full replacement ("any field you omit from the request body will be reset to its default value"). An expense-report push that PUT name/trade name/IBAN reset `supplier_record`, and the next purchase doc minted the member a second creditor account (40000004 → 40000060, 2026-09-21), orphaning their history and silently rebinding them. Omitting `type` to "preserve" it had the same inverted assumption.

**How to apply:** `EnsureCreditorContactAsync` skips Holded entirely when a binding or seed carries a contact id. `HoldedClient.CreateContactAsync` is create-only. The one contact update is `IHoldedWrite.UpdateContactIdentityAsync` (read-merge-write of the whole contact, refused unless it still carries the expected `supplier_record.num`; the GET's `{num, name}` records go back as bare numbers, which is all the PUT accepts), used by Finance's creditor link check; any new contact field change goes through it, never a hand-built PUT body.
