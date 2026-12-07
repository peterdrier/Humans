<!-- freshness:triggers
  src/Humans.Base/ViewComponents/AdminNavComposition.cs
  src/Humans.Web/ViewComponents/AdminSidebarViewComponent.cs
  src/Humans.Web/ViewComponents/AdminTabsViewComponent.cs
  src/Humans.Base/ViewComponents/AdminSectionNameViewComponent.cs
  src/Humans.Base/ViewComponents/BreadcrumbViewComponent.cs
  src/Humans.Web/Views/Shared/_Layout.cshtml
  src/Humans.Web/ViewComponents/AdminSummaryViewComponent.cs
  src/Humans.Web/Services/UserActivityTracker.cs
  src/Humans.Web/Middleware/UserActivityTrackingMiddleware.cs
  src/Humans.Base/Interfaces/ISectionAdminNav.cs
  src/Sections/*/Section.cs
  src/Sections/*/Section.cs
  src/Humans.Web/Controllers/AdminController.cs
  src/Humans.Web/HangfireAuthorizationFilter.cs
  src/Humans.Web/Program.cs
  src/Humans.Web/Views/Shared/_AdminLayout.cshtml
  src/Humans.Web/Views/_ViewStart.cshtml
-->

# Admin Shell — Section Invariants

Frame-only section. Provides the shared admin top bar, sidebar, tab strip, and dashboard skeleton. Owns no tables.

## Concepts

- The **Admin Shell** is the persistent layout wrapper rendered for the admin dashboard and section admin pages: top bar, left sidebar, tab strip, and page container.
- The **Sidebar** is the left navigation panel inside the admin shell: a pinned "Dashboard" row (`AnyAdminRole` holders only, the dashboard's own gate), then one row per **group**, alphabetical. A group is named after its owning section (the section whose `src/Sections/Humans.<Section>/Docs/` covers the feature); a section contributing into another's group names that group's label. A row links to the group's first item the user can see, shows that item's icon, and carries the sum of the group's pill counts. Below 768px the rows render as one horizontally scrolling strip.
- The **Top bar** carries, after the Humans mark, the current page's **section name** and its **access pill**. The section name is the nav group the route resolves to (`AdminNavComposition.Locate`): an exact controller+action match, else the item named by `ViewData["AdminNavParent"]` (`"Action"` or `"Controller/Action"`), else the first item on the same controller; a route that resolves to no item shows its `ViewData["Title"]`. The pill lists who may open the page (`AuthorizationPillFilter`, from the action's or controller's `[Authorize]`), and is hidden below 768px. A page does not repeat the section name as its own title.
- The **Tab strip** renders at the top of the page on every page of a group: one tab per visible item of the current group, with its own pill; a subpage lights the item it resolves to. It is hidden when the group has one visible item or fewer. A section's pages are tabs, never a second in-page nav.
- There is **no breadcrumb** in the admin shell: the top bar names the section and the tabs name the page. `_AdminLayout` ignores a `Crumbs` section, which only the member layout renders (`Breadcrumb` view component, Base); a subpage that needs a link to its parent record puts it in its page header.
- The **Dashboard skeleton** is the top-level `/Admin` landing page. It renders `AdminSummaryViewComponent` (the greeting/strapline plus a tile strip merged from every section's `ISectionAdminTiles` contribution, interleaved with Shell's own presence tiles) and a `chrome-slot` for the `admin-dashboard` slot, into which sections contribute cards (`ISectionChrome`). Summary tiles supply keys, labels, value delegates, visibility policies and ordering weights.

## Data Model

This section owns no entities.

## Routing

The `/Admin` route is the shared dashboard. One rule picks the layout for every page, in the Shell's root `Views/_ViewStart.cshtml` (`AdminNavComposition.IsShellPageAsync`): a page whose endpoint is gated by a policy beyond `AppAccess` (its `[Authorize(Policy = …)]` metadata), on the dashboard or on a controller in the admin nav, gets `_AdminLayout`; every other page gets `_Layout`. A page members share (plain `[Authorize]`, `AppAccess`, or an imperative check inside the action, as on `/Shifts`, `/Issues`, `/Expenses/Review` and survey authoring) keeps the member layout, except that when the page is itself an admin nav item gated beyond `AppAccess` (`/Issues`, `/Agent/Conversations`, `/Backdoor`, `/Expenses/Review`, `/Settings`), a user who passes that item's policy gets the shell there; survey authoring's item is `AppAccess`, so it stays in the member layout for everyone. A restricted page is in the shell for whoever passed its gate (a team coordinator on `/Shifts/Dashboard`, the gate terminal on `/Scanner`). `_ViewStart` runs before the view sets `ViewData["AdminNavParent"]`, so the controller alone places a page: one whose controller has no nav item stays out of the shell. Sections declare no admin layout of their own. Exceptions, each a view that sets `Layout` itself: the full-screen City Planning maps (`/CityPlanning`, `BarrioMap`, `ContainerMap`) stay on `_Layout`, the gate kiosk uses `_GateLayout` with `/Gate/Admin` opting back into `_AdminLayout`, and print views use none. The section name and tab strip are resolved from the route by the `AdminSectionName` and `AdminTabs` view components; a page adds only `ViewData["Title"]`, plus `ViewData["AdminNavParent"]` when it is a subpage of an item other than the first on its controller.

## Actors & Roles

Sidebar groups, alphabetical: Agent, Audit, Backdoor, Barrios, Box Office, Budget, Campaigns, Cantina, City Planning, Consent, Debug, Development (env-gated to non-production), Early Entry, Email, Events, Expenses, Finance, Gate, Google, Governance, Grants, Hi.Events, Holded, Issues, Low Income, MailerLite, Permissions, Pleo, Pre-Approvals, pretix, Rideshare, Roles, Scanner, Settings, Shifts, Store, Stripe, Surveys, Tasks, Tickets, Users, Workgroups. Each section contributes its groups via `ISectionAdminNav.Groups()` (`src/Sections/*/Section.cs`); `AdminNavComposition.Compose` merges same-label groups from different sections orders items by weight and groups by label. The per-role expected rows and tabs below are pinned by `tests/e2e/tests/admin-shell.spec.ts` (`sidebarMatrix`). Every role in the table also sees Issues (`AnyAdminRole`) and Surveys (Surveys, `AppAccess`).

| Actor | Capabilities |
|-------|--------------|
| Admin | Full access — every group and every item |
| Board | Reads every section admin page: Agent (Status, History), Audit (Audit log), Backdoor (API keys), Barrios (Overview, Roles, Compliance), Box Office, Budget (Overview), Cantina (Roster), Consent (Review queue, Legal documents), Debug (every item), Early Entry, Events (Dashboard, Moderation, Categories, Venues, Export), Finance (Overview, Cash flow, Creditors, SEPA payouts, Pleo reconcile, Expense recon, Account map, Unmatched docs), Gate (Terminal, Arrivals), Google (Resource sync), Governance (Voting, Applications, Assembly Votes, General Assemblies), Grants (Programs), Hi.Events, Holded (Summary, Accounts, Purchases, API calls), Issues, Permissions, Pleo (Summary, Entries, Categories), Pre-Approvals (Programs), pretix, Rideshare (Settings & stats, Day roster), Roles, Scanner, Shifts (Dashboard, Summary by camp, Volunteer tracking, Workload, Post-event stats), Store (Catalog, Summary, Payments, Team transfers, Order years, Payment methods), Stripe (Accounts, Transactions, Payouts, Reserves), Surveys (Surveys, Approvals), Tasks, Tickets (Tickets, Onsite roster, Attendee contacts, Sales, Find an order), Users (Humans, Roles), Workgroups. Never Expenses (Review), City Planning, Campaigns, Email, Low Income, MailerLite, Settings, or an `AdminOnly` item inside a group. Writes are limited to its own decisions (Governance, Workgroups, legal documents, audited reveals); every other POST is `Manage`-gated |
| UsersAdmin | Users (Humans, Roles) |
| TicketsAdmin | Tickets (Tickets, Attendee contacts, Onsite roster, Sales, Find an order), Box Office, Hi.Events, pretix, Scanner, Gate (Terminal, Arrivals) |
| FinanceAdmin | Budget (Overview), Expenses (Review), Finance (Overview, Cash flow, Creditors, SEPA payouts, Pleo reconcile, Expense recon, Account map, Unmatched docs), Holded (Summary, Accounts, Purchases, API calls), Pleo (Summary, Entries, Categories), Pre-Approvals (Programs), Store (Catalog, Summary, Payments, Team transfers, Order years, Payment methods), Stripe (Accounts, Transactions, Payouts, Reserves) |
| StoreAdmin | Store (Catalog, Summary, Payments, Team transfers, Order years, Payment methods) |
| EventsAdmin | Events (Dashboard, Moderation, Categories, Venues, Export) |
| CantinaAdmin | Cantina (Roster) |
| RideshareAdmin | Rideshare (Settings & stats, Day roster) |
| GrantsAdmin | Grants (Programs) |
| SurveysAdmin | Surveys (Surveys, Approvals) |
| ConsentAdmin | Consent (Review queue) |
| EarlyEntryAdmin | Early Entry |
| ShiftsAdmin | Shifts (Dashboard, Summary by camp, Volunteer tracking, Workload, Post-event stats) |
| TeamsAdmin | Google (Resource sync) |
| CampsAdmin | Barrios (Overview, Roles, Compliance), City Planning (Barrio map) |
| RolesAdmin | Permissions, Roles |
| TasksAdmin | Tasks |

## Invariants

- The `Admin` top-nav link and the `/Admin` dashboard are gated by `PolicyNames.AnyAdminRole`, derived from the sections' `ISectionRoles` — every role with `OpensAdminShell` (today: Admin, Board, UsersAdmin, TeamsAdmin, CampsAdmin, TicketsAdmin, EventsAdmin, FinanceAdmin, StoreAdmin, CantinaAdmin, RideshareAdmin, GrantsAdmin, SurveysAdmin, ShiftsAdmin, ConsentAdmin, EarlyEntryAdmin, RolesAdmin, TasksAdmin). Concrete admin tools are gated on their section controllers.
- The Surveys group's "Surveys" item is gated by `PolicyNames.AppAccess` (any Active human), not a Board/Admin policy — every admin-shaped role's holder sees it once they reach the shell, not only Board. Only "Approvals" (the authoring approval queue) needs a role: `SurveysPolicies.Read` (SurveysAdmin, Board, Admin).
- Sidebar items are filtered per-item by `IAuthorizationService.AuthorizeAsync`; an item the current user cannot access does not appear in the rendered HTML.
- Sidebar groups whose entire visible-item list is empty do not render; the tab strip shows only the current group's visible items, under the same per-item gate.
- The admin shell renders only on restricted pages: a page members share renders in the member layout for everyone. On a restricted page, a user outside `AnyAdminRole` who passed its gate gets the shell without the Dashboard row.
- Dashboard tiles from active ISectionAdminTiles contributions and Shell presence tiles merge by weight then ordinal key. Each tile's policy is checked before its value is read; denied or null-valued tiles are omitted. A value-read failure is logged and that tile is skipped, while request cancellation propagates. The dashboard renders the resulting greeting/strapline and tiles plus the section-contributed admin-dashboard chrome slot, without a controller view model or direct service orchestration.
- The Hangfire dashboard at `/hangfire` admits authenticated Admin or Board outside Development; it is read-only for Board. Development explicitly disables that authorization filter and permits writes. This dashboard has its own Hangfire access gate rather than inheriting MVC sidebar authorization.
- The admin shell adds no new authorization policies; it reuses existing `PolicyNames.*` constants defined in the Auth section.
- The `body.admin-shell` CSS class scopes all admin-shell styles — no styles bleed into member-facing pages.

## Negative Access Rules

- A user with no admin-shaped role **cannot** reach the `/Admin` dashboard: `[Authorize(Policy = PolicyNames.AnyAdminRole)]` on `AdminController.Index` rejects them before the shell renders. Section admin actions are individually gated, most by their section's `Manage` policy (section admin role + Admin; Board is not in it).
- An admin-role user **cannot** see sidebar items they are not authorized for — items are individually gated, not globally shown.

## Triggers

None — this section is a pure rendering surface with no DB writes and no side effects.

## Cross-Section Dependencies

None directly — since nobodies-collective/Humans#1091, the shell names no section. Nav groups (`ISectionAdminNav`), dashboard tiles (`ISectionAdminTiles`) and dashboard cards (`ISectionChrome`, `admin-dashboard` slot) are section-contributed and merged by Shell's composition/rendering code, which reaches no section service directly. The tiles and cards are owned by (and call the service interfaces of) their contributing sections:

- **Users:** `users.total` / `users.profiles` tiles (`IUserService`); the "Preferred language" and "High contrast" cards.
- **Tickets:** `tickets.holders` tile (`ITicketService` participations for the active event year, `ISettingsService`, `IUserService`).
- **Shifts:** `shifts.coverage` tile and the "Staffing by department" card (`IShiftManagement`, section-internal).
- **Teams:** `teams.total` tile (`ITeamService`).
- **Workgroups:** `workgroups.queue` tile, `BoardOrAdmin`.
- **Audit:** `audit.total` tile (`AuditViewerService`, section-internal).
- **Email:** `email.outbox` tile (`IEmailOutboxManagement`, section-internal).
- **Store:** `store.orders` tile, gated to `StorePolicies.Read` (Store's internal `Service`).
- **Expenses:** `expenses.reports` tile, gated to `FinancePolicies.Read` (`IExpenseReportManagement`, section-internal).
- **Governance:** the "Tier applications" card (`IGovernanceManagement`, section-internal); also contributes the Voting tab pill's unvoted-application count.
- **Debug:** the "User set membership" (Venn/UpSet) card.

Shell's own contribution is the presence tiles (Online now / Active 1h / Active 24h, from `IUserActivityTracker`) in `AdminSummaryViewComponent`, plus the sign-in method card (`SignInMethodCardViewComponent`, `ShellChrome`). Every piece above lives in the section it names and reads only that section, so none of them crosses a section boundary to render. Users and Teams reach their data through their section's public read-side contract (`I<Section>Service` in `Contracts/`), which exists because something outside the section needs it; the rest resolve their own section's internal service (`IShiftManagement`, `IGovernanceManagement`, `IExpenseReportManagement`, `IEmailOutboxManagement`, Store's `Service`, `AuditViewerService`) — a section calling itself, not a violation. Either way the shell holds no repository and writes nothing.

## Architecture

**Owning services:** None — frame only.
**Owned tables:** None.
**Status:** (A) Migrated — greenfield (admin-shell-impl, 2026-04-26).

- The admin shell is implemented as a Razor layout (`Views/Shared/_AdminLayout.cshtml`) plus the `AdminSidebar`, `AdminTabs` and `AdminSectionName` view components, all composed from `AdminNavComposition`. The composition and the section name live in Base beside the other slot renderers; the sidebar and tabs stay in the Shell.
- **Decorator decision — no caching decorator.** Owns no data.
- **Cross-domain navs:** N/A — owns no entities.
- **Architecture test:** N/A — no service layer to pin. Sidebar authorization is covered by the integration tests for each section's admin pages.

## Activity metrics

- Shell's singleton UserActivityTracker keeps each authenticated user ID's last-seen instant in memory, using IClock. The middleware touches a nonempty GUID after authentication and before authorization, so authorization-denied traffic still counts. LastSignInAt is not used for this signal.
- `/Admin` renders distinct-user counts for the trailing five minutes, one hour and 24 hours on page load, without polling. A last-seen instant must be strictly newer than the window's cutoff. `humans.active_users` on the existing Humans.Metrics meter exposes the same windows through labels `5m`, `1h` and `24h` for Prometheus scraping.
- There is no activity table or persistence. Process restart clears the signal, so every window is limited by current uptime. Seven-day and 30-day windows are deliberately absent. Durable longer-term analytics would require a separately designed owner and persistence path, rather than a per-request write to User or its cached snapshot.

See the [activity-metrics journeys](../features/global/active-user-metrics.md).
