<!-- freshness:triggers
  src/Sections/Humans.Users/Controllers/ProfileController.cs
  src/Sections/Humans.Users/Views/Profile/Index.cshtml
  src/Sections/Humans.Gdpr/Views/User/**
  src/Sections/Humans.Email/Views/CommunicationPreferences/Index.cshtml
  src/Sections/Humans.Gdpr/Services/GdprService.cs
  src/Sections/Humans.Users/Services/AccountDeletionService.cs
  src/Sections/Humans.Users/Services/ContactFieldService.cs
  src/Sections/Humans.Email/Services/CommunicationPreferenceService.cs
  src/Sections/Humans.Users/Jobs/ProcessAccountDeletionsJob.cs
  src/Sections/Humans.Users/Domain/ContactField.cs
  src/Sections/Humans.Email/Domain/CommunicationPreference.cs
-->
<!-- freshness:flag-on-change
  Per-field visibility options, communication preference categories, data export contents, and the deletion/cancel window. Review when privacy views, GDPR export, or account deletion flows change.
-->

# Your data & privacy

It's your information, and you're in control of it. This page covers the three
things people ask most: **who can see my details, how do I get a copy of
everything, and how do I delete my account.**

## Who can see your details

You decide, field by field. For each contact handle (phone, Signal, WhatsApp,
and so on) and each email address on your profile, you pick **who's allowed to
see it**:

- **Board only** — just the Board.
- **Coordinators and Board** — team coordinators plus the Board.
- **My teams** — only people who share a team with you.
- **All active humans** — anyone active in the system.

You set these on your profile's edit page (`/Profile/Me/Edit`); email addresses get theirs on the Emails page (`/Profile/Me/Emails`). When someone
looks at your profile, they only see the things your settings allow — so you can,
say, share your Signal with everyone but keep your phone number to the Board.

There's also a **Send Message** button on profiles that lets people email you
*without either of you seeing the other's address*. Don't want that? Turn off
"Facilitated Messages" in your communication preferences and the button
disappears from your profile.

## Choosing which emails you get

Go to **Profile → Communication preferences**
(`/Email/CommunicationPreferences`). You can turn most kinds of email on or
off — team updates, volunteer updates, governance, marketing, and so on.

A couple are always on because they're essential (system messages, and discount
codes you've been given). And if you have a ticket for this year, ticket emails
stay on so you don't miss anything important about getting in.

## Get a copy of everything

Go to **Profile → My Data** (`/Consent/MyData`) and choose **Download My
Data**. You get a single file with **everything** the system holds about you —
your account and emails, profile, contact details, team history, roles, consents,
shift sign-ups, ticket info, notifications, the emails we've sent you, and the
log entries you appear in.
It's there whenever you want it, no need to ask anyone.

## Delete your account

Also on **Profile → My Data**. Here's exactly what happens when you ask to
delete:

- **Straight away:** you're removed from your teams and any roles, and you start
  losing the access that came with them.
- **Until the erase date:** you can still sign in, and you can **change your mind and
  cancel** the deletion. The erase date is shown when you ask (a few weeks later) — or, if you hold a
  ticket for an event that hasn't finished yet, its post-event hold date, whichever is
  later. A ticket you get after asking pushes the erase date out the same way.
- **After the erase date:** your personal information is automatically erased
  (anonymised) in the background, section by section — profile, contact details,
  emails, photo, tickets, issue reports, messages, survey answers, the lot.
- **Your `@nobodies.team` account is suspended** as part of that, and your Google
  access (drives, group emails) falls away on the normal sync cycle once you've
  left your teams.
- A few records survive, without your name attached: the association's register
  of who was a member, held which role and covered which shift in which year
  (Spanish association law), the accounting and expense books (Spanish tax and
  commercial law), and the consent and audit logs that prove we were allowed to
  hold your data in the first place — and that we erased it.

So nothing is rushed, and you have at least a full month to undo it if you change your
mind.

## Quick answers

| If you're wondering… | Here's the answer |
|---|---|
| Who can see my phone number? | Only who you allow — set it per field on `/Profile/Me/Edit` |
| Can I stop the marketing/update emails? | Yes — Profile → Communication preferences. A few essential ones stay on |
| How do I get everything you have on me? | Profile → My Data → Download My Data |
| Can I delete my account? | Yes — Profile → My Data. You can cancel during the [grace period](../../src/Sections/Humans.Gdpr/Docs/Gdpr.md#deletion-grace-period) before anything is erased — longer if you hold a ticket for an event that hasn't finished yet (until its post-event hold date) |
| I deleted by mistake | Sign in before the erase date (shown on My Data; later if you hold a ticket) and cancel the deletion. After that it's done |
| Someone's messaging me and I don't want it | Turn off Facilitated Messages in your communication preferences |

## Related

- [Profiles](Profiles.md) — the full reference on profiles, visibility, and
  email management.
- [Legal & Consent](LegalAndConsent.md) — the documents you agreed to and how
  consent is recorded.
