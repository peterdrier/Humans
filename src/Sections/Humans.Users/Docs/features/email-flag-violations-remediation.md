<!-- freshness:triggers
  src/Sections/Humans.Users/Services/UserEmailService.cs
  src/Sections/Humans.Users/Controllers/ProfileEmailsController.cs
  src/Sections/Humans.Users/Models/EmailsViewModelBuilder.cs
  src/Sections/Humans.Users/Views/ProfileEmails/Emails.cshtml
  src/Sections/Humans.Google/Controllers/GoogleController.cs
  src/Sections/Humans.Google/Views/Google/EmailFlagViolations.cshtml
-->
<!-- freshness:flag-on-change
  Duplicate verified-primary recovery, grid visibility or the admin primary-flag scan may have changed.
-->

# Primary Email Recovery

A duplicate primary flag cannot be undone by clicking an already-selected choice. Members and admins can clear surplus flags without losing the remaining verified notification address.

Resolves [nobodies-collective/Humans#650](https://github.com/nobodies-collective/Humans/issues/650).

## User Stories

### US-46.1: Admin remediates a duplicate-flag state
**As an** admin
**I want to** clear an `IsPrimary` flag from one row of a user with duplicates
**So that** the user's row state matches the invariant again

**Acceptance Criteria:**
- On `/Profile/{id}/Admin/Emails`, a flagged row shows an inline `×` Clear button next to its flag icon when multiple verified primary rows exist, except on the locked Workspace row.
- Clicking Clear drops only that row's flag — the sibling row's flag stays unchanged.
- Clearing does not auto-promote a successor and refuses unless another verified primary remains.
- An audit row is written (`UserEmailPrimaryCleared`).

### US-46.2: User self-recovers from a stuck-radio state
**As a** member with duplicate verified primary rows in my data
**I want to** clear one of them from my own email page
**So that** I don't have to ask an admin to fix it

**Acceptance Criteria:**
- On `/Profile/Me/Emails`, a Clear button appears on a flagged row only when multiple verified primary rows exist, except on the locked Workspace row.
- Healthy primary data shows no Clear button.
- The same `ClearPrimaryAsync` service method backs self and admin paths; auth is `UserEmailOperations.Edit` (self-or-admin), symmetric with `SetPrimary`.

### US-46.3: Admin scans for invariant violations site-wide
**As an** admin
**I want to** see every user whose email rows violate the verified-primary invariant
**So that** I can proactively clean up duplicates before users report being stuck

**Acceptance Criteria:**
- `/Google/EmailFlagViolations` (admin-only) lists users with verified addresses whose verified-primary count is not exactly one.
- Each row deep-links to that user's `/Profile/{id}/Admin/Emails` for one-click triage.
- Page renders an empty success state when no violations exist.

## Functional contract

[Users' email mutation rules](../Users.md) own ClearPrimary refusals, survivor guarantees, audit and the self/admin routes. The [UserEmail model](../Users.md#useremail) owns the unordered verified-primary diagnostic and its Google admin display ordering. [Email Problems](../Users.md#concepts) is the broader diagnostic; it is separate from `/Google/EmailFlagViolations`.

Google owns one Workspace identity per user. The former UserEmail `IsGoogle`, ClearGoogle operation and Google-flag violation checks are retired; [Google's invariants](../../../Humans.Google/Docs/Google.md#invariants) are the current contract.
