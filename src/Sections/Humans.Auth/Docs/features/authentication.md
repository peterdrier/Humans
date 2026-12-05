<!-- freshness:triggers
  src/Sections/Humans.Auth/**
  src/Sections/Humans.Users/Services/ExternalLoginService.cs
  src/Humans.Web/Controllers/AccountController.cs
  src/Humans.Web/Extensions/SignInProviderExtensions.cs
-->
<!-- freshness:flag-on-change
  Authentication use cases: Google sign-in, first-sign-in account setup and temporal role assignments. Functional rules live in Auth.md.
-->

# Authentication and account access use cases

Humans need to sign in without an organizational Google account or another password to manage. Google sign-in and emailed sign-in links provide alternative ways into the same account.

[Auth.md](../Auth.md) owns provider configuration, sign-in routes, token rules, session and access behavior, role storage and authorization. [Users.md](../../../Humans.Users/Docs/Users.md) owns accounts and profiles. [Sign-in link use cases](sign-in-link-auth.md) cover the email-based journeys.

## US-1.1 — Google sign-in

As a prospective or existing human, I want to sign in using my Google account so I do not need to manage another set of credentials.

## US-1.2 — First-sign-in setup

As a new human signing in for the first time, I want my account created and to be guided through setup so I can start participating.

## US-1.3 — System role tracking

As an Admin, I want to assign roles with validity periods and a reason so I can manage temporary responsibilities and retain their history.
