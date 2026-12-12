<!-- freshness:triggers
  src/Sections/Humans.Users/Controllers/ProfileController.cs
  src/Sections/Humans.Users/Views/Profile/Index.cshtml
  src/Sections/Humans.Gdpr/Views/User/**
  src/Sections/Humans.Email/Views/CommunicationPreferences/Index.cshtml
  src/Sections/Humans.Gdpr/Services/GdprService.cs
  src/Sections/Humans.Users/Services/AccountDeletionService.cs
  src/Humans.Base/Gdpr/DeletionGracePeriod.cs
  src/Sections/Humans.Consent/Views/MyData/Index.cshtml
  src/Sections/Humans.Onboarding/Views/Guest/Index.cshtml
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

Choose who can see your details, download your account data or request deletion.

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

## Download your account data

On **Profile → My Data** (`/Consent/MyData`), select **Download My Data**.
The JSON file can include your profile, consents, team history and records
from accounts merged into yours. Some fields are masked. If the download
fails, try again. Without a profile, use the download on your guest page.

## Delete your account

- **When you request deletion**, your roles and team memberships end
  immediately. Cancelling later won’t restore them automatically.
- **Check the erase date** on My Data or your pending deletion page.
  Erasure can start as soon as **21 days** after your request. A ticket
  can delay it until after the event. Even a ticket you receive later
  can extend the wait when the system checks again.
- **Changed your mind?** Sign in and cancel **before the date shown**.
  You can also follow the link in your confirmation email.
- **Once erasure starts**, the system removes or anonymises personal data
  section by section. You cannot undo completed erasure.
- **Your `@nobodies.team` account is suspended** as part of that, and your Google
  access (drives, group emails) falls away on the normal sync cycle once you've
  left your teams.
- A few records survive, without your name attached: the association's register
  of who was a member, held which role and covered which shift in which year
  (Spanish association law), the accounting and expense books (Spanish tax and
  commercial law), and the consent and audit logs that prove we were allowed to
  hold your data in the first place — and that we erased it.

## Quick answers

| If you're wondering… | Here's the answer |
|---|---|
| Who can see my phone number? | Only who you allow — set it per field on `/Profile/Me/Edit` |
| Can I stop the marketing/update emails? | Yes — Profile → Communication preferences. A few essential ones stay on |
| How do I download my account data? | Profile → My Data → Download My Data |
| Can I delete my account? | Yes. Read [what changes immediately](#delete-your-account) before you request it. |
| I requested deletion by mistake | Sign in and cancel before the scheduled date. You’ll need to rejoin your teams and request your roles again. |
| Someone's messaging me and I don't want it | Turn off Facilitated Messages in your communication preferences |

## Related

- [Profiles](Profiles.md) — the full reference on profiles, visibility, and
  email management.
- [Legal & Consent](LegalAndConsent.md) — the documents you agreed to and how
  consent is recorded.
