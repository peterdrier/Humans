<!-- freshness:triggers
  src/Sections/Humans.Email/Services/CommunicationPreferenceService.cs
  src/Sections/Humans.Email/Controllers/CommunicationPreferencesController.cs
  src/Sections/Humans.Email/Controllers/UnsubscribeController.cs
  src/Sections/Humans.Email/Controllers/GuestAccountController.cs
  src/Sections/Humans.Email/Domain/CommunicationPreference.cs
  src/Sections/Humans.Email/Data/CommunicationPreferenceConfiguration.cs
-->
<!-- freshness:flag-on-change
  Category list, always-on/locked rules, ticketing lock, or facilitated-message opt-out behavior may have shifted.
-->

# Communication Preferences

Members and email recipients need control over optional communications without losing essential account or ticket messages. [Email.md](../Email.md) owns the category roster, defaults, locks, channel semantics, tokens, audit attribution, merge and erasure rules.

## Use Cases

- A signed-in member changes a category's email preference on their own preference page and receives save or failure feedback.
- A profileless recipient opens an unsubscribe link to manage preferences without completing member signup.
- A recipient uses their mail client's one-click unsubscribe action instead of opening Humans.
- A guest-page visitor changes either available channel. A pending save temporarily disables the affected row; a failed save restores the previous value.
- A ticket attendee sees why ticket communications cannot be disabled in the editor; recipients without a match can change that category.
- A member opts out of facilitated messages so other members cannot initiate a message to them through Humans.
- A user administrator reviews a member's preferences read-only while supporting them.

## Related Features

[Notification Inbox](../../../Humans.Notifications/Docs/features/notification-inbox.md) describes the recipient's in-app alert experience.
