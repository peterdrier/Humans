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

The [bell](../Notifications.md) counts personal unread alerts. Opening the popup leaves
them unread. Open an alert or mark it read, including one with no link. Mark all read
covers only the items on screen. Search narrows the action to the matching results.
A later arrival remains unread.

**My work** remains accessible even when the bell reaches zero. It groups current work
by owner and explains why it appears. Completing the action or losing access removes
the entry. Reading a prompt affects only the reader.

**History** keeps read outcomes for up to 30 days. [Communication preferences](../../../Humans.Email/Docs/features/communication-preferences.md)
control optional news. The [routing table](notification-board.md#routing-by-owner)
explains which actions also generate a prompt. The [machine API](notification-api.md)
is read-only.
