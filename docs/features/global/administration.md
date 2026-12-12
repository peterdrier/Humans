<!-- freshness:triggers
  src/Humans.Web/Controllers/AdminController.cs
  src/Sections/Humans.Users/Controllers/UsersAdminAccountMergesController.cs
  src/Sections/Humans.Users/Controllers/UsersAdminController.cs
  src/Sections/Humans.Users/Controllers/ProfileEmailsController.cs
  src/Sections/Humans.Google/Controllers/GoogleController.cs
  src/Humans.Base/Authorization/PolicyNames.cs
  src/Humans.Web/Authorization/AuthorizationPolicyExtensions.cs
  src/Humans.Web/Authorization/SystemRoleClaimsTransformation.cs
  src/Humans.Web/Views/Admin/**
  src/Sections/Humans.Governance/Views/Governance/**
  src/Humans.Base/Constants/RoleNames.cs
  src/Humans.Base/Interfaces/ISectionRoles.cs
  src/Sections/Humans.Auth/Contracts/RoleCatalog.cs
-->
<!-- freshness:flag-on-change
  Admin journeys, section-owned access policies or links to dashboard/settings contracts may have changed.
-->

# Administration

Administrators and the Board reach member support, governance and operational tools through each section's pages. `/Admin` is the shared dashboard; Board is a role, not a separate URL area. Each page and action keeps its own authorization boundary.

## User Stories

### US-9.1: View Admin Dashboard
**As an** administrator
**I want to** see an overview of system status
**So that** I can identify items needing attention

**Acceptance Criteria:**
- See current activity, per-section figures and the tools available under my permissions.
- Open a queue with pending work directly or expand More statistics for breakdowns.
- A failed read marks its figure unavailable and leaves the other figures and tools usable.

The [Problems panel](../../../src/Sections/Humans.Problems/Docs/Problems.md) appears above the summary when an authorized check finds a problem or fails. Each section owns its checks through `IProblemsFanout`.

### US-9.2: Search and View Members
**As an** administrator
**I want to** search for and view member details
**So that** I can assist with member issues

**Acceptance Criteria:**
- Search the human directory and open a member's admin detail.
- View identity, account state and section-contributed administrative panels under the page's permissions.
- Reach the owning section's application, consent, email and role tools from the relevant panels.

### US-9.3: Suspend/Unsuspend Members
**As an** administrator
**I want to** suspend or unsuspend accounts
**So that** I can enforce organizational rules

**Acceptance Criteria:**
- UsersAdmin/Admin can suspend with optional notes or unsuspend through the member's detail page.
- Users records the state change, audit and member notification.
- Board's read access does not permit these mutations.

### US-9.4: Review Applications
**As an** authorized governance operator
**I want to** review Colaborador and Asociado applications
**So that** the Board's decisions are recorded

**Acceptance Criteria:**
- Browse applications and inspect the submitted details and decision history.
- Board members cast their individual votes; authorized finalization records approval or rejection through Governance.
- Volunteer admission remains the independent name-and-consent path, without a tier application or manual approval action.

### US-9.5: Manage Teams
**As an** authorized team administrator
**I want to** create and manage teams
**So that** the organization has the right working groups

**Acceptance Criteria:**
- View teams, their rosters and pending requests.
- Use Teams' authorized creation, settings, membership and lifecycle actions.
- System teams follow their owning provisioning rules rather than behaving like ordinary user-created teams.

## Functional owners

| Surface | Canonical contract |
|---|---|
| Dashboard, sidebar, tabs and layout | [Admin Shell](../../sections/admin-shell.md) |
| Human directory, suspension, recovery and account merges | [Users](../../../src/Sections/Humans.Users/Docs/Users.md) |
| Role catalog, temporal assignments and assignment permissions | [Auth](../../../src/Sections/Humans.Auth/Docs/Auth.md) |
| Tier applications, Board voting and finalization | [Governance](../../../src/Sections/Humans.Governance/Docs/Governance.md) |
| Team settings, membership and system-team provisioning | [Teams](../../../src/Sections/Humans.Teams/Docs/Teams.md) |
| Workspace accounts, resource sync and outbox recovery | [Google](../../../src/Sections/Humans.Google/Docs/Google.md) |
| Diagnostics, logs, health and technical operations | [Debug](../../../src/Sections/Humans.Debug/Docs/Debug.md) |
| Event values and section-contributed settings tabs | [Settings](../../../src/Sections/Humans.Settings/Docs/Settings.md) |
| Audit records and administrative history | [Audit](../../../src/Sections/Humans.Audit/Docs/Audit.md) |

Use those owners for current routes and policies instead of maintaining another inventory here. Board can make its governance and workgroup decisions; its read access to operator pages does not grant their write actions. Auth owns role-assignment permissions; Board-seat assignment uses Governance's own page.

## Operating journey

Open the owning sidebar group, then its tab or record. Settings are reached through `/Settings` and its contributed tabs, with event values at `#event`; member viewers and operators receive the tabs and controls their permissions allow. Health and metrics are separate operational surfaces, rather than promises that every dashboard shows a health indicator.

Administrative mutations use their owning services and audit actions. Application logs are diagnostics, not a replacement for the association's audit trail. Runtime state and role rows are not hand-edited to bootstrap or repair an account.
