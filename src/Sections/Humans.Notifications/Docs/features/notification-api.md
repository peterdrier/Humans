<!-- freshness:triggers
  src/Sections/Humans.Notifications/**
  src/Sections/Humans.Notifications.Contracts/**
  src/Sections/Humans.Backdoor/Controllers/BackdoorNotificationsController.cs
-->

# Notifications machine API

An external integration can check pending notices and live work queues for the person it represents. [Notifications.md](../Notifications.md#machine-inbox-read) owns the current read and response contract; [Backdoor.md](../../../Humans.Backdoor/Docs/Backdoor.md) owns key eligibility and authentication.

## Use Cases

- An Admin or Board member's authorized integration reads their unread, unresolved inbox and role-relevant meters without opening the app.
- The integration follows an item's link to its owning workflow when a person needs to act. Polling alone leaves read and resolution state unchanged.
- A signed-in person's assistant uses the read-only notifications MCP tool to inspect that caller's notices and meters, without selecting another person's inbox.

[Notification Inbox](notification-inbox.md) describes the browser journey. The [Notification Board proposal](notification-board.md) keeps personal alerts and live work separate on both surfaces.
