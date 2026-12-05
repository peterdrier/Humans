<!-- freshness:triggers
  src/Sections/Humans.Users/Services/AccountProvisioningService.cs
  src/Sections/Humans.Users/Services/ExternalLoginService.cs
  src/Sections/Humans.Users/Services/UserService.cs
  src/Humans.Web/Controllers/AccountController.cs
  src/Humans.Base/Users/User.cs
  src/Sections/Humans.Users/Data/Configurations/UserConfiguration.cs
-->
<!-- freshness:flag-on-change
  Imported-contact account reuse, first-login stamping or provenance fields may have changed.
-->

# Contact Accounts

Imported mailing-list and ticket contacts have ordinary Identity accounts before they sign in. Claiming the existing account preserves their history and communication preferences rather than creating a second identity.

## User Stories

### US-4: Contact claims account on first login

**As** an imported contact,
**I want** to authenticate and land in my existing account,
**So that** my communication preferences and history are preserved.

**Acceptance criteria:**
- Contact receives a magic link and clicks it → signs into existing account
- Or authenticates via Google OAuth → account linking connects to existing user
- `LastSignInAt` is set on first login
- The account is no longer an unsigned-in imported contact; first login does not itself grant active membership
- Normal onboarding flow begins (profile completion, consent)

## Functional contract

[Users account provisioning](../Users.md#concepts) and [import triggers](../Users.md#triggers) own account matching, creation and retry behavior. The [contact-import model](../Users.md#contact-import-properties) owns provenance and the unsigned-in contact predicate. First sign-in starts the normal [authentication and onboarding journey](../../../Humans.Auth/Docs/features/authentication.md); it does not bypass names or required consents. [Email](../../../Humans.Email/Docs/Email.md) owns communication preferences.
