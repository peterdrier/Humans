<!-- freshness:triggers
  src/Sections/Humans.Notifications/**
-->
<!-- freshness:flag-on-change
  Notification fan-out semantics, meter-vs-stored distinction, owner eligibility, and inbox state machine — review when Notifications services/entities/controller change.
-->

# Notifications — Section Invariants

The bell counts unread personal deliveries. Outstanding actions appear separately in
**My work**. [Notification Board](features/notification-board.md) describes the routing
and [Notification Inbox](features/notification-inbox.md) the member journeys.

## Concepts

- **Outcome** (Informational) is personal news. Its category's inbox preference applies.
- **Prompt** (Actionable) announces eligible work once. Its owner supplies a key and the
  current destination. Reading never completes the underlying work.
- **Meter** is an authorized live count and a local link from an owning section. It can
  carry prompt keys. A work item can exist without any stored alert.
- **Acknowledgement** sets the caller's receipt. **Resolution** records that an owner
  ended an occurrence. Only the owner may resolve it.

## Data Model

### Notification

**Table:** `notifications`

| Property | Type | Purpose |
|----------|------|---------|
| Id | Guid | PK |
| Title | string (200) | Display title |
| Body | string (2000)? | Optional body text |
| ActionUrl | string (500)? | Optional URL for the action button |
| ActionLabel | string (max 50)? | Optional button label; stored only — not exported, no page renders it |
| Priority | NotificationPriority | Enum stored as string (50): `Normal`/`High`/`Critical` |
| Source | string (50) | The emitting section's `NotificationSourceDefinition.Name` — see below |
| SourceKey | string (128)? | Required for prompts. Source and key identify the owner’s action |
| Class | NotificationClass | Enum stored as string (50): `Informational`/`Actionable` |
| TargetGroupName | string (100)? | Legacy broadcast marker. Excluded from personal deliveries |
| CreatedAt | Instant | When emitted |
| ResolvedAt | Instant? | Set when the source ends an occurrence |
| ResolvedByUserId | Guid? | Bare cross-section id (User) — who resolved; no FK constraint, no nav |

**Indexes:** `(CreatedAt)`.

### NotificationRecipient

**Table:** `notification_recipients`

| Property | Type | Purpose |
|----------|------|---------|
| NotificationId | Guid | FK → Notification (Cascade); part of composite PK |
| UserId | Guid | Bare cross-section id (User); part of composite PK — no FK constraint, no nav |
| ReadAt | Instant? | Personal read state — set when this user has seen the notification |

**PK:** composite `(NotificationId, UserId)`. **Indexes:** `IX_NotificationRecipient_UserId` for badge-count queries. Only the aggregate-local `Notification` nav is kept; the cross-domain `User` id carries no FK constraint or nav.

### Notification sources

Each sender registers its own NotificationSourceContributor. Stored names are stable,
unique and at most 50 characters. Retire a source under its original name for cleanup.
A source definition supplies the preference category. The registry rejects duplicate and
invalid names and retains retired names for inbox suppression and cleanup. The emitter
rejects retired sources and unkeyed prompts.

## Actors & Roles

Any authenticated human, including before active membership, can read and acknowledge
their own alerts. The current context selects the user, following merges. An owner
determines which actions this person can take. Admin status alone confers no right to
another person's alerts. Anonymous and system callers receive no rows.

## Invariants

- The badge, popup, inbox and machine readers use the same unread set. Critical and
  high priority rows precede routine news in the browser. History contains read outcomes.
- The emitter canonicalizes recipients, skips tombstones and duplicates, and creates a
  separate delivery for each person. A retry of an open keyed prompt updates the copy
  without renewing its creation date or resetting its receipt. An owner resolves before
  starting a fresh occurrence. Merge collisions preserve either read receipt.
- NotificationMeterProvider evaluates each contributor for the caller once per request.
  A header with no candidate prompts skips the fanout. Only matching live keys allow a
  prompt to appear. Meter counts never increase the badge.
- A failed contributor leaves healthy work available and shows an incomplete state.
  Caller cancellation propagates. A failed check cannot silently acknowledge an item.
- Unresolved deliveries have a 30-day window on reads and in cleanup. Resolved deliveries
  expire after seven days. The cleanup job also removes unresolved retired sources.
  A retained delivery never controls how long its work remains open.
- Export includes the recipient's own delivery metadata. Retired and legacy broadcast
  content is redacted before cleanup. Erasure removes the receipt and orphaned message,
  and clears resolver attribution. No live queue or Problems data is persisted here.

## Negative Access Rules

A foreign or malformed selection cannot change a receipt. Expired, resolved or unverified
prompts cannot be followed. Only a server-selected local URL can receive a redirect.
Every destination independently authorizes access. No GET changes a receipt.

## Triggers

Owners send via INotificationEmitter after a business event and close the occurrence
via INotificationAutoResolve. Optional news follows InboxEnabled. Email remains
independent. CleanupNotificationsJob runs daily at 04:40.

## Cross-Section Dependencies

Users supplies current accounts and aliases. Email supplies preferences. Owners supply
definitions and live work through fanout. GDPR requests export and erasure through
IUserDataContributor. IUserMerge moves receipts and resolver attribution.

## Design Rationale

Personal receipts survive reloads and restarts. Live eligibility prevents a stale grant,
assignment or permission from keeping a badge lit. Operational exceptions belong to the
[Problems panel](../../Humans.Problems/Docs/Problems.md).

## Architecture

Only the [repository](../Data/NotificationRepository.cs) accesses the tables.
[Data access](data-access.md) describes the scoped service boundaries.

### Routes

| Method | Route | Effect |
| --- | --- | --- |
| GET | /Notifications | Unread, work or history with optional literal search |
| GET | /Notifications/Popup | Unread items and a separate work count |
| POST | /Notifications/MarkRead/{id} | Acknowledge one delivery |
| POST | /Notifications/MarkAllRead | Acknowledge the submitted result IDs |
| POST | /Notifications/ClickThrough/{id} | Recheck eligibility, acknowledge and follow |

All writes require antiforgery tokens. A failed write leaves the current page intact.

### Machine inbox read

INotificationInboxRead returns the caller's unread items and a separate work projection.
Backdoor and MCP never receive prompt keys. Backdoor returns 503 when incomplete. MCP
reports a retryable tool error. Filtering and limits apply after authorization.
