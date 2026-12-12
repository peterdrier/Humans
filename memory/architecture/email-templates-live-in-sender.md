---
name: Email templates live in the sending section
description: "Adding or editing an email template: build it in the sending section (own resx, own tests, an IEmailPreviewContributor), never in the Email crosscut."
---

# Email templates live in the sending section

A section that sends mail owns its templates: an internal `<Section>Emails` builder
returning a ready `EmailMessage`, its `<Section>_Email_*` keys in that section's own resx set in all
supported cultures, its tests in `tests/Humans.<Section>.Tests`, and an `IEmailPreviewContributor`
registered from `Section.Register` so the template shows in `/Email/EmailPreview`. Email keeps
the mechanics only — `EmailMessage`, `IEmailService.SendAsync`, the outbox, transport, branded
wrapper, unsubscribe, `CultureScope`, and the `EmailMessage.Urgent` flag.

**Why:** Email is a crosscut, so it must carry no section-specific logic
([`crosscut-purity`](crosscut-purity.md)). Hosting every section's copy made
`IEmailMessageFactory` a 32-method catalogue of other sections' verbs, put 71 `Email_*` keys ×
6 cultures in the crosscut's resx, and forced Email to reference Events, Tickets and Campaigns
contracts — the direction the rule forbids (peterdrier/Humans#1651, design signed off
2026-09-10).

**How to apply:**

- New template: build it in the sending section, render inside
  `using (new CultureScope(culture))` over that section's `IStringLocalizer`, HTML-encode
  substitutions with `WebUtility.HtmlEncode`, and add a sample to that section's
  `IEmailPreviewContributor`. Never add a method to `IEmailMessageFactory`, and never add an
  `Email_*` key to `EmailResource.*.resx`.
- Mail a human is waiting on: set `Urgent: true` on the `EmailMessage`; that one flag drives both
  the immediate drain and the outbox batch priority. Email keeps no list of urgent templates
  (nobodies-collective/Humans#1247).
- The gallery is a fan-out: Email never lists which sections contribute
  ([`fanout-spokes-name-themselves`](fanout-spokes-name-themselves.md)).
- `FacilitatedMessage` is the one template that stays in Email — a generic person-to-person
  relay with no section vocabulary. It is all `IEmailMessageFactory` has left; `IEmailRenderer`,
  `EmailContent` and the gallery's static table are gone (peterdrier/Humans#1651).

**Related:** [[crosscut-purity]], [[fanout-spokes-name-themselves]],
[[resource-key-prefix-matches-section]].
