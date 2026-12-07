# Authorization Inventory

**Phase 1 is complete:** every canonical policy in §5 is registered in `AuthorizationPolicyExtensions.AddHumansAuthorizationPolicies`, all controllers use `[Authorize(Policy = PolicyNames.X)]`, the `authorize-policy` TagHelper resolves through `IAuthorizationService`, and no view calls `RoleChecks.*` / `ShiftsRoles.*` directly (§2). **Phase 2 (resource-based authorization)** has shipped multiple vertical slices — see §6. **Phase 3 (service-layer enforcement) is cancelled.**

Covers every `[Authorize(Policy)]` / `[Authorize(Roles)]` attribute on controllers and actions across `src/Humans.Web/Controllers/` and every section project under `src/Sections/*/Controllers/`, every `RoleChecks.*` / `ShiftsRoles.*` invocation across `src/Humans.Web/`, `src/Sections/**`, and `src/Humans.Base/`, every `IAuthorizationService.AuthorizeAsync` call site, every `authorize-policy` TagHelper attribute (implemented by `AuthorizeViewTagHelper` in `src/Humans.Base/TagHelpers/`) and `User.IsInRole` / `Model.X` authorization check across views and view components, and every `AuthorizationHandler<T, R>` (and `IAuthorizationHandler`) under `src/Humans.Web/Authorization/`, `src/Humans.Base/Authorization/`, and `src/Sections/**/Authorization/`. (`Humans.Domain`, `Humans.Application`, and `Humans.UI` no longer exist; their non-Razor plumbing lives in `Humans.Base`, under `Humans.Base.*` namespaces — see §6.)

The `Source` column reflects the constant referenced in the attribute as it appears in the code today.

**Authenticated by default.** `AddHumansAuthorizationPolicies` sets a `FallbackPolicy` of `RequireAuthenticatedUser`, so every endpoint without its own authorization metadata (health checks, hubs, minimal APIs, Hangfire) needs a signed-in user, and `HumansControllerBase` / `ApiControllerBase` carry `[Authorize]`, which every descendant inherits. A public surface says so with `[AllowAnonymous]` or `.AllowAnonymous()`; `EndpointAuthorizationTests` pins the full list of anonymous controllers and actions. A row below reading "no class-level `[Authorize]`" therefore means authenticated-by-default, not open.

---

## Per-Section Inventories

Each section's controller authorization map (and any resource-based authorization handler it
owns) lives in its own project at `src/Sections/Humans.<Section>/Docs/authorization.md` —
regenerated per-section so a change inside one section only touches that section's file. This
global file keeps only what has no owning section project: the `/Admin` dashboard shell and
other misc `Humans.Web` controllers, the View Authorization Map, the cross-cutting reference
tables (Same-Rule-Different-Spelling, Enforcement Gaps, Canonical Policy Names), the composite
(non-resource) authorization handlers, and the full `AuthorizeAsync` call-site table.

---

## 1. Controller Authorization Map

### Admin Section

| Controller | Scope | Roles | Source |
|---|---|---|---|
| `AdminController` (`src/Humans.Web`) | Class | `[Route("Admin")]` only — no class-level `[Authorize]` | — |
| `AdminController.Index` | Action | `Admin, Board, UsersAdmin, TeamsAdmin, CampsAdmin, TicketsAdmin, EventsAdmin, FinanceAdmin, StoreAdmin, CantinaAdmin, RideshareAdmin, GrantsAdmin, SurveysAdmin, ShiftsAdmin, ConsentAdmin, EarlyEntryAdmin, RolesAdmin, TasksAdmin` (every catalogued role with `OpensAdminShell`) | `PolicyNames.AnyAdminRole` (the only action left on the gutted dashboard controller) |

`/Admin/*` is a nav holder, not a section — each admin surface's controller lives in the section it acts on (see Per-Section Inventories above). The admin shell's sidebar groups and tabs come from sections' `ISectionAdminNav` contributions, each item filtered by its own policy (`AdminNavItems`, see §2 Shared Components); only the dashboard link is `AnyAdminRole`-gated.

### About / Home / Account / Misc

| Controller | Scope | Roles | Source |
|---|---|---|---|
| `AboutController` (`src/Humans.Web`) | Class | `[Authorize]` (inherited from `HumansControllerBase`) | — |
| `AboutController.Index` / `Logos` | Action | `AllowAnonymous` | Override (`/About/Logos` is the logo library) |
| `AboutController.Staff` | Action | `[Authorize]` (authenticated) | — |
| `AboutController.Accessibility` | Action | `AllowAnonymous` | Override (`/Accessibility` accessibility statement) |
| `HomeController` (`src/Humans.Web`) | Class | `[Authorize]` (inherited from `HumansControllerBase`) | — |
| `HomeController.Index` / `Privacy` / `Error` | Action | `AllowAnonymous` | Override. `Index` is the landing page and the dashboard on one route: `MembershipRequiredFilter.IsPublicEndpoint` keeps the state and name gates on it for signed-in users |
| `HomeController.Error` exception detail | In-method | `Board, Admin` | `AuthorizeAsync(User, PolicyNames.BoardOrAdmin)` — everyone else sees the status code only, since exception text can carry any section's data |
| `AccountController` (`src/Humans.Web`) | Class | `AllowAnonymous` | Sign-in flows run before there is a principal |
| `AccountController.GateSignIn` (GET/POST) | Action | (anonymous via the class) | — (shared kiosk credential login at `/Account/GateSignIn`; IP-throttled via `GateSignInThrottle`; never gated by role — the gate-terminal account holds no roles) |
| `LanguageController` (`src/Humans.Web`) | Class | `AllowAnonymous` | Culture switch on the login page |

`GuestController` lives in `Humans.Onboarding`; `ColorPaletteController` and `WidgetGalleryController` (`/Debug/WidgetGallery`) in `Humans.Debug`; `TicketsGateAdminController` in `Humans.Tickets` — see those sections' authorization docs.

### Public / API

| Controller | Scope | Roles | Source |
|---|---|---|---|
| `TimezoneApiController` (`src/Humans.Web`) | Class | `AllowAnonymous` | Browser beacon |
| `FileStatsApiController` (`src/Humans.Web`) | Class | `AllowAnonymous` | `/api/stats/files`: daily upload counts and bytes per category for the public metrics site; no keys or names leave |
| `/health`, `/health/live`, `/health/ready`, `/metrics` (`Program.cs`) | Endpoint | `.AllowAnonymous()` | Probed and scraped by infrastructure that holds no cookie |
| `HangfireAuthorizationFilter` (`src/Humans.Web`) | Filter | `RoleChecks.IsAdminOrBoard(User)` | Admin and Board open the dashboard; `DashboardOptions.IsReadOnlyFunc` makes it read-only for everyone but Admin outside Development (the fallback policy already requires a signed-in user before the filter runs) |

---

## 2. View Authorization Map

Views express authorization four ways today:

1. **`authorize-policy="PolicyName"` TagHelper attribute** — the dominant pattern. Resolves through `IAuthorizationService.AuthorizeAsync(User, policyName)` via `AuthorizeViewTagHelper`. Hides the element when the policy fails.
2. **`(await AuthService.AuthorizeAsync(User, PolicyNames.X)).Succeeded`** — used when a view needs the boolean for branching, multi-use within the page, or to drive a `var` flag rather than gate one element. Requires `@inject IAuthorizationService AuthService`.
3. **`User.IsInRole(RoleNames.X)` direct calls** — not present in any view file.
4. **`Model.CanX` / `Model.IsX` view-model properties** — for resource-relative checks (coordinator-of-this-team, lead-of-this-camp, can-edit-this-budget) and for status-driven UI (suspended badge, approved badge, etc.). The view does not know about roles; the controller / view-model author resolved authorization upstream.

`RoleChecks.*` / `ShiftsRoles.*` are invoked from no view.

### Nav Layout (`_Layout.cshtml`)

| Line | Check | Controls |
|---|---|---|
| 70 | `var isFullAdmin = (await AuthService.AuthorizeAsync(User, PolicyNames.AdminOnly)).Succeeded` | Drives `isFullAdmin` flag for build-hash tooltip on brand link (commit SHA on hover) — gated to FullAdmin (`AdminOnly`), not `AnyAdminRole` |
| 121 | `authorize-policy="AnyAdminRole"` | Admin nav link (entry to admin shell) |

Every other top-nav link is contributed by its section through `ISectionNav` and rendered by `<vc:section-nav />` (`SectionNavViewComponent`), which filters each item by its own policy — see Shared Components.

### Login Partial (`_LoginPartial.cshtml`, `src/Humans.Web/Views/Shared/_LoginPartial.cshtml`)

| Line | Check | Controls |
|---|---|---|
| 46 | `authorize-policy="AppAccess"` | Governance link in profile dropdown |

### Guide Layout (`_GuideLayout.cshtml`, `src/Sections/Humans.Guide/Views/Shared/_GuideLayout.cshtml`)

| Line | Check | Controls |
|---|---|---|
| 30 | `authorize-policy="AdminOnly"` | "Refresh from GitHub" button |

### Shift Views

| View | Line | Check | Controls |
|---|---|---|---|
| `Shifts/Index.cshtml` (`src/Sections/Humans.Shifts`) | 82 | `authorize-policy="ShiftsPolicies.DepartmentRead"` | Dashboard button |
| `Shifts/Index.cshtml` | 83 | `authorize-policy="AdminOnly"` | Settings button |
| `Shifts/NoActiveEvent.cshtml` | 8 | `authorize-policy="AdminOnly"` | "Configure Event Settings" link |
| `ShiftDashboard/Index.cshtml` | 58 | `authorize-policy="ShiftsPolicies.Read"` | Volunteer Tracking entry card |
| `ShiftDashboard/Index.cshtml` | 194 | `authorize-policy="ShiftsPolicies.Read"` | Coordinator activity column |
| `ShiftDashboard/Index.cshtml` | 268, 278 | `authorize-policy="ShiftsPolicies.Manage"` | Per-row signup-action cells |
| `VolunteerTracking/_VolunteerHeatmap.cshtml` | 5 | `(await AuthService.AuthorizeAsync(User, ShiftsPolicies.ManageVolunteers)).Succeeded` | Drives `canWrite` flag for cell-level write actions |
| `VolunteerTracking/_VolunteerUnbookedHeatmap.cshtml` | 5 | `(await AuthService.AuthorizeAsync(User, ShiftsPolicies.ManageVolunteers)).Succeeded` | Drives `canWrite` flag for cell-level write actions |

### Profile Views

| View | Line | Check | Controls |
|---|---|---|---|
| `Profile/Index.cshtml` (`src/Sections/Humans.Users`) | 21 | `authorize-policy="UsersPolicies.Read"` | "Admin" link to AdminDetail |
| `Profile/Index.cshtml` | 31 | `(await AuthService.AuthorizeAsync(User, TeamsPolicies.Read)).Succeeded` | `ProfileCardViewMode.Admin` vs `Public` for non-own profiles |
| `ProfileEmails/Emails.cshtml` | 12 | `(await AuthService.AuthorizeAsync(User, PolicyNames.AdminOnly)).Succeeded` | Admin-only manual-verify control |
| `ProfileEmails/Emails.cshtml` | 15 | `(await AuthService.AuthorizeAsync(User, UsersPolicies.Manage)).Succeeded` | Edit controls in the admin context; Board reads another member's emails and changes nothing |
| `UsersAdmin/AdminDetail.cshtml` | 170 | `authorize-policy="UsersPolicies.Manage"` | Actions card (suspend, unsuspend, reject) |

### Governance Views

| View | Line | Check | Controls |
|---|---|---|---|
| `Governance/BoardVoting/Detail.cshtml` (`src/Sections/Humans.Governance`) | 93 | `authorize-policy="BoardOnly"` | Vote casting card |
| `Governance/Votes/Admin/Index.cshtml` | 61, 69, 90, 105 | `authorize-policy="AdminOnly"` | Open / extend / cancel controls on assembly votes |

### Team Views

| View | Line | Check | Controls |
|---|---|---|---|
| `Team/Index.cshtml` (`src/Sections/Humans.Teams`) | 14 | `(await AuthService.AuthorizeAsync(User, TeamsPolicies.Read)).Succeeded` | "Summary" + "Sync Status" toolbar buttons on the Teams landing page |
| `Team/Summary.cshtml` | 19 | `authorize-policy="TeamsPolicies.Manage"` | "Create Team" button (matches `TeamController.CreateTeam`) |
| `Team/Summary.cshtml` | 47 | `authorize-policy="TeamsPolicies.Read"` | Actions column header |
| `Shared/Components/TeamAdminRowShifts/Default.cshtml` (`src/Sections/Humans.Shifts`) | 5 | `(await AuthService.AuthorizeAsync(User, PolicyNames.BoardOrAdmin)).Succeeded` | Pending-shift-signup badge link on the admin team row |
| `Team/_AdminTeamRow.cshtml` | 81 | `authorize-policy="TeamsPolicies.Read"` | Actions column cell (Edit button) |
| `Team/_AdminTeamRow.cshtml` | 88, 95 | `authorize-policy="AdminOnly"` | Deactivate and erase-members forms (match `TeamController.DeleteTeam` and `EraseMembers`) |
| `Team/EditTeam.cshtml` | 59, 108 | `authorize-policy="TeamsPolicies.Manage"` | Group-reactivation confirmation and the Save button (Board reads the form) |
| `Team/EditTeam.cshtml` | 95 | `authorize-policy="AdminOnly"` | "Sensitive team" checkbox |
| `Team/Details.cshtml` | 323 | `(await AuthService.AuthorizeAsync(User, TeamsPolicies.Manage)).Succeeded` | Drives `canOpenStore` flag (OR'd with coordinator-of-active-top-level-department) for the "Open store" button |
| `Team/Details.cshtml` | 404 | `authorize-policy="@PolicyNames.BoardOrAdmin"` | "Roster" link (matches `TeamAdminController.Roster`'s action-level policy) |

### Camp Views

| View | Line | Check | Controls |
|---|---|---|---|
| `Camp/Index.cshtml` (`src/Sections/Humans.Camps`) | 9 | `authorize-policy="CampsPolicies.Read"` | "Camps Admin" link |
| `Camp/Index.cshtml` | 63 | `authorize-policy="CampsPolicies.Read"` | "Show lead positions" filter |
| `Camp/Index.cshtml` | 22 | `authorize-policy="AppAccess"` | "Register a barrio" button |
| `CampAdmin/Index.cshtml` | 338 | `authorize-policy="AdminOnly"` | Danger Zone card (Delete Camp) |

### Ticket Views

| View | Line | Check | Controls |
|---|---|---|---|
| `Ticket/Index.cshtml` (`src/Sections/Humans.Tickets`) | 253 | `authorize-policy="TicketsPolicies.Manage"` | "Sync Now" form |
| `Ticket/Index.cshtml` | 259 | `authorize-policy="AdminOnly"` | "Full Re-sync" form |
| `Ticket/Index.cshtml` | 267 | `authorize-policy="TicketsPolicies.Read"` | Export link |
| `Ticket/SalesAggregates.cshtml` | 104 | `(await AuthService.AuthorizeAsync(User, TicketsPolicies.Manage)).Succeeded` | TicketsAdmin export control |
| `Ticket/SalesAggregates.cshtml` | 108 | `(await AuthService.AuthorizeAsync(User, PolicyNames.AdminOnly)).Succeeded` | Admin-only donations export (`ExportDonations`) |
| `Ticket/_TicketNav.cshtml` | 23 | `authorize-policy="AdminOnly"` | "Backfill" tab |
| `Tickets/Admin/Sales/*.cshtml`, `Tickets/Admin/Platforms/_PlatformCard.cshtml`, `Tickets/Admin/Gate.cshtml`, `Tickets/Admin/Contacts.cshtml` | various | `authorize-policy="@TicketsPolicies.Manage"` / `"@PolicyNames.AdminOnly"` | Write controls on the sales, resale, companion, platform, gate-password and contacts pages (Manage); cancel, restore and override controls (AdminOnly), matching the controllers' action policies |

### Google Views

| View | Line | Check | Controls |
|---|---|---|---|
| `Google/_SyncTabContent.cshtml` | 8 | `(await AuthService.AuthorizeAsync(User, PolicyNames.AdminOnly)).Succeeded` | Drives `canExecuteActions` flag for execute-action buttons on the Google sync tab |
| `Google/_SyncTabContent.cshtml` | 9 | `(await AuthService.AuthorizeAsync(User, PolicyNames.BoardOrAdmin)).Succeeded` | Drives `canViewAudit` flag for the audit-log link on the Google sync tab |

### Campaign Views

| View | Line | Check | Controls |
|---|---|---|---|
| `Campaign/Detail.cshtml` (`src/Sections/Humans.Campaigns`) | 12 | `var isAdmin = (await AuthService.AuthorizeAsync(User, PolicyNames.AdminOnly)).Succeeded` | Drives admin-gated buttons below |
| `Campaign/Detail.cshtml` | 13 | `var canGenerateCodes = (await AuthService.AuthorizeAsync(User, TicketsPolicies.Manage)).Succeeded` | Drives "Generate Codes" form |

### Admin / Store / Finance Views

| View | Line | Check | Controls |
|---|---|---|---|
| `Store/Index.cshtml` (`src/Sections/Humans.Store`) | 9 | `authorize-policy="StorePolicies.Read"` | Catalog / Summary / Payments admin button group on the Store landing page |
| `Expenses/New.cshtml` (`src/Sections/Humans.Expenses`) | 25 | `authorize-policy="FinancePolicies.Manage"` | "For member" submitter picker |
| `Tasks/Index.cshtml` (`src/Sections/Humans.Tasks`) | 12 | `authorize-policy="@TasksPolicies.Read"` | Link to `/Tasks/Admin` |
| `Rideshare/Mine.cshtml` (`src/Sections/Humans.Rideshare`) | 6 | `(await AuthService.AuthorizeAsync(User, RidesharePolicies.Manage)).Succeeded` | Drives `canAdminister` flag |
| `SurveyAdmin/Results.cshtml` / `Builder.cshtml` / `Queue.cshtml` (`src/Sections/Humans.Surveys`) | breadcrumbs, ranked availability, queue actions | `authorize-policy="@...SurveysPolicies.Read"` / `SurveysPolicies.Manage` | Admin breadcrumbs for readers; the edit breadcrumb, ranked availability and approve/reject only for Surveys Admin/Admin |

### Shared Components

| View | Line | Check | Controls |
|---|---|---|---|
| `Shared/Components/ProfileCard/Default.cshtml` (`src/Sections/Humans.Users`) | 46 | `(await AuthService.AuthorizeAsync(User, UsersPolicies.Read)).Succeeded` | Admin / Board view of profile card |
| `Shared/_HumanPopover.cshtml` (`src/Sections/Humans.Users`) | 5 | `(await AuthService.AuthorizeAsync(User, TeamsPolicies.Read)).Succeeded` | Drives `canSeeHiddenTeams` flag (hidden-team list in popover) |
| `Shared/_HumanPopover.cshtml` | 9 | `(await AuthService.AuthorizeAsync(User, PolicyNames.AnyAdminRole)).Succeeded` | Drives `canSeeCamp` flag (camp membership in popover) |
| `Shared/_HumanPopover.cshtml` | 17 | `(await AuthService.AuthorizeAsync(User, UsersPolicies.Read)).Succeeded` | UsersAdmin/Board/Admin popover details (preferred-language flag) |
| `WidgetGallery/Index.cshtml` (`src/Sections/Humans.Debug`) | 805 / 810 | `authorize-policy="@PolicyNames.AdminOnly"` / `authorize-policy="DefinitelyNotARealPolicyName"` | Documentation/demo of the TagHelper (not production gating) |
| `AuthorizeViewTagHelper` (`src/Humans.Base/TagHelpers/AuthorizeViewTagHelper.cs`) | — | `IAuthorizationService.AuthorizeAsync(user, Policy)` | Backs every `authorize-policy="..."` attribute above |
| `AdminNavItems` (`src/Humans.Web/ViewComponents/AdminNavItems.cs`) | 69 | `IAuthorizationService.AuthorizeAsync(user, null, item.Policy)` (else the item's `RoleCheck`) | Filters the admin sidebar groups and tabs per item |
| `AdminSidebarViewComponent` | 26 | `IAuthorizationService.AuthorizeAsync(HttpContext.User, PolicyNames.AnyAdminRole)` | Dashboard link in the admin sidebar |
| `SectionNavViewComponent` (`src/Humans.Base/ViewComponents/`) | 64 | `IAuthorizationService.AuthorizeAsync(HttpContext.User, null, item.Policy)` | Filters section-contributed top-nav links |

---

## 3. Same-Rule-Different-Spelling Table

Controllers and views express the same rule by referencing the same constant — the controller via `[Authorize(Policy = ...)]`, the view via `authorize-policy="@..."` (or `(await AuthService.AuthorizeAsync(User, X)).Succeeded` when a boolean is needed). A section's own policies are spelled through its `<Section>Policies` class; a view writes the full name (`authorize-policy="@Humans.Teams.Contracts.TeamsPolicies.Manage"`) unless its `_ViewImports` brings the namespace in. The legacy `RoleChecks.*` / `ShiftsRoles.*` helpers are invoked from no view.

| Rule | Controller Spelling | View Spelling |
|---|---|---|
| Admin only | `[Authorize(Policy = PolicyNames.AdminOnly)]` | `authorize-policy="AdminOnly"` |
| Any admin role (admin shell) | `[Authorize(Policy = PolicyNames.AnyAdminRole)]` | `authorize-policy="AnyAdminRole"` |
| Board or Admin | `[Authorize(Policy = PolicyNames.BoardOrAdmin)]` | `authorize-policy="BoardOrAdmin"` |
| A section's read (section admin, Board, Admin) | class-level `[Authorize(Policy = <Section>Policies.Read)]` | `authorize-policy="@...<Section>Policies.Read"` on nav links and read panels |
| A section's write (section admin, Admin) | `[Authorize(Policy = <Section>Policies.Manage)]` on every POST, create/edit form GET and export | `authorize-policy="@...<Section>Policies.Manage"` on each POST form, create/edit link and export link |
| Scanner access (roles + gate terminal) | `[Authorize(Policy = PolicyNames.ScannerAccess)]` | (no current view spelling) |
| Gate admit (gate write actions) | `[Authorize(Policy = PolicyNames.GateAdmit)]` | (no current view spelling) |

## 4. Enforcement Gaps

### View-Only (button hidden, no server-side attribute guard)

| Location | Check | Risk |
|---|---|---|
| `CampAdmin/Index.cshtml` — "Delete Camp" | `authorize-policy="AdminOnly"` in view | Delete action has `[Authorize(Policy = PolicyNames.AdminOnly)]` — **OK, narrower than class-level CampsPolicies.Manage**. |
| `Team/Summary.cshtml` / `_AdminTeamRow.cshtml` — Create/Edit links, Deactivate form | `authorize-policy="TeamsPolicies.Manage"` on Create, `TeamsPolicies.Read` on the Edit column, `authorize-policy="AdminOnly"` on the Deactivate form | Match `TeamController.CreateTeam` (`TeamsPolicies.Manage`), `EditTeam` GET (`TeamsPolicies.Read`) and `DeleteTeam` (`AdminOnly`) — **OK**. |
| `Ticket/_TicketNav.cshtml` — Backfill / Settings links | `authorize-policy="AdminOnly"` in view | Targets `Shifts/Settings` / Ticket admin actions which have `[Authorize(Policy = PolicyNames.AdminOnly)]` — **OK**. |

### Server-Only (protected endpoint, no visible UI gating)

| Endpoint | Roles | Note |
|---|---|---|
| `GoogleController` actions with their own policies (`Sync`, `SyncPreview`, `ProvisionEmail`, `Resource`, `Human`) | TeamsPolicies.Read (Sync, the read-only SyncPreview) / BoardOrAdmin / UsersPolicies.Read / UsersPolicies.Manage | Each action has its own policy. `MonitorController.CheckDriveActivity` is `AdminOnly`. |
| `FacilitatedMessageController.SendMessage` (GET/POST `/Email/SendMessage/{id}`) | `[Authorize]` (any authenticated human) | Email serves it; refuses self-send and opted-out recipients. |
| `TeamMessageController.SendMessage` (GET/POST `/Teams/{teamId}/SendMessage/{id}`) | `[Authorize]` + in-method team check | Teams serves send as team; 403 unless the viewer coordinates the active team and its group is linked and synced (no Admin bypass); refuses self-send and opted-out recipients. |
| `MemberOutboxController.AdminOutbox` | `UsersPolicies.Read` | Email's "Email Outbox" card on the admin human-detail page links here. |

### Runtime-Only Guards (no attribute, enforced in method body)

These actions rely on `if` checks + early return/forbid instead of `[Authorize(Policy)]`:

| Controller | Action | Guard |
|---|---|---|
| `ShiftAdminController` | All non-public actions | Coordinator-of-department check via `ResolveDepartmentManagementAsync` → `HumansTeamControllerBase.ResolveDepartmentAccessAsync` (resource-based) |
| `TeamAdminController` | Most non-public actions | Team-management check via `HumansTeamControllerBase.ResolveTeamManagementAsync` (`TeamPermissionRequirements.Manage` on `TeamOwner.Of(team.Id)`, Permissions' `PermissionRequirement`); `AuthorizationService.AuthorizeAsync(User, TeamsPolicies.Manage)` gates the role-management toggle (`Roles`, `EditRole`, `ToggleManagement`) |
| `TeamAdminController` | `EarlyEntry` / `EarlyEntry/Add` / `EarlyEntry/Edit` / `EarlyEntry/Remove` / `EarlyEntry/LookupTicket` | EE-management check via `ResolveEarlyEntryManagementAsync` → `AuthorizeAsync(User, TeamOwner.Of(team.Id), TeamPermissionRequirements.EarlyEntry)` (Admin, TeamsAdmin and EarlyEntryAdmin on any team; `Teams.EarlyEntry` holders on the team or its department) |
| `BudgetController` | `Index`, `Summary`, `CategoryDetail`, line-item CRUD | `authService.AuthorizeAsync(User, FinancePolicies.Manage)` and `authService.AuthorizeAsync(User, category, BudgetOperationRequirement.{View, Edit})` |
| `CampController` | All management actions | `_authorizationService.AuthorizeAsync(User, camp, CampOperationRequirement.Manage)` via `HumansCampControllerBase` |
| `ContainerController` | All non-public actions | `_authorizationService.AuthorizeAsync(User, target, ContainerOperationRequirement.{Manage, Place})` (resource-based) |
| `EventsController` | Barrio-event submit/create/edit/update/withdraw | `_authorizationService.AuthorizeAsync(User, camp, CampOperationRequirement.SubmitEvent)` via `HumansCampControllerBase.ResolveCampEventManagementAsync` (resource-based); plus owner-or-`EventsRoles.IsEventsAdmin` gate on Edit/Update endpoints |
| `ExpensesController` | Every report action (View, Edit + line CRUD, Submit, Withdraw, Endorse, CoordinatorReject, DeclineLine, Approve, FinanceReject, RequeueHoldedPush) | `authService.AuthorizeAsync(User, report, new ExpenseReportOperationRequirement(ExpenseReportOperation.X))` (resource-based) |
| `ExpensesController` | `LineEdit` / `LineProofs` read-only view, `Iban` | Inline submitter check on top of the `Edit` grant (`report.SubmitterUserId == userId`) |
| `TeamController` | `EditTeam` (POST) `IsSensitive` flag | `authorizationService.AuthorizeAsync(User, PolicyNames.AdminOnly)` — non-Admin posts leave `IsSensitive` unchanged |
| `StoreController` | Order CRUD/pay/payments | `authService.AuthorizeAsync(User, order, OrderOperationRequirement.*)` (resource-based); `RecordPayment` additionally checks `RecordFinancePayment` when the method is a bank transfer or refund |
| `PreapprovalsAdminController` | `New`; per-program pages and grant POSTs | `FinancePolicies.Manage` on `New`; `AuthorizeAsync(User, program, ProgramOperationRequirement.{View, Manage, Administer})` for the rest (resource-based; Board passes `View` only) |
| `RolesController` | `Owner`, `Add`, `Edit`, `Delete` (and the service on `Assign`/`Unassign`) | `IRoleManagementService.CanManageAsync(owner, userId)`: Admin, RolesAdmin, or a coordinator of the owner or an ancestor; only Admin and RolesAdmin touch a coordinator role |
| `TasksController` | Every read and write | `TasksAccess` (built from `IPermissionService.GetOwnersAsync(userId, Tasks.Manage)` and `TasksPolicies.Read`): hidden tasks filtered, writes need `Tasks.Manage` on the task's team |
| `IssuesController` | All mutating actions | `_authorization.AuthorizeAsync(User, issue, IssuesOperationRequirement.Handle)` (resource-based) |
| `CityPlanningController` / `CityPlanningApiController` | All actions except `Index`/`GetState` | `authorizationService.AuthorizeAsync(User, PolicyNames.CityPlanningMapAdmin)` and lead-of-camp checks; polygon save asks the map-admin policy, else `CanUserEditAsync`; the container-placement endpoints authorize `ContainerOperationRequirement.Place` |
| `GovernanceBoardVotingController` | `Detail` | `RoleChecks.IsAdmin(User)` drives the admin view-model flag (Finalize affordance) — the `Finalize` POST itself is attribute-gated `AdminOnly` |
| `SystemRolesController.AddRole/RevokeRole` (`src/Sections/Humans.Auth`) | After `[Authorize(Policy)]` attribute | `authorizationService.AuthorizeAsync(User, roleName, PolicyNames.SystemRoleManage)` enforces the role-list filter |
| `ProfileEmailsController` email-edit endpoints | After class-level `[Authorize]` | `_authorizationService.AuthorizeAsync(User, userId, UserEmailOperations.Edit)` (resource-based) |
| `TicketController.Index` | After class-level policy | `FinanceRoles.IsFinanceAdmin(User)` toggles finance-only metrics |
| `MembershipRequiredFilter` | All authenticated requests | Gates the app purely on stored `UserState` (stamped on the principal by `SystemRoleClaimsTransformation`): only `Active` reaches the app; `DeletePending` → `/Gdpr/Deletion`, Suspended/AdminSuspended/Rejected/Deleted/Merged → `/Gdpr/Status`, Bare/unseeded → `/OnboardingWidget`. Roles do not bypass the gate. A Backdoor-API-key-authenticated request passes through because every key-authed controller is `[AllowAnonymous]` (`IsPublicEndpoint` below); the key's owner is always `Active`, since the key scheme refuses anyone else. `Deleted`/`Merged` accounts reach only `[AllowAnonymous]` endpoints and `Gdpr/Status` (`[AllowBeforeActiveMembership(Terminal = true)]`) — a lingering cookie never reaches a profile. Anything else a non-Active account may use carries `[AllowBeforeActiveMembership]` in its own section. `[AllowAnonymous]` endpoints pass through (`IsPublicEndpoint`), except `Home/Index`, which is the public landing page and the member dashboard on one route and stays gated. For every other state, exempt controllers (`Account`, `OnboardingWidget`, `Consent`, `User`, `Language`, `Guest`, `GovernanceApplications`, `Issues`, `Notifications`, `Survey`), the own-profile maintenance actions on `Profile` (`Index`, `Me`, `Edit`, `Privacy`, `Medical`), `CommunicationPreferences` (`Index`, `UpdatePreference` — own preferences, Email), `TicketParticipation.DeclareNotAttending` / `UndoNotAttending` (own not-attending declaration, Tickets) and `ProfileEmails` (own email/linked-account grid actions), `MemberOutbox.MyOutbox` (own outbox, Email), `CantinaProfile.Dietary` (own dietary form, Cantina), `MemberData.RequestDeletion` / `MemberData.DownloadData` (own deletion request and export, Gdpr), and `[AllowAnonymous]` pass through; other humans' profiles, messaging, search and admin email actions require `Active`. |
| `NameRequiredFilter` | All requests | Global action filter (registered in `Program.cs` before `MembershipRequiredFilter`). Redirects any authenticated user with no real `BurnerName` to the name form; never blocks sign-in (only redirects). A Backdoor-API-key-authenticated request passes through as an `[AllowAnonymous]` endpoint — a JSON client cannot fill in the name form. `Deleted`/`Merged` accounts (names cleared by anonymization) pass through to `MembershipRequiredFilter`'s status wall. Exempt controllers (`Account`, `Language`), exempt actions (`OnboardingWidget/Names`, `Home/Error`, `Home/Privacy`), and `[AllowAnonymous]` endpoints other than `Home/Index` (`MembershipRequiredFilter.IsPublicEndpoint`) pass through. |
| `HangfireAuthorizationFilter` | Hangfire dashboard | `RoleChecks.IsAdminOrBoard(User)`; read-only unless Admin |
| `AgentController.Ask` | Per-request | `auth.AuthorizeAsync(User, user.Id, [new AgentRateLimitRequirement()])` (resource-based; requirement instantiated directly rather than via a named policy) |
| `GateController.Decision` | Supervisor overrides (too-early / unconfirmed-EE admit, child-without-ID waiver) | Shared override PIN from `Gate:SupervisorPin` config, verified server-side (`SupervisorPinValid` — SHA-256 fixed-time compare) and brute-force-throttled via `GatePinThrottle` (one shared bucket for the terminal: 5 tries / 15 min); fail-closed when no PIN is configured. The PIN authorizes but cannot attribute — the event records the gate account. |
| `GateController.Undo` | Reversing an admit at the gate | Shared supervisor PIN from `Gate:SupervisorPin`, same verification and `GatePinThrottle` bucket as `Decision` overrides; the undo is attributed to the authenticated principal (the gate account). |

---

## 5. Canonical Policy Name Table

**Board can see everything and change nothing.** A section with its own admin role owns a `<Section>Policies` class in its Contracts with a `Read` and a `Manage` constant: `Read` (section admin, Board, Admin) gates the GETs, nav items and tiles; `Manage` (section admin, Admin) gates every POST, the create/edit forms and the personal-data exports. `BoardReadsEverythingTests` pins `Read = Manage + Board` for every such class and fails any write endpoint whose role gates all admit Board, outside the writes Board makes by design (Governance, workgroups, legal documents) and the audited reveals.

`PolicyNames` in Base keeps only what no one section owns: `AdminOnly`, `AnyAdminRole`, `BoardOnly`, `BoardOrAdmin`, `AppAccess`, `ScannerAccess`, `GateAdmit`, `ReviewQueueAccess`, `ConsentAdminBoardOrAdmin`, `SystemRoleManage`, plus `CityPlanningMapAdmin` and `ExpenseReportView`, which have not moved yet. Shell's `AuthorizationPolicyExtensions.AddHumansAuthorizationPolicies` registers the platform ones (`AdminOnly`, `AnyAdminRole`, `BoardOnly`, `BoardOrAdmin`, `AppAccess`, `SystemRoleManage`); Tickets registers `ScannerAccess` and `GateAdmit` (Gate, Scanner and the onsite roster all depend on Tickets), and Consent registers `ReviewQueueAccess`; every other policy is registered by its owning section's `ISectionPolicies`, discovered by `SectionDiscoveryExtensions.DiscoverImplementations<ISectionPolicies>()` and applied additively through `services.Configure<AuthorizationOptions>`.

| Owning section | Policies registered in its `Section.cs` |
|---|---|
| Camps | `CampsPolicies.Read`, `CampsPolicies.Manage`, `CampsPolicies.Compliance` |
| Cantina | `CantinaPolicies.Read`, `CantinaPolicies.Manage` |
| CityPlanning | `CityPlanningMapAdmin` |
| Consent | `ConsentAdminBoardOrAdmin` |
| Events | `EventsPolicies.Read`, `EventsPolicies.Manage` |
| EarlyEntry | `EarlyEntryPolicies.Roster` |
| Expenses | `ExpenseReportView` |
| Finance | `FinancePolicies.Read`, `FinancePolicies.Manage` (also gate Budget admin, Holded, Pleo, the Stripe mirror and the expense decisions) |
| Grants | `GrantsPolicies.Read`, `GrantsPolicies.Manage`; `GrantPrograms` — section-local in `GrantProgramsPolicy` |
| Permissions | `PermissionsPolicies.Read` (cross-section; registered in Shell's `AuthorizationPolicyExtensions`) |
| Preapprovals | `PreapprovalsManage`, `PreapprovalsAccess` — section-local in `PreapprovalsPolicies` |
| Rideshare | `RidesharePolicies.Read`, `RidesharePolicies.Manage` |
| Roles | `RolesPolicies.Read` |
| Shifts | `ShiftsPolicies.Read`, `ShiftsPolicies.Manage`, `ShiftsPolicies.ManageVolunteers`, `ShiftsPolicies.DepartmentRead`, `ShiftsPolicies.PrivilegedSignupApprover` |
| Store | `StorePolicies.Read`, `StorePolicies.Manage` |
| Tasks | `TasksPolicies.Read` |
| Teams | `TeamsPolicies.Read`, `TeamsPolicies.Manage` |
| Tickets | `TicketsPolicies.Read`, `TicketsPolicies.Manage` (also gate Campaigns' detail page and code generation, and the Gate admin pages) |

| Policy | Roles | Notes |
|---|---|---|
| `AdminOnly` | Admin | Also `RoleChecks.IsAdmin` |
| `AnyAdminRole` | Every catalogued role with `OpensAdminShell` | Admin-shell entry-point gate |
| `BoardOnly` | Board | |
| `BoardOrAdmin` | Board, Admin | Board's own decisions (Governance, workgroups, legal documents) and the operator tooling reads |
| `UsersPolicies.Read` | UsersAdmin, Board, Admin | Human admin pages, the admin cards on a profile, Google's per-human page |
| `UsersPolicies.Manage` | UsersAdmin, Admin | Suspend, unsuspend, reject, role assignment, Workspace email and provisioning |
| `UsersPolicies.MedicalDataViewer` | Board, Admin | The audited medical reveal |
| `TeamsPolicies.Read` | TeamsAdmin, Board, Admin | Teams summary, team settings form, Google resource sync |
| `TeamsPolicies.Manage` | TeamsAdmin, Admin | Create and edit teams; deleting a team is `AdminOnly` |
| `CampsPolicies.Read` | CampsAdmin, Board, Admin | Camps admin overview and roles |
| `CampsPolicies.Manage` | CampsAdmin, Admin | Season decisions, camp settings, camp roles, the camps export |
| `CampsPolicies.Compliance` | CampsAdmin, Board, Admin OR any team/sub-team coordinator | Composite (`CampComplianceAccessHandler`) |
| `CityPlanningMapAdmin` | CampsAdmin, Admin OR any city-planning team member | Composite (`CityPlanningMapAdminHandler`) |
| `TicketsPolicies.Read` | TicketsAdmin, Board, Admin | |
| `TicketsPolicies.Manage` | TicketsAdmin, Admin | Syncs, exports, transfer decisions, contacts import, gate password and staff PINs, discount codes |
| `ScannerAccess` | TicketsAdmin, Board, Admin OR `SystemUserIds.GateTerminal` | Composite assertion; the read-only gate and scanner |
| `GateAdmit` | TicketsAdmin, Admin OR `SystemUserIds.GateTerminal` | Composite assertion; the gate write actions. Board reads the gate and admits no one |
| `FinancePolicies.Read` | FinanceAdmin, Board, Admin | Finance, Budget admin, Holded, Pleo, Stripe mirror |
| `FinancePolicies.Manage` | FinanceAdmin, Admin | Every Finance, Budget, Holded, Pleo, Stripe mirror and expense decision |
| `EventsPolicies.Read` | EventsAdmin, Board, Admin | |
| `EventsPolicies.Manage` | EventsAdmin, Admin | Moderation, categories, venues, guide settings, the CSV export |
| `CantinaPolicies.Read` | CantinaAdmin, Board, Admin | Roster and the audited health reveal |
| `CantinaPolicies.Manage` | CantinaAdmin, Admin | The roster CSVs |
| `RidesharePolicies.Read` | RideshareAdmin, Board, Admin | |
| `RidesharePolicies.Manage` | RideshareAdmin, Admin | Destination and travel windows |
| `GrantsPolicies.Read` | GrantsAdmin, Board, Admin | Every grant program |
| `GrantsPolicies.Manage` | GrantsAdmin, Admin | Create and edit programs |
| `SurveysPolicies.Read` | SurveysAdmin, Board, Admin | The approval queue, recipient review, the official link |
| `SurveysPolicies.Manage` | SurveysAdmin, Admin | Approve, reject, open, close, send, ranked availability |
| `PermissionsPolicies.Read` | RolesAdmin, Board, Admin | `/Permissions/Admin`, read-only overview of declared permissions and active grants |
| `RolesPolicies.Read` | RolesAdmin, Board, Admin | `/Roles/Admin`, read-only; managing an owner's roles is `IRoleManagementService.CanManageAsync`, not a policy |
| `TasksPolicies.Read` | TasksAdmin, Board, Admin | `/Tasks/Admin` and seeing hidden tasks; writes need the `Tasks.Manage` permission |
| `EarlyEntryPolicies.Roster` | EarlyEntryAdmin, Board, Admin | The early-entry roster |
| `StorePolicies.Read` | StoreAdmin, FinanceAdmin, Board, Admin | |
| `StorePolicies.Manage` | StoreAdmin, FinanceAdmin, Admin | Catalog changes and payment repairs; also `StoreRoles.CanAdministerStore` |
| `ReviewQueueAccess` | ConsentAdmin, Board, Admin | Untouched until the review queue is retired |
| `ConsentAdminBoardOrAdmin` | ConsentAdmin, Board, Admin | Same |
| `ShiftsPolicies.Read` | ShiftsAdmin, Board, Admin | Volunteer tracking, workload, post-event stats |
| `ShiftsPolicies.Manage` | ShiftsAdmin, Admin | Voluntell from the dashboard, the volunteer-tracking export |
| `ShiftsPolicies.ManageVolunteers` | ShiftsAdmin, Admin | Rota moves and the volunteer-tracking grid; also `ShiftsRoles.IsVolunteerManager` |
| `ShiftsPolicies.DepartmentRead` | `ShiftsPolicies.Read` OR any team coordinator | Composite (`IsAnyTeamManagerOrCoordinatorHandler`); the dashboard and shift summaries |
| `ShiftsPolicies.PrivilegedSignupApprover` | Admin | Also `ShiftsRoles.IsPrivilegedSignupApprover` |
| `AppAccess` | `UserState == Active` | The single nav-visibility gate |
| `SystemRoleManage` | Resource-based (target role name) | Wraps Auth's `SystemRoleOperationRequirement.Manage` — see §6 |
| `PreapprovalsManage` | Admin, Board, FinanceAdmin OR a manager of any program | Section-local, composite (`PreapprovalsPolicyHandler`) |
| `PreapprovalsAccess` | `PreapprovalsManage` OR anyone with a grant or an open program | Section-local, composite |
| `ExpenseReportView` | Resource-based (the expense report) | Wraps `ExpenseReportOperationRequirement(View)` — see §6, peterdrier/Humans#1838 |

The per-object handlers (team admin pages, Google team resources, member email edits, the shift admin page, Preapprovals and Grants programs, surveys) deny Board every write and let it read through the section's Read policy or a `View`/`ViewResults`/`Preview` operation. Grants and Surveys each gained a section admin role (`GrantsAdmin`, `SurveysAdmin`) for the writes Board used to make.

### Notes on Policy Design

- `ShiftsPolicies.Read` and `ShiftsPolicies.DepartmentRead` are intentionally distinct: the first is role-list-based, the second additionally permits any team manager/coordinator (composite via `IsAnyTeamManagerOrCoordinatorHandler`).
- `AppAccess` is the single nav-visibility gate: `UserState == Active` (the user entered their legal name). A plain `RequireAssertion` — no custom requirement/handler. It replaced the former `IsActiveMember` / `ActiveMemberOrShiftAccess` policies (and there is no separate shift access).
- `CampsPolicies.Compliance` is deliberately broader than `CampsPolicies.Manage`: it short-circuits for CampsAdmin/Board/Admin and otherwise admits any team/sub-team coordinator (composite via `CampComplianceAccessHandler`, reusing the same `IShiftService.GetCoordinatorTeamIdsAsync` lookup as `IsAnyTeamManagerOrCoordinatorHandler`). It gates only the read-only Barrios compliance matrix; the camp-management writes in `CampAdminController` stay on `CampsPolicies.Manage`.
- `UsersPolicies.MedicalDataViewer` is a data-access policy, not a page-access policy. It controls whether the medical reveal is offered within pages the user already has access to (the member's profile page, `/Profile/{id}`); the text itself comes only from Users' audited `POST /Profile/{id}/Medical/Reveal`.
- Operator tooling (`/Debug/*`, `/Backdoor`, `/Agent/Admin/*`, Hangfire) is `BoardOrAdmin` to read; every state-changing POST there is `AdminOnly`.
- `GateAdmit` is `ScannerAccess` minus Board (same assertion, `admitsBoard: false`): the durable gate write surface (`/Gate/Decision`, `/Gate/Undo`) never rides on the read-only Scanner gate. Supervisor overrides inside `Decision` are a second factor on top of the policy — the shared `Gate:SupervisorPin`, not an identity check (see §4).
- `AnyAdminRole` gates the admin-shell entry point (`/Admin`). Sidebar items inside the shell are filtered per-item by `AdminSidebarViewComponent` against each item's policy. The role list is derived from the sections' `ISectionRoles` through Auth's `RoleCatalog` (every role with `OpensAdminShell`), so a new section role joins without a Shell edit.
- Object-relative policies (coordinator of specific team, camp lead of specific camp, camp-event submitter, budget category for coordinator's department, manageable role for UsersAdmin, expense reports, store orders, containers, issues, user-email edits, agent rate-limit) are implemented as resource-based authorization handlers — see §6.

---

## 6. Resource-Based Authorization Handlers

Resource-based authorization handlers are subclasses of `AuthorizationHandler<TRequirement, TResource>` (or `AuthorizationHandler<TRequirement>` / `IAuthorizationHandler` directly when the same handler covers multiple resource shapes) that evaluate whether a user can perform an operation on a specific resource instance. They are invoked via `IAuthorizationService.AuthorizeAsync(User, resource, requirement)` from controllers (or controller base classes).

Every handler — resource-based and composite — lives in its owning section's `Authorization/` folder and is listed in that section's `authorization.md` (see Per-Section Inventories above). The composite (non-resource) handlers backing named policies:

| Handler | Requirement | Owning section | Backs policy |
|---|---|---|---|
| `IsAnyTeamManagerOrCoordinatorHandler` | `IsAnyTeamManagerOrCoordinatorRequirement` | Shifts | `ShiftsPolicies.DepartmentRead` |
| `CampComplianceAccessHandler` | `CampComplianceAccessRequirement` | Camps | `CampsPolicies.Compliance` |
| `CityPlanningMapAdminHandler` | `CityPlanningMapAdminRequirement` | CityPlanning | `CityPlanningMapAdmin` |
| `PreapprovalsPolicyHandler` | `ManagesPreapprovalsRequirement`, `PreapprovalsAccessRequirement` | Preapprovals | `PreapprovalsManage`, `PreapprovalsAccess` |

The only authorization files left in `src/Humans.Web/` are `Authorization/AuthorizationPolicyExtensions.cs`, `MembershipRequiredFilter.cs`, `NameRequiredFilter.cs`, the claims/identity plumbing (`HttpCurrentUserContext.cs`, `SystemRoleClaimsTransformation.cs`; `HumansUserClaimsPrincipalFactory` moved to `src/Sections/Humans.Users/Authorization/`) and `HangfireAuthorizationFilter.cs` at the project root. The framework-facing plumbing (`PolicyNames`, `RoleNames`, `RoleChecks`, `ISectionRoles`, `HumansControllerBase`, `AuthorizeViewTagHelper`, `SectionNavViewComponent`) lives in `src/Humans.Base/` under the namespaces `Humans.Base.Authorization` / `Humans.Base.Constants` / `Humans.Base.Controllers` / `Humans.Base.TagHelpers`.

### `IAuthorizationService.AuthorizeAsync` Call Sites

| File | Line | Call |
|---|---|---|
| `src/Humans.Web/Controllers/HomeController.cs` | 67 | `AuthorizeAsync(User, PolicyNames.BoardOrAdmin)` (`Error`: exception detail shown to Board and Admin only) |
| `src/Humans.Web/ViewComponents/AdminNavItems.cs` | 69 | `AuthorizeAsync(user, null, item.Policy)` (filters admin sidebar groups and tabs) |
| `src/Humans.Web/ViewComponents/AdminSidebarViewComponent.cs` | 26 | `AuthorizeAsync(HttpContext.User, PolicyNames.AnyAdminRole)` (dashboard link) |
| `src/Humans.Web/ViewComponents/AdminSummaryViewComponent.cs` | 34 | `AuthorizeAsync(HttpContext.User, null, tile.Policy)` (filters admin dashboard tiles) |
| `src/Humans.Base/TagHelpers/AuthorizeViewTagHelper.cs` | 54 | `AuthorizeAsync(user, Policy)` (driver of `<authorize-policy>` view tags) |
| `src/Humans.Base/ViewComponents/SectionNavViewComponent.cs` | 64 | `AuthorizeAsync(HttpContext.User, null, item.Policy)` (filters section nav items) |
| `src/Humans.Base/ViewComponents/AdminNavComposition.cs` | 51 | `AuthorizeAsync(user, policy)` (`IsShellPageAsync`: whether a page renders inside the admin shell) |
| `src/Sections/Humans.Agent/Controllers/AgentController.cs` | 59 | `AuthorizeAsync(User, user.Id, [new AgentRateLimitRequirement()])` (`Ask`; requirement instantiated directly, no `PolicyNames` constant) |
| `src/Sections/Humans.Auth/Controllers/SystemRolesController.cs` | 110, 164 | `AuthorizeAsync(User, roleName, PolicyNames.SystemRoleManage)` (`AddRole`, `RevokeRole`; goes through the named policy rather than passing `SystemRoleOperationRequirement.Manage` directly; see §5) |
| `src/Sections/Humans.Auth/ViewComponents/SystemRolesCardViewComponent.cs` | 23 | `AuthorizeAsync(UserClaimsPrincipal, UsersPolicies.Read)` (admin view mode only) |
| `src/Sections/Humans.Backdoor/Controllers/BackdoorController.cs` | 127, 130 | `AuthorizeAsync(User, PolicyNames.BoardOrAdmin)` (`SeesEveryKeyAsync`) and `AuthorizeAsync(User, PolicyNames.AdminOnly)` (`IsAdminAsync`) |
| `src/Sections/Humans.Backdoor/Controllers/BackdoorFinanceController.cs` | 387, 390 | `AuthorizeAsync(User, FinancePolicies.Manage)` (finance-wide routes) and `AuthorizeAsync(User, report, PolicyNames.ExpenseReportView)` (report and attachment routes; named policy, same as `SystemRoleManage` above) |
| `src/Sections/Humans.Budget/Controllers/BudgetController.cs` | 36, 96, 117 | `AuthorizeAsync(User, FinancePolicies.Manage)` (`Index`, `Summary` `CanEditBudget` flag, `CategoryDetail`) |
| `src/Sections/Humans.Budget/Controllers/BudgetController.cs` | 120, 123, 264 | `AuthorizeAsync(User, category, BudgetOperationRequirement.{View, Edit})` (`CategoryDetail` gate and edit flag; `AuthorizeCategoryEditAsync` for line-item writes) |
| `src/Sections/Humans.Campaigns/ViewComponents/CampaignCodesViewComponent.cs` | 20 | `AuthorizeAsync(UserClaimsPrincipal, UsersPolicies.Read)` (admin view mode only) |
| `src/Sections/Humans.Camps/Contracts/HumansCampControllerBase.cs` | 24, 53 | `AuthorizeAsync(User, camp, CampOperationRequirement.Manage)` (non-public season visibility; camp management resolver) |
| `src/Sections/Humans.Camps/Contracts/HumansCampControllerBase.cs` | 81 | `AuthorizeAsync(User, camp, CampOperationRequirement.SubmitEvent)` |
| `src/Sections/Humans.Camps/Controllers/CampController.cs` | 46 | `AuthorizeAsync(User, CampsPolicies.Read)` (`Index`) |
| `src/Sections/Humans.CityPlanning/Controllers/CityPlanningController.cs` | 26 | `AuthorizeAsync(User, PolicyNames.CityPlanningMapAdmin)` (map-admin gate) |
| `src/Sections/Humans.CityPlanning/Controllers/CityPlanningController.cs` | 296 | `AuthorizeAsync(User, new ContainerAuthorizationTarget(userCamp.Id) { Year = year }, ContainerOperationRequirement.Place)` (a camp lead with no map-admin policy opens the map for their own camp) |
| `src/Sections/Humans.CityPlanning/Controllers/CityPlanningApiController.cs` | 31 | `AuthorizeAsync(User, PolicyNames.CityPlanningMapAdmin)` (map-admin gate) |
| `src/Sections/Humans.CityPlanning/Controllers/CityPlanningApiController.cs` | 182, 218 | `AuthorizeAsync(User, ContainerAuthorizationTarget.For(container, year), ContainerOperationRequirement.Place)` (per-container `canEdit` flag in the listing; the private `RequireContainerPlacementAsync` helper gates container placement save, notes, clear) |
| `src/Sections/Humans.CityPlanning/ViewComponents/CampPlacementPhaseViewComponent.cs` | 37 | `AuthorizeAsync(UserClaimsPrincipal, PolicyNames.CityPlanningMapAdmin)` |
| `src/Sections/Humans.Containers/Controllers/ContainerController.cs` | 28 | `AuthorizeAsync(User, target, requirement)` (private `AuthorizeAsync` helper, called from every `Manage`/`Place` gate in the controller at 37, 40, 91, 149, including `GetAuthorizedContainerAsync`) |
| `src/Sections/Humans.Email/ViewComponents/OutboxCardViewComponent.cs` / `CommunicationPreferencesCardViewComponent.cs` | 19 / 14 | `AuthorizeAsync(UserClaimsPrincipal, UsersPolicies.Read)` (admin view mode only) |
| `src/Sections/Humans.Expenses/Controllers/ExpensesController.cs` | 597 | `AuthorizeAsync(User, owningReport, new ExpenseReportOperationRequirement(ExpenseReportOperation.View))` (attachment stream; 404 on denial) |
| `src/Sections/Humans.Expenses/Controllers/ExpensesController.cs` | 834 | `AuthorizeAsync(User, report, new ExpenseReportOperationRequirement(operation))` (private `AllowsAsync`: every other report operation, the per-action gate via the report resolver, and the Detail page's affordances) |
| `src/Sections/Humans.Expenses/Controllers/ExpensesController.cs` | 838 | `AuthorizeAsync(User, FinancePolicies.Manage)` (private `IsFinanceAdminAsync`: finance flag handed to the service, Review queue scope, New-report member picker) |
| `src/Sections/Humans.Finance/ViewComponents/PaymentDetailsViewComponent.cs` | 23 | `AuthorizeAsync(UserClaimsPrincipal, PolicyNames.AdminOnly)` (admin view mode only; renders nothing for Board and UsersAdmin) |
| `src/Sections/Humans.Gate/Controllers/GateReportController.cs` | 36 | `AuthorizeAsync(User, TicketsPolicies.Manage)` (`Index`: whether the Undo control shows) |
| `src/Sections/Humans.Google/Controllers/TeamResourcesController.cs` | 36, 265 | `AuthorizeAsync(User, team, TeamResourceManageRequirement.Instance)` (resource-based team-resource management gate) |
| `src/Sections/Humans.Google/Controllers/TeamResourcesController.cs` | 266 | `AuthorizeAsync(User, TeamsPolicies.Read)` (`SyncResource` also admits a Teams reader (Board) where the caller allows it) |
| `src/Sections/Humans.Google/ViewComponents/WorkspaceIdentityCardViewComponent.cs` | 24 | `AuthorizeAsync(UserClaimsPrincipal, PolicyNames.AdminOnly)` (shows the Re-run button) |
| `src/Sections/Humans.Governance/Controllers/GovernanceController.cs` | 137 | `AuthorizeAsync(User, PolicyNames.BoardOrAdmin)` (`MayManageLinksAsync`) |
| `src/Sections/Humans.Governance/Controllers/GovernanceController.cs` | 204 | `AuthorizeAsync(User, RoleNames.Board, PolicyNames.SystemRoleManage)` (`MayManageBoardAsync`: whoever may grant the Board role manages the board page) |
| `src/Sections/Humans.Grants/Controllers/GrantsAdminController.cs` | 36, 43 | `AuthorizeAsync(User, program, ProgramOperationRequirement.View)` (Index lists only the programs the viewer may see) and `AuthorizeAsync(User, GrantsPolicies.Manage)` (`CanAdminister`) |
| `src/Sections/Humans.Grants/Controllers/GrantsAdminController.cs` | 84, 85, 150 | `AuthorizeAsync(User, program, ProgramOperationRequirement.{Administer, Manage})` (program page flags) and `AuthorizeAsync(User, program, requirement)` (`ProgramOperationRequirement.{View, Manage, Administer}`: every per-program page and POST) |
| `src/Sections/Humans.Grants/ViewComponents/UserGrantsViewComponent.cs` | 22, 34, 39 | `AuthorizeAsync(UserClaimsPrincipal, UsersPolicies.Read)` (admin view mode only); `GrantProgramsPolicy.Name`, then `ProgramOperationRequirement.View` per program, decide which grants offer a link |
| `src/Sections/Humans.Issues/Controllers/IssuesController.cs` | 213, 297, 335 | `AuthorizeAsync(User, issue, IssuesOperationRequirement.Handle)` |
| `src/Sections/Humans.Preapprovals/Controllers/PreapprovalsAdminController.cs` | 43, 50 | `AuthorizeAsync(User, program, ProgramOperationRequirement.View)` (Index lists only the programs the viewer may see) and `AuthorizeAsync(User, FinancePolicies.Manage)` (`CanAdminister`) |
| `src/Sections/Humans.Preapprovals/Controllers/PreapprovalsAdminController.cs` | 91, 92, 167 | `AuthorizeAsync(User, program, ProgramOperationRequirement.{Administer, Manage})` (program page flags) and `AuthorizeAsync(User, program, requirement)` (`AuthorizedAsync` helper: every per-program page and POST) |
| `src/Sections/Humans.Preapprovals/Controllers/PreapprovalsController.cs` | 36 | `AuthorizeAsync(User, PreapprovalsPolicies.Manage)` (the Manage button on the member page) |
| `src/Sections/Humans.Settings/ViewComponents/SettingsTabComposition.cs` | 25 | `AuthorizeAsync(user, null, tab.Policy)` (filters the `/Settings` tabs sections contribute) |
| `src/Sections/Humans.Settings/ViewComponents/EventSettingsTabViewComponent.cs` | 22 | `AuthorizeAsync(UserClaimsPrincipal, null, PolicyNames.AdminOnly)` (Event tab editable vs read-only) |
| `src/Sections/Humans.Shifts/Controllers/ShiftAdminController.cs` | 52 | `AuthorizeAsync(User, ShiftsPolicies.Read)` (department page: Board reads every department's rotas with both manage flags off) |
| `src/Sections/Humans.Store/Controllers/StoreController.cs` | 56, 75–85, 161, 203, 236, 253, 268, 285, 288, 316, 317, 350, 415, 485 | `AuthorizeAsync(User, order/resource, OrderOperationRequirement.X)`: the order page resolves its `View`, `AddLine`, `Pay`, `Delete`, `IssueInvoice`, `RecordPayment`, `RecordFinancePayment` and `DeletePayment` flags at 75–85; `BookInvoice` and `ResendInvoice` require `RecordFinancePayment`; `RecordPayment` adds `RecordFinancePayment` when the method is a refund, bank transfer or write-off; `CheckStripeRefunds` requires both |
| `src/Sections/Humans.Store/Controllers/StoreController.cs` | 129, 146, 438, 463 | `AuthorizeAsync(User, new OrderLineContext(...) / resource, OrderOperationRequirement.{AddLine, RemoveLine})` (per-product and per-line "can I still edit" affordances on the order page, and the `AddLine` / `RemoveLine` POSTs) |
| `src/Sections/Humans.Store/Controllers/StoreController.cs` | 369, 392 | `AuthorizeAsync(User, new OrderCreateContext(...), OrderOperationRequirement.Create)` (camp order `Create`, team order `CreateTeamOrder`) |
| `src/Sections/Humans.Surveys/Controllers/SurveyAdminController.cs` | 137, 191, 197, 206, 364, 607, 644 | `AuthorizeAsync(User, detail, new SurveyOperationRequirement(SurveyOperation.X))`: `Submit`, `Edit`, `Preview`, `ViewResults`, `ExportResults` |
| `src/Sections/Humans.Tasks/Authorization/TasksAccess.cs` | 35 | `AuthorizeAsync(user, TasksPolicies.Read)` (`SeesAll`: hidden tasks visible; grants no write) |
| `src/Sections/Humans.Teams/Contracts/HumansTeamControllerBase.cs` | 29 | `AuthorizeAsync(User, TeamOwner.Of(team.Id), TeamPermissionRequirements.Manage)` (`ResolveTeamManagementAsync`) |
| `src/Sections/Humans.Teams/Contracts/HumansTeamControllerBase.cs` | 45, 47 | `AuthorizeAsync(User, TeamOwner.Of(team.Id), TeamPermissionRequirements.Manage)`, then `AuthorizeAsync(User, TeamsPolicies.Read)` (`ResolveTeamViewAsync`: Board reads the page with `CanManage` false) |
| `src/Sections/Humans.Teams/Contracts/HumansTeamControllerBase.cs` | 59 | `AuthorizeAsync(User, TeamOwner.Of(team.Id), TeamPermissionRequirements.EarlyEntry)` (`ResolveEarlyEntryManagementAsync`) |
| `src/Sections/Humans.Teams/Controllers/TeamController.cs` | 153 | `AuthorizeAsync(User, TeamOwner.Of(teamInfo.Id), TeamPermissionRequirements.EarlyEntry)` (drives the `CanManageEarlyEntry` flag on team details) |
| `src/Sections/Humans.Teams/Controllers/TeamController.cs` | 589 | `AuthorizeAsync(User, PolicyNames.AdminOnly)` (`EditTeam` POST: `IsSensitive` leave-unchanged guard for non-Admin editors) |
| `src/Sections/Humans.Teams/Controllers/TeamAdminController.cs` | 285, 387, 451 | `AuthorizeAsync(User, TeamsPolicies.Manage)` (role-management toggle: `Roles`, `EditRole`, `ToggleManagement`) |
| `src/Sections/Humans.Tickets/ViewComponents/OnsiteChipViewComponent.cs` | 24 | `AuthorizeAsync(UserClaimsPrincipal, TicketsPolicies.Read)` (onsite-chip visibility gate for a non-self viewer) |
| `src/Sections/Humans.Users/Controllers/ProfileEmailsController.cs` | 92, 109, 143, 170, 202, 227, 272, 308, 339, 357, 477, 495, 526 | `AuthorizeAsync(User, userId, UserEmailOperations.Edit)` (the email-edit endpoints) |
| `src/Sections/Humans.Users/Controllers/ProfileEmailsController.cs` | 286 | `AuthorizeAsync(User, id, UserEmailOperations.View)` (`AdminEmails`; admits Board read-only) |
| `src/Sections/Humans.Users/Controllers/ProfileViewController.cs` | 85 | `AuthorizeAsync(User, UsersPolicies.MedicalDataViewer)` (`ViewProfile`: whether the medical reveal is offered) |
| `src/Sections/Humans.Users/Controllers/ProfileViewController.cs` | 111 | `AuthorizeAsync(User, ShiftsPolicies.PrivilegedSignupApprover)` (`CanViewSentMessagesAsync`: whether a non-own-profile viewer sees the "sent messages" panel) |
| `src/Sections/Humans.Workgroups/Controllers/WorkgroupsController.cs` | 446, 449 | `AuthorizeAsync(User, workgroup, WorkgroupOperationRequirement.{Administer, Member})` (page permissions) |
| `src/Sections/Humans.Workgroups/Controllers/WorkgroupsController.cs` | 108, 516 | `AuthorizeAsync(User, workgroup, WorkgroupOperationRequirement.ManageMembership)` (`Details` `CanManageMembers` flag; `ManageMembersAsync` gates `ApproveMember`, `DeclineMember`, `AddMember`: a current coordinator of an Active group or Board/Admin, else `Forbid()`) |

---

## 7. Notes / Known Deviations

- **No `[Authorize(Roles = ...)]` attributes remain anywhere in `src/`** — every controller/action `[Authorize]` attribute now references a `PolicyNames` constant or is a bare authenticated/`[AllowAnonymous]` marker.
- **`ScannerController` uses `PolicyNames.ScannerAccess`**, not `TicketsPolicies.Read` — the `ScannerAccess` policy is a composite assertion that additionally admits the shared gate-terminal account by its well-known `SystemUserIds.GateTerminal` NameIdentifier claim so the kiosk session can scan without holding any role.
- **The Gate section (`/Gate`) splits read from write**: `GateController` reads (`Index`, `Evaluate`, `Find`) under `ScannerAccess`, but the state-changing `Decision` and `Undo` are gated by the separate `GateAdmit` policy. Scans are attributed from the authenticated principal, never the request; supervisor overrides use the shared `Gate:SupervisorPin` config value (server-verified, throttled, fail-closed); the PIN authorizes but never attributes. `GateController.Find` is a name-only ticket search, so the route-locked kiosk never exposes the broader `/api/profiles/search` surface.
- **`GateReportController` (`/Gate/Report`)** is `TicketsPolicies.Read` on the class (`Index` inherits); its `Undo` POST is `TicketsPolicies.Manage`, requires a reason, and the view shows the control only to `Manage`.
- **`SurveyController` is `[AllowAnonymous]`** — the entire public survey wizard is unauthenticated; identity flows from the invitation token, not the principal. `SurveyAdminController` (`AppAccess` plus per-survey `SurveyOperationRequirement`, `SurveysPolicies.Read` on the queue and Send page, `SurveysPolicies.Manage` on the run/approval actions) and, in the Backdoor section, `BackdoorSurveysController` (`BackdoorApiKeyAuthFilter`) are the gated surfaces.
- **`ICalFeedApiController` is `[AllowAnonymous]`** — the personal iCal feed uses a secret token in the URL for authentication; all failure modes return 404 to prevent oracle attacks.
- The Events Guide controllers and `_Layout.cshtml` Events sub-dropdowns have all migrated to `EventsPolicies.Manage`.

---

## Appendix: Role Reference

### Roles

Only `Admin` and `Board` are `RoleNames` constants in Base. Every other role is a `<Section>Roles` constant in its owning section's Contracts, declared through `ISectionRoles` and composed into Auth's `RoleCatalog`; six carry a former name (`HumanAdmin`, `CampAdmin`, `TicketAdmin`, `VolunteerCoordinator`, `EETeamAdmin`, `ConsentCoordinator`) that the `auth.role-renames` data migration retires.

| Role | Stored value |
|---|---|
| `Admin` | `"Admin"` |
| `Board` | `"Board"` |
| `ConsentAdmin` | `"ConsentAdmin"` |
| `ShiftsAdmin` | `"ShiftsAdmin"` |
| `TeamsAdmin` | `"TeamsAdmin"` |
| `CampsAdmin` | `"CampsAdmin"` |
| `TicketsAdmin` | `"TicketsAdmin"` |
| `EventsAdmin` | `"EventsAdmin"` |
| `UsersAdmin` | `"UsersAdmin"` |
| `FinanceAdmin` | `"FinanceAdmin"` |
| `StoreAdmin` | `"StoreAdmin"` |
| `CantinaAdmin` | `"CantinaAdmin"` |
| `EarlyEntryAdmin` | `"EarlyEntryAdmin"` |
| `RideshareAdmin` | `"RideshareAdmin"` |
| `GrantsAdmin` | `"GrantsAdmin"` |
| `SurveysAdmin` | `"SurveysAdmin"` |
| `RolesAdmin` | `"RolesAdmin"` |
| `TasksAdmin` | `"TasksAdmin"` |

### Role predicates → Canonical Policy Mapping

`RoleChecks` (Base) keeps the Admin/Board predicates; each section's `<Section>Roles` class carries its own.

| Method | Canonical Policy |
|---|---|
| `IsActiveMember` | `AppAccess` (same `UserState == Active` check) |
| `IsAdmin` | `AdminOnly` |
| `IsBoard` | (no standalone policy) |
| `IsAdminOrBoard` | `BoardOrAdmin` |
| `TeamsRoles.IsTeamsAdmin` | (no standalone policy — used by Store's privileged-reader check and `OrderAuthorizationHandler`) |
| `TeamsRoles.IsTeamsAdminBoardOrAdmin` | `TeamsPolicies.Read` |
| `CampsRoles.IsCampsAdmin` | `CampsPolicies.Manage` |
| `UsersRoleChecks.IsUsersAdmin` | (no standalone policy; `UsersPolicies.Read` and `Manage` list the role) |
| `FinanceRoles.IsFinanceAdmin` | `FinancePolicies.Manage` |
| `StoreRoles.CanAdministerStore` | `StorePolicies.Manage` |
| `IsVolunteerManager` | `ShiftsPolicies.ManageVolunteers` |
| `SystemRoleRules.Assignable` (Auth) | `SystemRoleOperationRequirement.Manage` (resource-based, see §6) |

### ShiftsRoles Methods → Canonical Policy Mapping

| Method | Canonical Policy |
|---|---|
| `IsPrivilegedSignupApprover` | `ShiftsPolicies.PrivilegedSignupApprover` |
| `CanManageDepartment` | `ShiftsPolicies.DepartmentRead` (role-list portion; composite extends with team-manager OR) |
