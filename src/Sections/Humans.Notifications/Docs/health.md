<!-- freshness:triggers
  src/Sections/Humans.Notifications/**
  src/Sections/Humans.Notifications.Contracts/**
  tests/Humans.Notifications.Tests/**
-->

# Notifications — target shape

Derived fresh each section-doctor run, before any scan. History at the bottom.

## 1. What the section does

The [bell and inbox](features/notification-inbox.md) surface unread personal alerts and
authorized live work separately. A person can clear the bell while work remains open.

## 2. The shapes

| Question | Contract |
| --- | --- |
| Who receives personal news or a prompt? | INotificationEmitter |
| Which occurrence ended? | INotificationAutoResolve |
| What can this viewer act on? | INotificationMeterContributor |
| What should a machine client see? | INotificationInboxRead |
| How are receipts exported, erased and merged? | IUserDataContributor and IUserMerge |

## 3. Structure

[Data access](data-access.md) describes the singleton repository and scoped services.
The write services have no dependency on contributors. Live work is evaluated per request.

## 4. Invariants

[Notifications](Notifications.md) defines delivery, access, acknowledgement and retention.
Reading one alert never changes someone else's receipt. A failed owner read produces an
incomplete state. Work survives the 30-day alert window.

## 5. Seams

[Notification Board](features/notification-board.md) records ownership and source keys.
[Problems](../../Humans.Problems/Docs/Problems.md) collects operational exceptions independently.

## 6. Deliberately not done

There is no role-wide send, stored work index, polling or shared dismissal. Digests stay in Email.

## History

| Run | Date | Headline | PR |
|-----|------|----------|----|
| 1 | 2026-08-26 | DI-cycle story corrected; doc names brought in line with the code | peterdrier/Humans#1527 |
| 2 | 2026-09-30 | One row shape; inbox reads stop loading co-recipients | peterdrier/Humans#1866 |
| 3 | 2026-11-03 | One outcome shape per transition; docs stop listing other sections' sources | peterdrier/Humans#2254 |
