<!-- freshness:triggers
  src/Sections/Humans.MailingList/**
-->
<!-- freshness:flag-on-change
  Audience membership rules, the universal Marketing opt-out and pending-deletion exclusions, stable audience keys,
  segmentation counting rules and the AdminOnly gate.
-->

# Mailing List — Section Invariants

The vendor-neutral home for mailing-list audiences. `Humans.MailerLite` is the provider adapter behind it.

## Concepts

- **Audience** — a code-defined list of humans (`AudienceBase` subclass) with a stable `Key`. Providers mirror each one into their own list; MailerLite maps keys to `"Humans - "` groups. The audiences: `ticket-no-shifts`, `has-shift` (plus `-setup`, `-event`, `-strike` by period), `has-ticket`, `marketing`, `marketing-no-ticket`.
- **Current-event ticket holder** — a matched attendee, Valid or CheckedIn, on an order for the active vendor event (`CurrentEventTicketHolders`, the one definition every ticket audience reads).
- **Audience segmentation** — every account counted by whether it has a profile and whether it holds a matched ticket, optionally for one ticket-purchase year: totals for with profile, with ticket, both and neither.
- **Provider adapter** — a vendor section that pushes audiences to an outside mailing service. MailerLite is the only one; it stays its own project ([`vendor-connectors-own-sections`](../../../../memory/architecture/vendor-connectors-own-sections.md)).

## Routing

- `/MailingList/Admin/Audience` — audience segmentation, filterable by `?year=`.

## Actors & Roles

| Actor | Capabilities |
|-------|--------------|
| Admin | View audience segmentation |

## Invariants

- Every audience excludes humans who **explicitly opted out** of Marketing and humans waiting out their deletion grace period, whatever the provider. Applied once in `AudienceBase.ComputeMemberUserIdsAsync` after the subclass computes its raw set. No Marketing preference, or opted in, is kept. Pinned by `AudienceBaseTests`.
- `marketing` and `marketing-no-ticket` keep explicit opt-ins only; no Marketing preference is excluded.
- Shift audiences count Pending and Confirmed signups (`ShiftUserSummary.HasShift`); Refused, Bailed, Cancelled and NoShow don't. Setup is the Build period.
- Audience keys are stable: providers key their sync state by them. The key list and its order are pinned by `MailingListServiceTests.GetAudiences_RegisteredSection_ListsStableKeysInPushOrder`.
- `GetMemberUserIdsAsync` throws `KeyNotFoundException` for an unknown key.
- Segmentation counts orders with either a matched buyer or a matched attendee, in both ticket counts and available purchase years. Wholly unmatched orders add no filter years.
- Year filtering uses UTC purchase dates and counts each matched account once.
- The service returns aggregates unsorted; the controller orders available years newest first.
- Breakdown progress widths use invariant decimal points in CSS under every culture (pinned by `AudienceViewTests`).
- A cancelled request propagates rather than becoming an error redirect.

## Negative Access Rules

- Board, UsersAdmin and every other non-Admin role **cannot** open `/MailingList/Admin/*`.

## Triggers

None — this section only computes; providers push.

## Cross-Section Dependencies

- **Users**: `IUserService.GetAllUserInfosAsync` — every account and whether it has a profile; `GetUserInfosAsync` — pending deletions in an audience.
- **Tickets**: `ITicketService.GetTicketOrdersAsync` — orders with their matched buyer and attendees.
- **Shifts**: `IShiftView.GetUsersAsync` — cached per-user shift signups.
- **Email**: `ICommunicationPreferenceService.GetPreferencesForCategoryAsync` — the Marketing preferences.

## Architecture

**Owning services:** `MailingListService`, `AudienceSegmentationService`
**Owned tables:** None — orchestrator. Audiences are defined in code and computed on demand, so nothing needs persisting.
**Status:** (A) Migrated — new section, moved out of Users (peterdrier/Humans#2879, 2026-12-11).

### Public contract

| Public interface | Methods | Notes |
|---|---:|---|
| `IMailingListService` | 2 | `GetAudiences`, `GetMemberUserIdsAsync`. Consumed by MailerLite. |
| `IMailingListWrite` | — | — |

- Services live in `src/Sections/Humans.MailingList/Services/`; no repository, no DbContext.
- **Decorator decision** — no caching decorator. Rationale: admin-only callers; every read is already served from its owner's cache.
- **Cross-section calls** — `IUserService`, `ITicketService`, `IShiftView`, `ICommunicationPreferenceService`.
- **No resource set** — the only page is admin-only ([`localization-admin-exempt`](../../../../memory/code/localization-admin-exempt.md)).
