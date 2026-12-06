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

The shared gate laptop uses its own restricted account so staff do not leave a personal or ticket-admin session on the device. [Tickets.md](../../../Humans.Tickets/Docs/Tickets.md#gate-terminal-credentials) owns credential setup and rotation; [Gate.md](../../../Humans.Gate/Docs/Gate.md) owns admission decisions and the kiosk. [Scanner.md](../Scanner.md) owns the separate read-only tools.

## Operator Journeys

- A TicketsAdmin or Admin opens Tickets → Gate terminal, sets the initial password and gives gate staff the shared credential. The status card shows whether setup is complete and the last sign-in.
- Gate staff open `/Account/GateSignIn`, use the fixed username `gate` and the supplied password, and reach `/Gate`. The persistent session lets the shared laptop remain signed in across browser restarts.
- After losing the browser cookie or session expiry, staff sign in again with the same credential. Wrong-password and network-throttle feedback explains whether to retry, wait or contact the ticket team.
- A TicketsAdmin or Admin rotates the password when access should change; existing sessions end at security-stamp validation. Board can read credential status but cannot set the password.
- Gate staff type `logout` into the terminal's scan field to sign out when the kiosk should stop admitting people.

The kiosk account can record admissions through Gate. Its route restriction prevents browsing Scanner, the onsite roster or ticket-admin pages, even where an underlying read policy would otherwise admit its stable account ID.
