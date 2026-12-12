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

Members can use verified addresses for sign-in and notifications, share selected addresses at different visibility levels, and manage the Google identity used for shared resources.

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
- The member grid shows the pending-address cooldown before offering another addition
- The add page says the same words whether or not another account has the address

### US-11.2: Verify Email Address
**As a** member
**I want to** verify an email by clicking a link
**So that** the system knows I own that email address

**Acceptance Criteria:**
- Verification link works only for the browser signed in as the account that added the address; opening it changes nothing until a button press
- Link expires after one hour
- An address already verified on another account is never verified twice: confirming merges the two accounts instead
- The merge cards show only camping declarations the signed-in viewer can see under Camps' visibility rules
- Race condition check during verification

### US-11.3: Choose Notification Target
**As a** member
**I want to** choose which email receives system notifications
**So that** I receive important messages at my preferred inbox

**Acceptance Criteria:**
- Only verified emails can be set as notification target
- Exactly one email per user must be the notification target
- New accounts receive a verified primary address through provisioning; later choices follow the primary-email invariant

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
- Other locks still apply, including ticket-linked addresses; unverified addresses cannot be used for magic-link sign-in.
- Confirmation prompt before removal.

### US-11.6: Choose Google Service Email
**As a** member
**I want to** choose which email is used for Google Groups and Drive access
**So that** I can use my @nobodies.team email for Google resources

**Acceptance Criteria:**
- Only verified emails can be selected
- Google owns the effective Workspace identity and its verified-address/domain preference rules
- Change takes effect on next Google sync cycle; admins can apply it sooner via the per-human **Re-run Google Sync** action (`POST /Google/Human/{id}/RerunSync`) or by requeueing failed sync-outbox events from `/Google/SyncOutbox`
- The Profile/Emails grid shows a Google column

### US-11.7: Admin Provisions @nobodies.team Account

> **See [Workspace Account Provisioning](../../../Humans.Google/Docs/features/workspace-account-provisioning.md) for full details** including the provisioning flow, credentials email, ordering constraints, and 2FA requirements.

**As an** admin
**I want to** provision a @nobodies.team email from a human's admin page
**So that** I can create and link their org email in one step

**Acceptance Criteria:**
- Provisioning creates the Google Workspace account and links it to the human
- The linked Workspace address becomes the notification target and resolves as the Google service identity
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

## Functional contract

- [Users' UserEmail model](../Users.md#useremail) owns stored address facts, provider binding, primary status, visibility and indexes.
- [Users' negative access rules](../Users.md#negative-access-rules) own emailed confirmation, signed-in-account checks and the cross-account merge decision. Opening a confirmation link changes nothing; confirmation requires a button press.
- [Users' email mutation rules](../Users.md) own primary recovery, deletion locks, duplicate additions, audits and mutation consequences.
- [Google's invariants](../../../Humans.Google/Docs/Google.md#invariants) own effective Workspace identity resolution, designation and rejection/retry behavior. The Google column in the email grid is Google's view component; there is no UserEmail Google flag.
- [Workspace account provisioning](../../../Humans.Google/Docs/features/workspace-account-provisioning.md) owns account creation, linking, credential delivery and recovery-address ordering.

The member grid is `/Profile/Me/Emails`; the authorized admin grid is `/Profile/{id}/Admin/Emails`. Workspace accounts and provisioning are reached through Google's own pages.
