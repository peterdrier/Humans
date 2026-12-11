<!-- freshness:triggers
  src/Sections/Humans.MailingList/**
-->
<!-- freshness:flag-on-change
  Audience counting rules (which orders count, year filtering) and the AdminOnly gate.
-->

# Mailing List — Section Invariants

The vendor-neutral home for mailing-list audiences. `Humans.MailerLite` is the provider adapter behind it.

## Concepts

- **Audience segmentation** — every account counted by whether it has a profile and whether it holds a matched ticket, optionally for one ticket-purchase year: totals for with profile, with ticket, both and neither.
- **Provider adapter** — a vendor section that pushes audiences to an outside mailing service. MailerLite is the only one; it stays its own project ([`vendor-connectors-own-sections`](../../../../memory/architecture/vendor-connectors-own-sections.md)).

## Routing

- `/MailingList/Admin/Audience` — audience segmentation, filterable by `?year=`.

## Actors & Roles

| Actor | Capabilities |
|-------|--------------|
| Admin | View audience segmentation |

## Invariants

- Segmentation counts orders with either a matched buyer or a matched attendee, in both ticket counts and available purchase years. Wholly unmatched orders add no filter years.
- Year filtering uses UTC purchase dates and counts each matched account once.
- The service returns aggregates unsorted; the controller orders available years newest first.
- Breakdown progress widths use invariant decimal points in CSS under every culture (pinned by `AudienceViewTests`).
- A cancelled request propagates rather than becoming an error redirect.

## Negative Access Rules

- Board, UsersAdmin and every other non-Admin role **cannot** open `/MailingList/Admin/*`.

## Triggers

None — this section is a read-only surface with no side effects.

## Cross-Section Dependencies

- **Users**: `IUserService.GetAllUserInfosAsync` — every account and whether it has a profile.
- **Tickets**: `ITicketService.GetTicketOrdersAsync` — orders with their matched buyer and attendees.

## Architecture

**Owning services:** `AudienceSegmentationService`
**Owned tables:** None — orchestrator over `IUserService` and `ITicketService`. Segmentation is computed on demand, so nothing needs persisting.
**Status:** (A) Migrated — new section, moved out of Users (peterdrier/Humans#2879, 2026-12-11).

### Public contract

| Public interface | Methods | Notes |
|---|---:|---|
| `IMailingListService` | — | Not cross-section-consumed |
| `IMailingListWrite` | — | — |

- Services live in `src/Sections/Humans.MailingList/Services/`; no repository, no DbContext.
- **Decorator decision** — no caching decorator. Rationale: one admin-only page; both reads are already served from their owners' caches.
- **Cross-section calls** — `IUserService`, `ITicketService`.
- **No resource set** — the only page is admin-only ([`localization-admin-exempt`](../../../../memory/code/localization-admin-exempt.md)).
