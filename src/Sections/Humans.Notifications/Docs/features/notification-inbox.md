<!-- freshness:triggers
  src/Sections/Humans.Notifications/**
  src/Sections/Humans.Notifications.Contracts/**
  src/Sections/Humans.Email/Domain/CommunicationPreference.cs
  src/Sections/Humans.Notifications/Jobs/CleanupNotificationsJob.cs
-->
<!-- freshness:flag-on-change
  Notification entities, dispatch methods, source list, resolution semantics, or InboxEnabled suppression may have shifted.
-->

# Notification Inbox

Humans need one place to find actionable work and recent notices. [Notifications.md](../Notifications.md) owns the current stored inbox, shared resolution, read state, preferences, retention and meter contracts. The [notification board](notification-board.md) is a planned replacement, not the current runtime.

## Use Cases

- A human notices the bell badge, opens its popup and follows an item to the work it describes. Opening or marking an item read clears it from the popup without resolving the underlying item.
- A human opens the full inbox to search and filter notices, inspect the reason and any role audience, and return to older or resolved items.
- A recipient resolves an actionable group item after handling it; other recipients can see that the shared work was handled and by whom. Individual-target items remain independent.
- A human dismisses informational notices they no longer need, or selects several eligible items for bulk resolution or dismissal. A failed bulk request retains the selection and explains the failure.
- A coordinator or role holder follows a live work-queue meter to pending work in its owning section.
- A human changes optional inbox preferences through [Communication Preferences](../../../Humans.Email/Docs/features/communication-preferences.md), while actionable work remains deliverable.

## Related

[Notifications machine API](notification-api.md) describes external reads of the same person's unread inbox. [Notification Board](notification-board.md) proposes personal acknowledgement and a separate live work list.
