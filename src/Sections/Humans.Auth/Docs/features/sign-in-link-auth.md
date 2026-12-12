<!-- freshness:triggers
  src/Sections/Humans.Auth/**
  src/Humans.Web/Controllers/AccountController.cs
  src/Humans.Web/Views/Account/**
  src/Sections/Humans.Users/Services/ExternalLoginService.cs
-->
<!-- freshness:flag-on-change
  Sign-in link use cases: existing-account login, signup, imported-account claim, Google linking and fallback. Functional rules live in Auth.md.
-->

# Sign-in link use cases

Emailed sign-in links let humans join and return without Google. They also let imported contacts claim their existing accounts rather than losing their preferences and history to a duplicate account.

[Auth.md](../Auth.md) owns token lifetimes, single-use redemption, scanner-safe landing pages, failure recovery, email matching, provider linking, rate limits and routes. [Users.md](../../../Humans.Users/Docs/Users.md) owns account provisioning and imported contacts. The sending section's resources own the email copy.

## US-1 — Sign in to an existing account

As a human with an account, I want to receive a sign-in link at one of my verified email addresses so I can return without a password.

Request a link. The acknowledgement is the same even if sending fails. If the email does not arrive, wait and request another. Opening the landing page leaves the link usable. Confirm to redeem it. After a successful confirmation, a second click cannot sign in again. If the link has expired or was already used, request another.

## US-2 — Sign up by email

As someone joining without Google, I want to verify my email through a sign-in link and complete account setup so I can participate.

With no matching verified address, the link takes me through signup. I still have to complete the form. Opening the email alone creates no account.

## US-3 — Claim an imported account

As an imported contact, I want my sign-in link to open the existing account so my communication preferences and history are preserved.

If the verified address matches an imported human, confirm the login link and check the existing account. Finish any missing setup there. Do not start a second account to retry a used link.

## US-4 — Use Google with an existing account

As a human who joined through a sign-in link, I want to connect my Google account later so I can use either method to sign in.

## US-5 — Use a sign-in link when Google is unavailable

As a human who normally signs in with Google, I want an emailed sign-in link to open the same account so I can still use the platform when I cannot use Google.
