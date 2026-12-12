<!-- freshness:triggers
  src/Sections/Humans.Tickets/Controllers/**
  src/Humans.Web/Authorization/AuthorizationPolicyExtensions.cs
-->

# Tickets — Authorization

| Controller | Scope | Roles | Source |
|---|---|---|---|
| `TicketController` | Class | `TicketsAdmin, Admin, Board` | `TicketsPolicies.Read` (`Orders`, `Attendees`, `Codes`, `WhoHasntBought`, `SalesAggregates` all inherit) |
| `TicketController.Sync` | Action | `TicketsAdmin, Admin` | `TicketsPolicies.Manage`; retired, returns 410 |
| `TicketController.ScheduledSync` / `PostEventHold` | Action | `TicketsAdmin, Admin` | `TicketsPolicies.Manage` (retired schedule POST returns 410; post-event hold days remain editable) |
| `TicketController.FullResync` | Action | `Admin` | `PolicyNames.AdminOnly`; retired, returns 410 |
| `TicketController.ParticipationBackfill` (GET/POST) | Action | `Admin` | `PolicyNames.AdminOnly` |
| `TicketController.ExportAttendees` | Action | `TicketsAdmin, Admin` | `TicketsPolicies.Manage` |
| `TicketController.ExportOrders` | Action | `TicketsAdmin, Admin` | `TicketsPolicies.Manage` |
| `TicketController.ExportAccountantReport` | Action | `TicketsAdmin, Admin` | `TicketsPolicies.Manage` |
| `TicketController.ExportDonations` | Action | `Admin` | `PolicyNames.AdminOnly` (donor-list CSV with buyer PII; pinned by `EndpointAuthorizationTests.CriticalEndpointPolicies`) |
| `TicketParticipationController` (`/Tickets/DeclareNotAttending`, `/Tickets/UndoNotAttending`) | Class | `[Authorize]` (authenticated; acts on the signed-in member only, antiforgery POSTs) | — (both actions carry `[AllowBeforeActiveMembership]`, as when Users served them) |
| `TicketsContactsAdminController` | Class | `TicketsAdmin, Board, Admin` | `TicketsPolicies.Read`; `Apply` carries `TicketsPolicies.Manage` |
| `TicketsOnsiteAdminController` | Class | `TicketsAdmin, Admin, Board` OR the gate-terminal shared account (by well-known id) | `PolicyNames.ScannerAccess` (gate staff check the onsite roster from the door alongside the scanner) |
| `TicketsGateAdminController` (`/Tickets/Admin/Gate`) | Class | `TicketsAdmin, Board, Admin` | `TicketsPolicies.Read` (gate-terminal credential status); `SetPassword` carries `TicketsPolicies.Manage` |
| `TicketsSupportAdminController` (`/Tickets/Admin/Sales/...` support pages) | Class | `TicketsAdmin, Board, Admin` | `TicketsPolicies.Read`; writes (`SetResaleOpen`, `WithdrawOffer`, `DecideCompanion`, `Rename`, `Void`, `Companion`) carry `TicketsPolicies.Manage`; `Restore`, `OverrideRename`, `OverrideCompanion` and `Cancel` POST carry `PolicyNames.AdminOnly` |
| `TicketsSalesAdminController` (`/Tickets/Admin/Sales`) | Class | `TicketsAdmin, Board, Admin` | `TicketsPolicies.Read` (`Index`, `Platforms`, `Edit` GET, `Orders`, `Order`, `Recon` inherit) |
| `TicketsSalesAdminController.Edit` (POST) / `Refund` / `Resend` | Action | `TicketsAdmin, Admin` | `TicketsPolicies.Manage` |
| `TicketsPlatformAdminController` (`/Tickets/Admin/Platforms/{key}`) | Class | `TicketsAdmin, Board, Admin` | `TicketsPolicies.Read` |
| `TicketsPlatformAdminController.Check` | Action | `TicketsAdmin, Admin` | `TicketsPolicies.Manage` |
| `TicketBuyController` (`/Tickets/Buy`) | Class | `[Authorize]` (authenticated) | Own orders only: `Resale/{token}`, `Start` POST, `Mine/{ticketId}/*` POSTs, `Order/{id}` and `Order/{id}/Cancel` act on the signed-in buyer only; the service returns not-found for anyone else's order or ticket |
| `TicketBuyController.Index` / `Public` / `SendLink` (`Public` POST) | Action | `AllowAnonymous` | Override (signed-out visitors see the public-price page; `SendLink` mails a sign-in or sign-up link) |
| `TicketBuyController.Mine` | Action | `[AllowBeforeActiveMembership]` | Own tickets, reachable before the account is active |
| `TicketCodeController` (`/Tickets/Code/{token}`) | Class | No class-level `[Authorize]` | — |
| `TicketCodeController.Code` | Action | `AllowAnonymous` | Override (mail clients fetch the QR image without a session; only a token Humans minted renders) |

### `IAuthorizationService.AuthorizeAsync` note

`OnsiteChipViewComponent` (profile user part) renders for `ProfileCardViewMode.Self` (inside the ticket holdings card), otherwise only when the viewer passes `TicketsPolicies.Read`.

`TicketController.Index` gates finance-only metrics with `FinanceRoles.IsFinanceAdmin(User)` after the class-level policy.
