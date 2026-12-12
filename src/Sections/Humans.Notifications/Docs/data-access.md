# Notifications — Data Access

## Notifications

Project: `src/Sections/Humans.Notifications`; services under `Services/`,
repository under `Data/`.
**DbContext:**
`NotificationsDbContext`. `NotificationRepository` injects
`IDbContextFactory<NotificationsDbContext>` directly. Owns
`Notifications`, `NotificationRecipients`.

### NotificationService (Scoped)

Repository: `INotificationRepository`.

| Table | R/W |
|-------|-----|
| Notifications | R/W |
| NotificationRecipients | R/W |

Implements owner-driven resolution and account merge. It has no dependency on the
meter contributors that may themselves need to resolve deliveries.

### NotificationEmitter (Scoped)

Reads recipient and preference data through Users and Email. Uses the repository to
create individual deliveries or refresh an open prompt while preserving its receipt.

### NotificationInboxService (Scoped)

Reads deliveries for the signed-in account, intersects prompts with live meter keys,
and writes only the selected receipts through the repository. Owns source and age
cleanup, GDPR export and erasure.

### NotificationMeterProvider (Scoped)

Collects each registered contributor's authorized work once per caller per scope.
The owning services perform their own reads. No repository or persistent cache.

### NotificationInboxRead (Scoped)

Projects the same inbox result for Backdoor and MCP. No repository.
