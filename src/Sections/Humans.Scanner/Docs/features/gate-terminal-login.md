<!-- freshness:triggers
  src/Humans.Web/Controllers/AccountController.cs
  src/Sections/Humans.Tickets/Controllers/TicketsOnsiteAdminController.cs
  src/Sections/Humans.Tickets/Controllers/TicketsGateAdminController.cs
  src/Humans.Web/Views/Account/GateSignIn.cshtml
  src/Sections/Humans.Tickets/Views/Tickets/Admin/Gate.cshtml
  src/Sections/Humans.Tickets/Services/GateTerminalAccountSeeder.cs
  src/Humans.Web/Services/GateSignInThrottle.cs
  src/Humans.Base/Constants/SystemUserIds.cs
  src/Humans.Base/Authorization/PolicyNames.cs
  src/Humans.Web/Authorization/AuthorizationPolicyExtensions.cs
  src/Sections/Humans.Tickets/Section.cs
  src/Humans.Web/Program.cs
-->
<!-- freshness:flag-on-change
  Gate-terminal shared account (GateTerminal GUID, ScannerAccess policy, /Account/GateSignIn, /Tickets/Admin/Gate password set/rotate, GateTerminalAccountSeeder, GateSignInThrottle, kiosk route restriction, onsite-roster access) — review when any of these change.
-->

# Scanner — Gate Terminal Login

## Business Context

The laptop at gate fronts the Gate admissions terminal (`/Gate` —
`src/Sections/Humans.Gate/Docs/Gate.md`). The device is shared between whoever is on
gate shift, so tying it to one human's login is wrong: their session, their personal
permissions, their magic-link email. And signing it in as a ticket admin would hand the
laptop ticket-admin powers — vendor syncs, exports, transfer decisions.

The answer is a **shared gate-terminal account**: a real `User` row with a well-known
GUID (`SystemUserIds.GateTerminal`, reserved block `0004`), akin to the dev-login
personas. It is not a person — no email, no roles, no team memberships. Ticket
admins set its password from the ticketing admin pages; gate staff sign the laptop
in once and the session persists across restarts.

**Gate admissions access without admin roles.** The account can scan tickets and
record admission decisions through Gate's `GateAdmit` policy. It has no admin
roles. The credential page links to the Gate admissions terminal and states this
write capability. A route-restriction middleware in `src/Humans.Web/Program.cs`
bounces the signed-in gate account to `/Gate` for any path outside `/Gate/*`,
`/Account/GateSignIn`, `/Account/Logout`, and `/Account/AccessDenied` — defense in
depth on top of the zero roles. The separate Scanner tool remains read-only and
cannot be opened by the kiosk account.

## How It Works

- **Account:** provisioned lazily the first time a ticket admin sets the password
  (`GateTerminalAccountSeeder`). User row with the well-known GUID + a minimal
  Profile ("Gate Terminal", legal name Gate/Terminal) created through the canonical
  `SaveProfileAsync` path so `UserStateClassifier` yields `Active` (the membership
  filter requires it). The account is marked fake in Users (on every password set) so it never sits in
  the Consent Admin review queue. If setup fails after creating the user,
  another password-set attempt resumes setup on that row. Until a password exists,
  account creation and the profile save must both succeed before a password is set.
  Credential writes reload the user in a fresh Identity scope after setup, preserving
  the names and Active state saved through the profile service. Established-account
  password rotation does not repeat provisioning.
- **Credential:** the Identity `PasswordHash` on the row itself — no extra storage,
  no schema change. Set/rotate at `/Tickets/Admin/Gate` (policy `TicketsPolicies.Manage`)
  via reset-token replace, so a new password that fails the Identity policy leaves the
  old password untouched. A successful rotation bumps the security stamp, which kills
  existing gate sessions at the next security-stamp validation sweep (≤30 min).
- **Login:** `/Account/GateSignIn` (anonymous GET form + POST). Username is the fixed
  constant `gate`; password checked via `CheckPasswordSignInAsync` with
  `lockoutOnFailure: false`. Success signs in with `isPersistent: true` and redirects
  to the Gate admissions terminal (`/Gate`). Signing the kiosk out
  again is the gate terminal's "logout"-typed-into-the-scan-field escape hatch, which
  POSTs the standard `/Account/Logout`.
- **Brute-force protection is per source IP, never per account.** The username is
  public, so Identity's per-account lockout would let anyone deny the real terminal
  at gate by deliberately failing passwords — the attacker and the victim would share
  the lockout. Instead `GateSignInThrottle` (in-memory, singleton) allows 10 failed
  attempts per minute per source IP; an attacker only ever locks themselves out.
  Lockout is explicitly disabled on the account (`SetLockoutEnabledAsync(false)` on
  every password set) so no other code path can ever lock it either. Forwarded
  headers are enabled in deployment, so `RemoteIpAddress` is the real client IP.
  Known trade-off: an attacker NATed behind the same public IP as the gate laptop
  (event wifi) shares its bucket for the 60-second window — accepted, and the error
  message tells gate staff exactly that.
- **Errors are actionable, never blank.** Wrong credential: says the username is
  `gate` and the password comes from the ticket team. Throttled: says sign-in from
  this network is paused for {N} seconds, why (too many wrong-password attempts from
  this connection — possibly someone else on it), what to do (wait, use the correct
  password, ask the ticket team), and that the account itself is NOT locked and
  admins can verify/change the password under Tickets → Gate terminal.
- **Authorization:** `ScannerController`, `TicketsOnsiteAdminController` and the Gate
  section's read routes share the `ScannerAccess` policy — TicketsAdmin/Board/Admin
  roles OR `NameIdentifier == SystemUserIds.GateTerminal`. Policy-wise this also admits
  the gate terminal to `/Tickets/Admin/Onsite` (the who's-onsite roster) and `/Scanner/*`,
  but the kiosk route-restriction middleware bounces the gate account to `/Gate` for
  both — human TicketsAdmin/Board/Admin sessions reach those routes via the same
  policy. Deliberately NOT a `RoleNames` constant: role
  constants flow into the role-assignment UI and dev personas via the
  role catalog. The Gate section's *write* actions sit behind a second policy,
  `GateAdmit` — the same principals minus Board (TicketsAdmin/Admin or the gate account by
  id; Board reads the gate and admits no one), kept separate so the gate's admission writes never ride on the read-only
  `ScannerAccess` gate.
- **Audit:** every password set/rotate writes `TicketsAuditActions.GateTerminalPasswordSet`
  with the acting admin as actor. Gate sign-ins stamp `LastSignInAt` (surfaced on the
  admin card).

## Scope & Non-Goals

### In Scope

- `SystemUserIds` constants + GUID block `0004` reservation.
- `ScannerAccess` policy on `ScannerController` and `TicketsOnsiteAdminController`.
- `/Account/GateSignIn` (localized, all supported locales).
- `/Tickets/Admin/Gate` admin card (status + set/rotate password) + admin-nav entry.
- `GateTerminalAccountSeeder` (`src/Sections/Humans.Tickets/Services/`, registered by the
  Tickets section in every environment).
- Onsite roster (`/Tickets/Admin/Onsite`) behind `ScannerAccess` (route-locked away from
  the kiosk account — see Authorization above).

### Out of Scope

- Check-in / attendance marking — Scanner remains read-only (section invariant).
- Any ticket-admin page access for the gate account (`/Tickets/*` still requires
  the ticket-admin policies).
- Per-controller read-only enforcement for the gate session.
- Multiple terminal accounts / per-device credentials.

## Operational Notes

- If the laptop loses its cookie (cleared browser, >14 days idle), gate staff
  re-enter the known credential at `/Account/GateSignIn` — no admin needed on-site.
- The account can never be locked out. Sustained wrong passwords from one source
  pause that source for 60-second windows; the gate laptop on its own IP is
  unaffected by attackers elsewhere, and the on-screen error explains the wait
  and the fix.
- The account shows up as "Gate Terminal" in people lists/search (it has a
  profile); that's accepted and self-documenting.
