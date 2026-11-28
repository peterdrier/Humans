<!-- freshness:triggers
  src/Sections/Humans.Users/Services/UserEmailService.cs
  src/Sections/Humans.Users/Services/AccountProvisioningService.cs
  src/Sections/Humans.Google/Services/EmailProvisioningService.cs
  src/Sections/Humans.Google/Services/GoogleWorkspaceUserService.cs
  src/Sections/Humans.Google/Services/GoogleWorkspaceSyncService.cs
  src/Sections/Humans.Users/Controllers/ProfileEmailsController.cs
  src/Sections/Humans.Google/Controllers/GoogleController.cs
  src/Sections/Humans.Email/Controllers/EmailController.cs
  src/Sections/Humans.Users/Views/ProfileEmails/Emails.cshtml
  src/Humans.Base/Users/UserEmail.cs
  src/Humans.Base/Users/User.cs
-->
<!-- freshness:flag-on-change
  UserEmail verification flow, GoogleEmail/notification-target rules, manage-emails routes, and workspace provisioning hooks — review when UserEmailService or workspace user/email services change.
-->

# Email Management

## Business Context

Members sign in using their Google account, which provides their primary email address. They may want to add additional email addresses for notifications, share specific emails on their profile with different visibility levels, or receive notifications at a non-OAuth address. The UserEmail entity supports multiple emails per user with per-email verification, visibility, and notification targeting.

## User Stories

### US-11.1: Add Email Address
**As a** member
**I want to** add additional email addresses to my account
**So that** I can use different emails for notifications or profile visibility

**Acceptance Criteria:**
- Can add any valid email address
- Overlapping additions of the same address create one row and one verification token; the other request receives the existing-address refusal
- Must verify the email before it becomes active
- Verification email contains a secure link
- 5-minute cooldown between verification requests (rate limiting)
- The add page says the same words whether or not another account has the address

### US-11.2: Verify Email Address
**As a** member
**I want to** verify an email by clicking a link
**So that** the system knows I own that email address

**Acceptance Criteria:**
- Verification link works only for the browser signed in as the account that added the address; opening it changes nothing until a button press
- Link expires after one hour
- An address already verified on another account is never verified twice: confirming merges the two accounts instead
- Race condition check during verification

### US-11.3: Choose Notification Target
**As a** member
**I want to** choose which email receives system notifications
**So that** I receive important messages at my preferred inbox

**Acceptance Criteria:**
- Only verified emails can be set as notification target
- Exactly one email per user must be the notification target
- OAuth email is the default notification target

### US-11.4: Set Email Visibility
**As a** member
**I want to** control which emails appear on my profile and who sees them
**So that** I can share contact info with appropriate audiences

**Acceptance Criteria:**
- Each email has independent visibility (BoardOnly, CoordinatorsAndBoard, MyTeams, AllActiveProfiles, or hidden)
- Uses the same ContactFieldVisibility levels as ContactField
- Visibility is null by default (hidden from profile)

### US-11.5: Remove Email
**As a** member
**I want to** remove an email address I no longer use
**So that** my account stays clean

**Acceptance Criteria:**
- Cannot remove the *last verified email* — the delete is blocked if it would leave the user with zero verified `UserEmail` rows. Signing in is not enough: every system email needs a verified address to go to.
- The notification target cannot be removed: the member promotes another verified email first.
- Unverified rows are always deletable — they aren't notification targets and can't be used for magic-link sign-in.
- Confirmation prompt before removal.

### US-11.6: Choose Google Service Email
**As a** member
**I want to** choose which email is used for Google Groups and Drive access
**So that** I can use my @nobodies.team email for Google resources

**Acceptance Criteria:**
- Only verified emails can be selected
- If user has a verified @nobodies.team email, it's auto-selected and locked
- Default is the workspace identity's read-time resolution (@nobodies.team, else the designated address, else the primary)
- Change takes effect on next Google sync cycle; admins can apply it sooner via the per-human **Re-run Google Sync** action (`POST /Google/Human/{id}/RerunSync`) or by requeueing failed sync-outbox events from `/Google/SyncOutbox`
- The Profile/Emails grid shows a Google column

### US-11.7: Admin Provisions @nobodies.team Account

> **See [Workspace Account Provisioning](../../../Humans.Google/Docs/features/workspace-account-provisioning.md) for full details** including the provisioning flow, credentials email, ordering constraints, and 2FA requirements.

**As an** admin
**I want to** provision a @nobodies.team email from a human's admin page
**So that** I can create and link their org email in one step

**Acceptance Criteria:**
- Provisioning creates the Google Workspace account and links it to the human
- Auto-sets as notification target and Google service email
- Credentials email sent to human's personal (recovery) email with username, temp password, and login link
- Audit trail recorded

### US-11.8: Admin Links Unlinked Workspace Account
**As an** admin
**I want to** link an existing @nobodies.team account to a human
**So that** orphaned workspace accounts can be associated with their human

**Acceptance Criteria:**
- Admin can search for humans by name on the @nobodies.team Accounts page
- Linking creates a verified UserEmail (a verified @nobodies.team address is the Google identity at read time)
- Audit trail recorded with WorkspaceAccountLinked action

## Data Model

### UserEmail Entity
```
UserEmail
├── Id: Guid
├── UserId: Guid (FK → User)
├── Email: string (256)
├── IsVerified: bool
├── IsPrimary: bool (exactly one per user; DB column keeps the legacy name IsNotificationTarget per destructive-drops-need-approval)
├── Visibility: ContactFieldVisibility? (null = hidden)
├── VerificationSentAt: Instant? (rate limiting)
├── CreatedAt: Instant
└── UpdatedAt: Instant
```

### Google Email Preference (UserInfo)

`User` carries no Google-email property or helper (analyzer `HUM0001` enforces it). The canonical read path is:

- The Google sync target is Google's `IGoogleService.GetWorkspaceIdentityAsync` (Users decomposition commit 15; `UserInfo.GoogleEmail` and the `IsGoogle` flag are retired).
- `UserInfo.PrimaryEmail` — the `UserEmail` row flagged `IsPrimary = true`; used for system notification emails.

The `GoogleEmail` column is retained on disk as an EF shadow property pending a deferred column-drop PR per `memory/architecture/destructive-drops-need-approval.md`.

## Verification Flow

```
[User adds email]
    → Validate email format
    → Refuse an address already on this account
    → Check rate limit (5 min cooldown)
    → Create UserEmail record (IsVerified=false)
    → Mint signed token bound to the account and row
    → Send verification email (/Users/Emails/Confirm)

[Signed-in account that asked opens link, presses Confirm]
    → Validate token
    → Re-check uniqueness (race condition guard)
    → Verified on another account: offer the merge (/Users/Emails/Merge)
    → Otherwise set IsVerified=true
    → Email can now be set as notification target or given visibility
```

## Security Considerations

### Token Generation
`EmailConfirmationService` mints the link token with ASP.NET Data Protection:
- A time-limited protector (purpose `Users.EmailConfirmation`) over the asking account id and the pending row id
- Expires after one hour (`EmailConfirmationService.LinkLifetime`)
- Every check re-runs on each request, so the pages can be re-posted

### Uniqueness Enforcement
- Partial unique index: only verified emails must be unique
- An address verified on another account leads to an account merge, never a second verified row
- Race condition check during verification

### Rate Limiting
- 5-minute cooldown between verification requests
- Tracked via `VerificationSentAt` timestamp
- Prevents email bombing

## Routes

| Route | Purpose |
|-------|---------|
| `/Profile/Me/Emails` | Manage email addresses (add, verify, remove, set visibility, Google preference) |
| `/Google/Accounts` | List all @nobodies.team accounts, provision, suspend, link to humans |
| `/Google/Human/{id}/ProvisionEmail` | Provision @nobodies.team account from human admin page |

## Service Integration

### Google Sync
`GoogleWorkspaceSyncService` uses the member's workspace identity (`IGoogleService.GetWorkspaceIdentityAsync`, Google's `google_workspace_identities`) for:
- Adding/removing users from Google Groups
- Adding/removing users from Shared Drive folders
- Drift detection for membership sync

A workspace identity whose `Status == Rejected` is excluded from all sync paths (reconciliation, outbox, direct add). A 403 "Permission denied" from the Groups API — typically because the email address does not have a Google account associated with it — is treated as a permanent rejection for that address. The status lives on Google's `google_workspace_identities` row and is recorded only against the address sync targeted, so designating a different Google email (or re-asserting the current one) clears the verdict and resumes sync (#687).

### Background Jobs
These jobs use `UserInfo.PrimaryEmail` (the `UserEmail` row with `IsPrimary = true`) to send to the notification target:
- `SendReConsentReminderJob` - consent reminder emails
- `SuspendNonCompliantMembersJob` - suspension notification emails

## Related Features

- [Authentication](../../../Humans.Auth/Docs/features/authentication.md) - OAuth provides primary email
- [Profiles](profiles.md) - Email visibility on profile
- [Contact Fields](contact-fields.md) - Shares ContactFieldVisibility enum
- [Background Jobs](../../../../../docs/features/global/background-jobs.md) - Jobs send to effective email
