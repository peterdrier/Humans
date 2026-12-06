<!-- freshness:triggers
  src/Sections/Humans.Google/**
  src/Sections/Humans.Google/Contracts/**
-->
<!-- freshness:flag-on-change
  Google account, resource-management or recipient journeys described below.
-->

# Workspace Account Provisioning

Managed @nobodies.team accounts are provisioned where a person's work needs one. [Google.md](../Google.md#account-recovery) owns the responsibility caution, authorization, creation, credential delivery, recovery and audit rules.

## User Stories

### US-32.1: Provision a needed organisational account

As an authorized user administrator or team coordinator, I provision an account for a person whose role needs organisational email or access to others' personal data, after explaining the account responsibilities.

### US-32.2: Receive initial credentials

As the recipient, I receive the new account's username and temporary password at my personal recovery address so I can sign in, change the password and set up two-step verification. If delivery could not be queued, the in-app notice directs me to an administrator for help.

### US-32.3: Link an existing account

As an Admin, I find the person behind an unlinked Workspace account and link them, without sending new credentials for an account they already use.

### US-32.4: Inspect two-step verification readiness

As an Admin, I see active accounts missing 2FA enrollment and filter to that set so I can address access problems before someone is locked out.

### US-32.5: Inspect recovery email

As an Admin, I review each account's recovery address and spot missing recovery channels before the person needs them.

### US-32.6: Reset and deliver a password

As an Admin helping someone who lost access, I reset their password, copy the one-time displayed credentials and acknowledge secure delivery before closing the modal.

### US-32.7: Recover an account without enrolled 2FA

As an Admin helping a locked-out person who has not enrolled in 2FA, I request a password reset plus one backup code and deliver both with the enrollment guide. If backup-code generation fails after the password reset, I still receive the new password and the warning about the incomplete recovery.

## Related Features

[Email management](../../../Humans.Users/Docs/features/preferred-email.md) describes the person's address choices. [Email Outbox](../../../Humans.Email/Docs/features/email-outbox.md) describes message delivery; [Google resource integration](google-integration.md) covers access to collaboration resources.
