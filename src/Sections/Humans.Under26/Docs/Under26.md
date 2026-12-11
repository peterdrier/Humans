<!-- freshness:triggers
  src/Sections/Humans.Under26/**
  tests/Humans.Under26.Tests/**
-->
<!-- freshness:flag-on-change
  The age rule, who gets the grant and the source key it passes to Grants, and that no birth date or ID name is kept.
-->

# Under26 — Section Invariants

The under-26 ticket price. A member proves their age through Didit's ID check from `/Tickets/Buy`; a pass gives them the under-26 grant, which Tickets prices through a `ClassPrice` rule. The grant, its audit and the member's notice live in Grants; the ID check is Didit's. Feature spec: [features/under-26-price.md](features/under-26-price.md).

## Concepts

- An **under-26 grant** is a grant under the one open Grants program whose source key is `under-26` (`Section.SourceKey`). Grants Admin or Admin creates the program under Grants → Programs, for the event it prices.
- **The rule:** the member qualifies when they are at least 18 on the event's first day (the program's event's gate-opening date) and under 26 today in Europe/Madrid. Turning 18 on the first day passes, the day after fails; turning 26 today fails, tomorrow passes. A 29 February birthday has its birthdays on 28 February in other years.
- **The name:** Didit compares the document's name with the account's legal name (`UserInfo.FirstName` / `LastName`) and flags a mismatch; Humans never sees the document's name.

## Routing

| Route | Method | Purpose |
|---|---|---|
| `/Under26/Start` | POST | Starts a Didit session for the signed-in member and redirects to Didit; back to `/Tickets/Buy` when the check is not on offer to them |
| `/Under26/Result` | GET | Didit's return. Reads `verificationSessionId` only, fetches the decision from Didit and shows the answer; a pass issues the grant. Reloadable while Didit is still reviewing |

The banner on `/Tickets/Buy` comes through Tickets' `ITicketsBuyBanner` slot (`Under26BannerViewComponent`). It shows while an open under-26 program with an event exists and the member holds no live grant under it.

## Actors & Roles

| Actor | Capabilities |
|-------|--------------|
| Active member | Checks their own age through Didit, as often as they like; on a pass gets the grant |

## Invariants

- The section owns no tables, migrations or public contract.
- The birth date lives in memory for the one request: never stored, logged or passed on. Logs carry the user id, Didit session id and outcome only.
- The decision is always fetched from Didit server to server; the return URL's `status` is ignored.
- A session whose `vendor_data` is not the signed-in member is refused ("not yours") and grants nothing.
- Outcomes, each with its own message: qualified, too young by the event, 26 or older, name doesn't match, still being reviewed, check failed (declined, abandoned, expired, no birth date, unknown session), not yours, not on offer (no open program with an event, or Grants refused the issue).
- A pass issues through `IGrantWrite.IssueAsync("under-26", member, didit session id, actor = member)`; Grants writes the row, the audit entry and the notice. Issuing to a holder is a no-op in Grants.
- A failure in Grants, Settings or Didit propagates; the banner alone swallows and logs it so the buy page still renders.

## Negative Access Rules

- A member **cannot** use someone else's Didit session to get a grant.
- A member who holds the grant, or any member while no open under-26 program exists, **cannot** start a check (the POST returns to `/Tickets/Buy`, and no Didit session is created).
- Signed-out visitors and not-yet-active accounts **cannot** reach either route.

## Triggers

- On a pass: Grants' issue (audit `GrantIssued` with the session id as reference, email and in-app notice).

## Cross-Section Dependencies

- **Didit**: `IDiditService.StartAsync` / `GetDecisionAsync`.
- **Grants**: `IGrantService.GetProgramSummariesAsync` (the open `under-26` program and its event) and `GetActiveGrantsAsync` (already holds it); `IGrantWrite.IssueAsync`, `RevokeAsync` (demo reset only).
- **Settings**: `ISettingsService.GetEventSettingsByIdAsync` (the event's gate-opening date).
- **Users**: `IUserService.GetUserInfoAsync` (legal name sent to Didit).
- **Tickets**: implements `ITicketsBuyBanner`.

## Demo

`Under26DemoStory`: cast human 001 passes a made-up Didit decision and holds the grant; cast human 002 has not checked, so `/Tickets/Buy` offers them the check. Needs an open `under-26` program with an event; without one it reports that and makes nothing. Retiring revokes the demo grant. On test hosts the whole flow also runs end to end against Didit's fake page.

## GDPR

Nothing of its own to export or delete. The grant (with the Didit session id as its source reference) follows Grants' export and erasure. Didit is a processor: its retention is set in the Didit console.

## Architecture

**Owning services:** `Under26Service` (`internal`)
**Owned tables:** none
**Status:** (A) Migrated: born in its own project, 2026-12-11 (peterdrier/Humans#2899).

### Public contract

| Public interface | Methods | Notes |
|---|---:|---|
| `IUnder26Service` | — | Nothing reads Under26 |
| `IUnder26Write` | — | Nothing writes Under26 |
