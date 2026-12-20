<!-- freshness:triggers
  src/Sections/Humans.Auth/**
  src/Sections/Humans.Auth/Contracts/**
  src/Humans.Base/Constants/RoleNames.cs
  src/Humans.Base/Interfaces/ISectionRoles.cs
  src/Sections/Humans.Auth/Contracts/RoleCatalog.cs
  src/Sections/Humans.Auth/Section.cs
  src/Sections/Humans.Auth/Authorization/SystemRoleRules.cs
  src/Sections/Humans.Auth/Section.cs
  src/Humans.Web/Controllers/AccountController.cs
  src/Humans.Web/Authorization/**
  src/Humans.Web/Program.cs
  src/Humans.Web/Services/SignInMethodCounter.cs
  src/Humans.Web/Services/GateSignInThrottle.cs
  src/Humans.Base/Extensions/MemoryCacheExtensions.cs
  src/Humans.Base/Authorization/PolicyNames.cs
  src/Humans.Base/Authorization/RoleChecks.cs
  src/Sections/**/Authorization/**/*.cs
  src/Humans.Base/Interfaces/ISectionAccessMatrix.cs
  src/Humans.Base/Models/AccessMatrixData.cs
  src/Sections/**/Section.cs
  src/Humans.Base/ViewComponents/AccessMatrixViewComponent.cs
  src/Sections/Humans.Auth/AuthResource*.resx
-->
<!-- freshness:flag-on-change
  System-role temporal invariants, sign-in-link rate-limit/replay rules, role-name constants, and the access-matrix mechanism (§"Access Matrix UI" — AccessMatrixViewComponent over the static rows sections contribute through ISectionAccessMatrix, no DB table) — review when Auth services, role constants, claims transformation, or the access-matrix component/source change. The Auth resx is here for one reason: Auth_Email_SignInLinkSignup_Body promises the recipient the link works only once, and this doc asserts the code keeps that promise — reword the copy and this doc goes stale.
-->

# Auth — Section Invariants

Vocabulary: [`CONTEXT.md`](CONTEXT.md).

System roles (temporal), sign-in-link login/signup, claims transformation.

Bulk cache warmups publish through the shared mutation guard. A refresh, deletion, eviction or clear overlapping the load discards the partial attempt and reloads the full snapshot and derived indexes before a read can treat the cache as warmed.

## Concepts

- **System Role** is a temporal assignment of a role name (e.g. `Admin`, `Board`, `TeamsAdmin`, `UsersAdmin`, `ConsentAdmin`, …) to a human, with a `ValidFrom` and optional `ValidTo`. `SystemRoleClaimsTransformation` reads active assignments on every request (from Auth's in-memory system-role cache, no per-user claims cache) and projects them into ASP.NET role claims so `[Authorize(Roles = ...)]`, `[Authorize(Policy = …)]`, and `User.IsInRole()` work. The same transformation also stamps the stored `UserState` claim — the single source of truth for access (`UserState == Active`, i.e. the user entered their legal name, grants full app access).
- **Sign-in providers are pluggable.** External providers (Google today) are registered in `Extensions/SignInProviderExtensions.cs` in the Shell, each only when its `Authentication:<Provider>:ClientId` and `ClientSecret` are set. Setting them turns a provider on; leaving them empty turns it off, and the sign-in link always works. The login page shows a button for each registered provider, and `/Profile/Me/Emails` shows a link-account card for each. A POST naming an unregistered provider returns to `/Account/Login?error=oauth` (`ExternalLogin`) or 404 (`Link`) instead of challenging. See "Adding a sign-in provider" below.
- **Sign-in link auth** is the email-based sign-in/signup flow handled by `SignInLinkService` + `AccountController`. Users enter an email address; the system sends a Data-Protection-token-protected link. Login links verify a user id; signup links carry the email address. Both token types require canonical Base64url spelling before validation: whitespace, padding and alternate trailing bits are rejected so equivalent protected bytes cannot bypass the token-text SHA-256 replay key. Both token types are single-use, consumed into the same replay-protected 15-minute cache: **login** tokens on `VerifySignInTokenAsync` (returns null on success, else the one `SignInLinkFailure`; the controller signs in by id through Users' `IUserSignInService.SignInAsync`), **signup** tokens on `ConsumeSignupTokenAsync` at the POST that redeems them. The signup GET reads the token without consuming it (form prefill, so a scanner following the link cannot burn it). This is the guarantee the shipped signup email makes in all supported cultures. Signup sends are rate-limited to 1 per 60 seconds per address; login-link sends are rate-limited to 1 per 60 seconds per user via an exclusive per-user cache reservation taken before profile lookup or email enqueue (in-memory only; the cooldown does not survive a restart, by decision 2026-10-20).
- **Access gating** — `MembershipRequiredFilter` (a global `IAsyncActionFilter`) routes authenticated users by their stored `UserState`: only `Active` reaches the app; `Bare` → `/OnboardingWidget`, `DeletePending` → `/Gdpr/Deletion`, and `Suspended`/`AdminSuspended`/`Rejected` → `/Gdpr/Status`. `Deleted`/`Merged` accounts are walled off first — only `[AllowAnonymous]` endpoints and an action marked `[AllowBeforeActiveMembership(Terminal = true)]` (Gdpr's status wall) reach them. It passes through endpoints carrying `[AllowAnonymous]` (except `Home/Index`, the public landing and the member dashboard on one route, which still routes a signed-in user by state) and the controllers and actions a non-Active recoverable user must still reach, which their own sections mark with `[AllowBeforeActiveMembership]` (`Humans.Base.Attributes`): the onboarding surface, the redirect targets, own-profile maintenance. The Shell lists none of them. Role-gated app controllers require `UserState == Active` before their role policies matter. Backdoor-API-key requests pass only because their controllers are `[AllowAnonymous]` (see `src/Sections/Humans.Backdoor/Docs/Backdoor.md`); the filter has no separate machine-principal case.

### AccountController routes

All under `/Account`. Anti-forgery on every POST.

| Verb | Action | Auth | Purpose |
|------|--------|------|---------|
| GET | `Login` | anonymous | Renders login page (a button per registered sign-in provider + sign-in-link request); Open Graph link-preview tags describe the area `returnUrl` points at (`SignInLinkPreview`) |
| POST | `ExternalLogin` | anonymous | Initiates the named provider's OAuth challenge |
| GET | `ExternalLoginCallback` | anonymous | Handles OAuth return: signs in, links to existing account by verified email, recovers a locked-out source account by re-linking to an active one, or creates a new account |
| POST | `SignInLinkRequest` | anonymous | Sends a sign-in link (login or signup) — always shows "check your email" (no enumeration) |
| GET | `SignInLinkConfirm` | anonymous | Landing page that defers token consumption to a user-clicked POST (defeats email security scanners) |
| POST | `SignInLink` | anonymous | Verifies login token, signs the user in, stamps `LastSignInAt` |
| GET | `SignInLinkSignup` | anonymous | Reads the signup token (without consuming it) and renders the complete-signup form |
| POST | `CompleteSignup` | anonymous | Redeems the signup token — consumed once, after required-name and 256-character name-length validation — then creates the `User` + `UserEmail` and signs the new user in. A duplicate submit from the now-signed-in user redirects onward; any other replay gets `SignInLinkError` |
| GET | `GateSignIn` | anonymous | Renders the gate-terminal username/password form (shared laptop at gate; see `src/Sections/Humans.Scanner/Docs/features/gate-terminal-login.md`) |
| POST | `GateSignIn` | anonymous | Checks the credential against the well-known gate account (`SystemUserIds.GateTerminal`). Failures throttle per source IP (`GateSignInThrottle`, 10/min) — never per account, so nobody can lock the gate out; the account has Identity lockout disabled. Success signs in `isPersistent: true`, stamps `LastSignInAt`, redirects to `/Gate` (the gate terminal, which forwards to the claim screen to pick who's scanning) |
| POST | `Logout` | (any) | Sign-out and redirect to `Home/Index` |
| GET | `AccessDenied` | (any) | Renders the access-denied page |

Successful provider and sign-in-link sign-ins (including sign-in-link signup) bump Shell's in-memory `SignInMethodCounter`, per provider, shown as the "Sign-in method" dial on `/Debug/ClientStats`. Nothing is stored — a restart zeroes it. Linking a provider account while signed in, the gate terminal, and dev logins are not counted.

### System-role admin routes

`SystemRolesController`, all `UsersPolicies.Read`:

| Route | Purpose |
|---|---|
| `GET /Auth/Admin/Roles` | System-wide role roster, filterable by role, active-only by default |
| `GET/POST /Auth/Admin/{id}/Roles/Add` | Assign a role to a member (`UsersPolicies.Manage`; per-role `SystemRoleManage` check on POST) |
| `POST /Auth/Admin/{id}/Roles/{roleId}/Revoke` | Revoke a system role (`UsersPolicies.Manage`; per-role `SystemRoleManage` check) |

Reached from the Roles item of the Users admin sidebar group and the System Roles card on `/Users/Admin/{id}`; both POSTs redirect back to the member's admin detail.

`SystemRolePermissionsController`, Admin only (`PolicyNames.AdminOnly`, a role check — never a permission), English (admin page):

| Route | Purpose |
|---|---|
| `GET /Auth/Admin/Roles/Permissions` | Every system role but Admin and Board, with the permission keys it carries |
| `GET /Auth/Admin/Roles/Permissions?role={name}` | One role's checklist of every declared permission (key, title, blurb, "System-wide" or the owner kinds it applies to); 404 for Admin, Board or an unknown role |
| `POST /Auth/Admin/Roles/Permissions` | Saves the ticked keys as exactly the keys the role carries, then back to the checklist; 404 for a role that carries none, or when a ticked key is one no section declares |

Reached from the "Role permissions" item beside Roles in the Users admin group, shown to Admin only.

### Adding a sign-in provider

Any provider with an ASP.NET Core authentication handler works (Facebook, Microsoft, Auth0 or Keycloak through OpenID Connect, …). Everything after the handler is provider-neutral: the callback matches the person by the provider's email claim and records the provider name and key on the email row.

1. Add the handler's NuGet package to `Humans.Web` (for example `Microsoft.AspNetCore.Authentication.OpenIdConnect`).
2. In `AddSignInProviders`, copy the Google block: read the credentials with `ReadCredentials(configuration, registry, "<Provider>")`, call the handler's `Add…` method only when they are set, and set `Events.OnRemoteFailure = ReturnToLoginOnFailureAsync`. The scheme name is what members see on the buttons, unless the handler sets a `DisplayName`.
3. Make sure the handler maps the `email` claim. To let the provider sign in to an existing account that matches by email, it must also emit `email_verified` (OpenID Connect providers do; Google needs the `MapJsonKey` line). Without it the provider can still sign up new people and sign in accounts it is already linked to.
4. Register the handler's callback URL with the provider (`https://<your-host>` plus its `CallbackPath`: `/signin-google`, `/signin-facebook`, `/signin-oidc`; give each OpenID Connect provider its own scheme name and path), and set the two settings. The login button, link-account card and `/Admin` counter pick it up with no other change.

## Data Model

### SystemRole

**Table:** `auth_role_assignments`

| Property | Type | Purpose |
|----------|------|---------|
| Id | Guid | PK |
| UserId | Guid | The assignee's user id. No FK constraint and no nav property — `users` is Users' table in another context; never `.Include()`d |
| CreatedByUserId | Guid | Who created the row (required). Same shape: bare id, no FK, no nav property |
| RoleName | string (max 256) | Role name (see constants below) |
| ValidFrom | Instant | When the role became active |
| ValidTo | Instant? | When the role was revoked (null for currently active) |
| Notes | string? (max 2000) | Free-text reason recorded at assign / end time (revoke notes are appended as `Revoked: …`); an assign or revoke whose resulting notes exceed 2000 characters is refused (`NotesTooLong`) before any write |
| CreatedAt | Instant | When the row was written |

**Constraints / indexes:** `CK_role_assignments_valid_window` (`ValidTo IS NULL OR ValidTo > ValidFrom`); indexes on `UserId`, `RoleName`, `(UserId, RoleName, ValidFrom)`, plus a partial index on `(UserId, RoleName)` filtered to `ValidTo IS NULL` for active-row lookups.

`SystemRole` has no `User` or `CreatedByUser` navigation property; display data stitches via `IUserService.GetUserInfosAsync`.

### SystemRolePermission

**Table:** `auth_role_permissions` — the permission keys a system role carries (peterdrier/Humans#3084). Everyone holding the role holds the key on every owner, and the lower verb on the same noun with it (`Manage` includes `View`); a system-wide permission can be held no other way but Admin and the permission's code-listed `AdminRoles`.

| Property | Type | Purpose |
|----------|------|---------|
| Id | Guid | PK |
| RoleName | string (max 256) | The role's name; a rename's handover rewrites these rows with the role's assignments |
| PermissionKey | string (max 256) | A declared permission key (`<Noun>.<Verb>`); a key no section declares any more grants nothing. A save refuses to add a key no section declares, so an inert string cannot go live when a key of that name ships later; one already stored stays until the role's next save drops it. Keys were renamed to `<Noun>.<Verb>` in 2026-12 with no aliases: a role that carried an old key is re-ticked by hand |

No unique index: the save writes only the difference from what the role already carries. No personal data: no export or erasure path.

### Roles (the catalog)

`RoleNames` (Base) holds only the two system-wide roles, `Admin` and `Board`. Every other role is declared by its owning section through `ISectionRoles` — a `RoleDefinition` with name (`<Section><Role>`), title, blurb, icon and `OpensAdminShell` — and lives as a `<Section>Roles` constant in that section's Contracts. Auth composes them into the singleton `RoleCatalog` (`Contracts/RoleCatalog.cs`) at startup, which throws on a duplicate name or a duplicate title; Auth declares `Admin` and `Board` itself (`Section.cs`). The Staff page shows each blurb from SharedResource (`About_Staff_Blurb_<Name>`, all cultures). The catalog feeds the system-role UI, the Staff page, the authorization pill, the dev personas, the Guide's heading parentheticals (by title) and the Shell's `AnyAdminRole` policy (every role with `OpensAdminShell`). The pill reads each page's policy as registered: a role check shows its role titles, and a requirement that is not a role check implements `IDescribedRequirement` (Base) to say who it admits; `AuthorizationPillFilterTests` fails on a policy it can't read.

**Renaming a role.** Rows are read under the name they are stored under: a row whose name the catalog does not list grants nothing. A rename therefore ships, in the same PR, an Auth `Handover` (`ISectionHandovers`) that rewrites the old name to the new one in `auth_role_assignments` and `auth_role_permissions`, already marked `Retired`. Start-up runs a retired handover before the app serves (`DatabaseMigrationHostedService.StartingAsync`), so no deployment serves with the old name stored.

**Retired names.** A role no section declares any more (FeedbackAdmin; ShiftsNoInfo and NoInfoAdmin, retired 2026-11-26) grants nothing; its ended rows stay as history.

**Handovers** (`Data/`, retired: start-up runs each on any deployment where it finds rows, with one audit entry per row, actor the handover key):

- `auth.role-renames` (`RoleRenamesHandover`) rewrites every row, active or ended, stored under HumanAdmin, CampAdmin, TicketAdmin, VolunteerCoordinator, EETeamAdmin or ConsentCoordinator to the current name, one `SystemRoleRenamed` entry per row.
- `auth.end-retired-roles` (`RetiredRolesHandover`) ends every active row stored under FeedbackAdmin, NoInfoAdmin or ShiftsNoInfo, one `RoleRevoked` entry per row.

Both lists are frozen in the SQL. A name in either list is never reused for a role: start-up would rewrite or end its rows.

`SystemRoleRules` (`Authorization/SystemRoleRules.cs`) decides who may assign or revoke which role: Admin any role; UsersAdmin any role but `Admin`; nobody else, Board included. `SystemRoleAuthorizationHandler` and the add-role form's role list both read it. The add-role form leaves out `Board`, the role lists show no End button for it, and both POSTs refuse it: Board seats are added and ended on `/Governance/Board`, which drops the seat's office and asks Google to sync the Board's group and files, which authorizes through the same `SystemRoleManage` check and writes through `ISystemRoleWrite`, and `AssignRoleAsync` refuses a name the catalog does not list (`UnknownRole`).

### Authorization-policy layout

- **Phase 1 — coarse policies** (`Humans.Base/Authorization/PolicyNames.cs` + `AuthorizationPolicyExtensions.AddHumansAuthorizationPolicies`): **complete.** Controllers use `[Authorize(Policy = PolicyNames.X)]` and views use the `authorize-policy` TagHelper. `RoleGroups` is gone; role lists derive from the `RoleCatalog`.
- **Phase 2 — resource-based authorization (first vertical slices):** shipped. `AuthorizationPolicyExtensions.AddHumansAuthorizationPolicies` (`src/Humans.Web/Authorization/AuthorizationPolicyExtensions.cs`) registers the shared platform policies only (`AdminOnly`, `AnyAdminRole`, `BoardOnly`, `BoardOrAdmin`, `AppAccess`, `SystemRoleManage`) and then picks up each section's `ISectionPolicies`. The authorization `FallbackPolicy` requires a signed-in user, so every endpoint without its own `[Authorize]`/`[AllowAnonymous]` (health checks, hubs, minimal APIs) is authenticated by default; public surfaces opt out explicitly. Every handler registers from inside its own section. Camps: `CampAuthorizationHandler` (resource: `Camp`) and `CampComplianceAccessHandler` (policy `CampsPolicies.Compliance`: succeeds for CampsAdmin/Admin, or any team/sub-team coordinator via the cached `IShiftManagement.GetCoordinatorTeamIdsAsync` lookup — gates the read-only Barrios role-staffing compliance matrix, broader than the CampsAdmin-only `CampsPolicies.Manage` management surface). Users: `UserEmailAuthorizationHandler` (resource: `UserEmail`). Shifts: `IsAnyTeamManagerOrCoordinatorHandler`. The nav-visibility gate is the single `AppAccess` policy — a plain `RequireAssertion` (`UserState == Active`), no custom handler.

  The other section-owned resource handlers likewise register from their own `Section.cs` — they reuse `PolicyNames`/`RoleChecks` from `Humans.Base.Authorization` but are not part of Auth's registration surface: Teams' `TeamPermissionRequirements` (`src/Sections/Humans.Teams/Authorization/`; no handler of its own — Permissions' `PermissionHandler` checks them on the team's `Owner`: `Teams.Manage` admits TeamsAdmin on any team, `EarlyEntry.Manage` admits TeamsAdmin and `EarlyEntryAdmin` on any team, and the coordinator of the team or a department above it holds both; Board alone grants neither and reads team admin pages through Teams' Read policy), `SystemRoleAuthorizationHandler` (resource: target role-name string; `src/Sections/Humans.Auth/Authorization/`), `AgentRateLimitHandler` (+ its section-internal `AgentRateLimitRequirement`; `src/Sections/Humans.Agent/Authorization/`), `BudgetAuthorizationHandler` (resource: `BudgetCategory`/department-scoped budget edits; `src/Sections/Humans.Budget/Authorization/`), `IssuesAuthorizationHandler` (resource: `Issue`; `src/Sections/Humans.Issues/Authorization/`), `ContainerAuthorizationHandler` (resource: `ContainerAuthorizationTarget`; `src/Sections/Humans.Containers/Authorization/`), `PreapprovalsPolicyHandler` / `ProgramAuthorizationHandler` (`src/Sections/Humans.Preapprovals/Authorization/`), `CityPlanningMapAdminHandler` (`src/Sections/Humans.CityPlanning/Authorization/`), `ExpenseReportAuthorizationHandler` (resource: `ExpenseReportDto`; gates View/Edit/Submit/Withdraw/Endorse/CoordinatorReject/Approve/FinanceReject/RequeueHoldedPush; `src/Sections/Humans.Expenses/Authorization/`), and `OrderAuthorizationHandler` (resource: `OrderDto` / `OrderCreateContext` / `OrderLineContext`; also gates line edits past a product's `OrderableUntil` deadline for non-admin paths; `src/Sections/Humans.Store/Authorization/`).
- **Phase 3 — broad service-layer authorization enforcement:** **not pursued.** Per `docs/architecture/design-rules.md`, *Authorization*, services are auth-free by default; controllers call `IAuthorizationService.AuthorizeAsync` and do not pass `isPrivileged` booleans. Superseded by the caller-context plan: services now read their caller and check its roles through `ISystemRoleService` (`design-rules.md`, *Authorization*).

## Actors & Roles

| Actor | Capabilities |
|-------|--------------|
| Anyone with a valid email | Request a sign-in-link login or signup |
| Admin, UsersAdmin | Assign / revoke system roles: Admin any role, UsersAdmin any role but Admin; Board seats through `/Governance/Board`. Board sees the roster and assigns nothing. |
| Admin | Ticks permission keys onto system roles other than Admin and Board (`/Auth/Admin/Roles/Permissions`). |

## Invariants

- System-role assignment checks the exact requested account through `GetRawUserInfoAsync` after role/name validation and before overlap checks or writes. Missing and tombstoned targets return `UserUnavailable` with a Warning, without an assignment, audit or notice. Archived IDs are refused rather than retargeted to a survivor; the admin POST returns 404 for that refusal.

- Invalid, expired or replayed sign-in-link tokens and throttled login/signup sends log at Warning without exception stacks, making these expected refusals visible in the production log viewer. Successful sends retain their informational logs. Request-cancelled sign-in-link signup also logs Warning without a stack after releasing the token reservation, then propagates cancellation.

- System-role paging computes offsets without integer overflow; extreme pages cannot wrap into earlier assignments.

- Admin and Board carry no permission keys as data (`SystemRoleRules.CarriesPermissionKeys`): Admin holds every permission and Board what each permission lists, both in code. Every other role carries nothing until Admin ticks a key onto it. The one copy into this table is the operator-run handover `auth.role-keys-from-code-defaults` (see Triggers), which exists to retire the code list.
- Auth is a permission source: for each active assignment of a role carrying keys it reports one system-wide holding (no owner) with those keys, sourced "System role: <name>". An ended assignment or an unticked key holds nothing from the next read.

- System roles are temporal: a new assignment is always added (never "resurrected" by clearing `ValidTo`). `RevokeAllActiveAsync(userId)` stamps `ValidTo = now` on every currently-active row in one write.
- `SystemRoleClaimsTransformation` reads only `auth_role_assignments` (not legacy `AspNetUserRoles`). It holds no claims cache: it derives the claims on every request from Auth's in-memory row cache and Users' `UserInfo` cache, so an Auth write shows on the very next request without anyone evicting anything.
- The row cache is cleared right after each repository write, so later reads never see the pre-write row set. Active-role reads are unordered; rendering consumers choose their display order.
- Sign-in-link tokens are single-use: once a token is redeemed — a login token on `VerifySignInTokenAsync`, a signup token on `ConsumeSignupTokenAsync` — it is reserved in the replay cache for the remainder of its 15-minute lifetime and cannot be used again. Signup-token reservation has no caller-cancellation parameter; a started reservation completes. Replay keys use a SHA-256 digest of the complete token rather than a truncated prefix. Distinct tokens sharing a prefix have independent reservations, and releasing a failed signup’s token leaves the other reservation held. Survey and unsubscribe links use their own token providers and do not redeem through here — they stay reusable by design.
- Missing sign-in-link tokens are invalid input: the token reader returns no payload rather than letting Data Protection's null-argument failure escape the login POST.
- Existing-account login emails use the resolved recipient’s preferred language, independently of the requesting browser. Signup emails retain the requesting culture; template scopes restore the caller’s culture.
- Login-link sends reserve the user’s 60-second cooldown before preparing the message, so overlapping requests to different verified aliases cannot both enqueue. Preparation/send failure releases the reservation; after a successful send it remains held for the cooldown.
- Sign-in-link signup sends are rate-limited to 1 email per 60 seconds per target inbox: Gmail dot, plus-tag and googlemail aliases share a reservation; non-Gmail plus-addresses remain distinct. Message destinations and signup-token addresses retain the entered form. The reservation is released on downstream send failure so the caller can retry.
- Verified-email resolution goes through `IUserEmailService.FindByAddressAsync` (aliased, verified only) — never through raw `DbContext.UserEmails` queries. Unverified rows are ignored (their auto-link would bypass the merge-request review gate).
- Every sign-in path signs in with `isPersistent: true`, and the Identity application cookie carries a **14-day sliding** lifetime (`ExpireTimeSpan` + `SlidingExpiration` in `Program.cs`): a visit inside the window extends it, 14 days away requires re-login. Session-scoped cookies (`isPersistent: false`) have no `Expires` and die on browser close. Cookie lifetime is **not** a revocation mechanism and doesn't need to be short: `MembershipRequiredFilter` re-checks `UserState` on every request, `SystemRoleClaimsTransformation` re-derives roles on every request from the in-memory system-role cache, and Identity's security-stamp validation invalidates server-side. DataProtection keys persist to the DB, so cookies also survive container restarts.
- Provider remote failures (missing/expired correlation cookie, user-cancelled consent, browser cookie restrictions) are handled by the shared `OnRemoteFailure` handler in `SignInProviderExtensions.cs` that logs at Warning and redirects to `/Account/Login?error=` `cancelled` (access denied), `cookie-missing` (correlation failure) or `sign-in-failed`; the unhandled `CorrelationException` would otherwise propagate as a 500. The login view reads `Request.Query["error"]` and renders a localized dismissible alert.
- Provider account-setup failures return to Login with the localized `Login_SetupFailed` validation message.

## Negative Access Rules

- Sign-in links are sent silently when the email is unknown or rate-limited — no account enumeration. The caller always sees the same "check your email" UI.
- Sign-in-link warnings say which failure happened: an unreadable token (malformed, tampered, retired key), an expired one (with how long ago), a userId mismatch, or one already used. A rate-limited send logs how many requests the cooldown has refused so far and whether the address belongs to an account (login path: the user; signup path: an unverified address's owner, or none). Addresses stay masked by the log redactor.
- `SystemRoleService.AssignRoleAsync` **cannot** create a new assignment when an overlapping active one already exists for the same (user, role), nor one for a role the catalog does not list.
- `RevokeRoleAsync` **cannot** revoke a system role that is already revoked or not yet active.
- Only Admin edits role keys: `/Auth/Admin/Roles/Permissions` is `AdminOnly` (a role check), and UsersAdmin and Board **cannot** reach it. It is never a permission, so no tick can grant the right to tick.
- A save **cannot** add a permission key no section declares (`SystemRoleService.SetRolePermissionsAsync` refuses the whole save).
- The roster is `UsersPolicies.Read`-gated; `AddRole` and `RevokeRole` are `UsersPolicies.Manage`-gated (Board **cannot** reach them: 403, and the Add/Revoke buttons are hidden from it), and each assign/revoke additionally passes the per-role `SystemRoleManage` check: a UsersAdmin actor **cannot** assign or revoke `Admin` (assign answers 403, revoke answers 404 and writes nothing).

## Triggers

- **On the `auth.role-keys-from-code-defaults` handover** (`Data/RoleKeyDefaultsHandover.cs`, on `/Debug/Backfills`): each system role gets, as a stored key, every permission it holds today through that permission's code-listed `AdminRoles`, written out in the handover as they stood on 2026-12-19 (13 role-and-key pairs; Admin and Board excepted, both stay in code). It only adds: a role keeps every key it already carries, and a pair already stored is skipped, so a second run does nothing. Each added pair is audited as `SystemRolePermissionAdded` by the operator, then the role key cache is reloaded. It changes nobody's access while the code list still exists; it is what makes deleting `AdminRoles` safe (peterdrier/Humans#3084). Not yet `Retired`: only the button runs it.
- **On role assigned or revoked:** the row cache is cleared; an in-app `RoleAssignmentChanged`-source notification is sent to the affected human in their supported saved language, with English fallback for missing/unsupported preferences or a lookup failure. Both assignment and ending titles live in all supported cultures; the role name remains the existing identifier. Recipient-language reads and delivery finish independently of request cancellation after the role write; failures remain best effort (logged, not propagated).
- **On `RevokeAllActiveAsync(userId)`:** every currently-active row for the user has `ValidTo` stamped to now in one batch update, then the row cache is cleared. Deletion requests enlist this write in the pending-deletion/access-revocation transaction owned by Users. (Per-row notifications are intentionally **not** dispatched on this bulk path — it's a privacy/account-deletion code path, not an admin role-management action.)
- **On role keys saved:** each key added writes `SystemRolePermissionAdded`, each removed `SystemRolePermissionRemoved` (subject type `SystemRole`, no subject id, actor the Admin), and the role-key snapshot is cleared. Saving the same set writes nothing.
- **On sign-in-link login email sent:** nothing is written. The per-user `ISignInLinkRateLimiter.ReserveUserSendAsync` reservation was taken before preparation and is the whole cooldown; only preparation/send failures release it. Signup-link sends use their separate per-address reservation (also released on send failure).
- **On a sign-in-link token redeemed:** the token is reserved in the replay cache for the remainder of its 15-minute lifetime via `ISignInLinkRateLimiter.TryConsumeTokenAsync` so it cannot be redeemed twice. `AccountController.SignInLink` stamps `User.LastSignInAt` after the verified sign-in. On the signup path the reservation is taken in `CompleteSignup` *after* field validation, so a re-rendered form does not burn the link; a replay that follows finds the reservation held and gets `SignInLinkError`, unless the caller is the user the first POST created and signed in, who is redirected onward. If provisioning fails, throws, or the request is cancelled, the reservation is released (`ReleaseSignupToken`) so the link survives to be retried; cancellation propagates without being logged as a provisioning error. `SignInLinkError` names its one cause (unreadable, expired, already used, account not found, signup failed): `ISignInLinkUrlBuilder` reports which check an unreadable token failed, and the expiry is checked apart from the signature, so an expired link is never reported as tampered. The reservation itself is exclusive under concurrent requests: `IMemoryCache` has no atomic add, so `MemoryCacheExtensions.TryReserveAsync` takes the read and the write under one lock.
- **On account merge:** `AccountMergeService.MergeAsync` (Users section) calls every registered `IUserMerge`, including `SystemRoleService.ReassignAsync(archivedId, survivorId, …)`, which re-FKs `auth_role_assignments` rows from the archived user to the survivor and then clears the row cache itself (also when the re-FK throws); the orchestrator no longer evicts Auth's caches. AspNetUserLogins re-FK is Users' own merge step (`UserRepository.ReassignLoginsToUserAsync`).

## Cross-Section Dependencies

- **Audit actions:** declared on `AuthAuditActions` (`src/Sections/Humans.Auth/AuthAuditActions.cs`), one `AuditActionDefinition` each, written through `IAuditLogService`: `RoleAssigned`, `RoleRevoked` (rows written before the rename keep the retired `RoleEnded` name, still declared so they render), `SystemRoleRenamed` (written by the `auth.role-renames` handover), `SystemRolePermissionAdded`, `SystemRolePermissionRemoved`.
- **Permissions (Base contracts):** Auth implements `IPermissionSource` on `CachingSystemRoleService` and reads every `ISectionPermissions` for the role keys page; it references no Permissions project (Permissions references Auth). It never injects `IPermissionService` or `IAuthorizationService` into the source.
- **Users/Identity:** `IUserService.GetUserInfosAsync` — assignee emails for roster summaries; `GetUserInfoAsync` — revocation names and notification languages, stitched in memory (design-rules.md, *No cross-domain joins*). `IUserEmailService.FindByAddressAsync` — verified email → owning user for sign-in-link login.
- **Email:** Auth owns its two sign-in templates — `AuthEmails` (internal) builds each `EmailMessage` from Auth's own `Auth_Email_*` keys in `AuthResource`, rendered in the recipient's culture via `CultureScope`; `AuthEmailPreviews` (`IEmailPreviewContributor`, registered in `Section.Register`) lists both at `/Email/EmailPreview`. Both set `EmailMessage.Urgent` (template names `magic_link_login`, `magic_link_signup` unchanged) so the outbox drains a sign-in link immediately. Email supplies transport only — `IEmailService.SendAsync` (`memory/architecture/email-templates-live-in-sender.md`, peterdrier/Humans#1651).
- **Governance:** Tier applications and board voting flows are a separate concern. Governance concerns association-level affairs; Auth concerns who-has-what-role within the running system. `auth_role_assignments` is owned by Auth, not Governance.
- **Notifications:** `Humans.Notifications.Contracts.INotificationEmitter` — best-effort in-app notifications on role changes. Its sources are declared in `AuthNotificationSources` (`src/Sections/Humans.Auth/AuthNotificationSources.cs`), one `NotificationSourceDefinition` each: `RoleAssignmentChanged` (informational, to the user: role assigned or ended).
- **Users (account merge):** `SystemRoleService` implements `IUserMerge`; Users' `AccountMergeService` calls `ReassignAsync` to re-FK `auth_role_assignments` from the archived user to the survivor during the merge fold.

## Access Matrix UI (per-section)

Each section's landing page exposes an info-icon button (`AccessMatrixViewComponent`, invoked as `<vc:access-matrix section="…" />`) that opens a modal showing which roles can do what in that section. Each matrix is contributed by the section that owns the page, through the `ISectionAccessMatrix` seam (`src/Humans.Base/Interfaces/`) implemented by that section's `Section` class and discovered from DI; Base keeps the seam and the row shape (`AccessMatrixData`) and none of the rows. Still **static data, not DB-driven** — there is intentionally no `access_matrix` table.

- **Admin is excluded from every matrix.** Admin can do everything everywhere; including the column would be visual noise.
- **"Volunteer" is the baseline, not a formal role.** It means "any active member" — the absence of an elevated role, not an entry in `auth_role_assignments`.
- **Admin-only sections have no matrix.** Sections gated entirely to Admin would have no non-Admin columns to show, so they don't render the component.
- **Maintenance hazard — the matrix can drift from the code.** The rows are hand-maintained and are not derived from `[Authorize]` attributes or `PolicyNames`. When you change a policy, update that section's `ISectionAccessMatrix` in the same commit.

## Architecture

**Owning services:** `SystemRoleService`, `CachingSystemRoleService`, `AuthMetricsService`, `SignInLinkService` (all in the section)
**Owned tables:** `auth_role_assignments`, `auth_role_permissions`
**Status:** Own project — `src/Sections/Humans.Auth` + `src/Sections/Humans.Auth/Contracts`.

### What is in the section and what stayed in Shell

Auth is a **horizontal** section. `peters-hard-rules.md` forbids a horizontal from referencing a vertical *section project*; a vertical's `.Contracts` leaf is legal from anywhere. That is what decides the split:

- **In `Humans.Auth`:** the `SystemRole` entity, `AuthDbContext` + factory + configuration + `Data/Migrations/`, `SystemRoleRepository`, `SystemRoleService`, `CachingSystemRoleService`, `SystemRoleAuthorizationHandler`, and the whole sign-in-link sign-in path: `SignInLinkService`, `ISignInLinkUrlBuilder` + `SignInLinkUrlBuilder`, `ISignInLinkRateLimiter` + `SignInLinkRateLimiter`. Everything except the `Contracts/` folder is `internal`.
- **In `Humans.Auth/Contracts/`** (namespace `Humans.Auth.Contracts`, consumed throughout the Shell and other sections): `ISystemRoleService` (reads), `ISystemRoleWrite` (the writes other sections call), `SystemRoleSnapshot`, `SystemRoleSummarySnapshot`, `SystemRoleResult`, `ISignInLinkService` (Shell `AccountController` only; `VerifySignInTokenAsync` returns a nullable `SignInLinkFailure`), and the `SystemRoleOperationRequirement.Manage` marker, which Shell registers under `PolicyNames.SystemRoleManage`; Auth's own `SystemRolesController` passes that policy name to `IAuthorizationService.AuthorizeAsync`.
- **Stayed in Shell:** `AccountController` and `Views/Account/*` with their `SharedResource` keys, and `SystemRoleClaimsTransformation`. `AccountController` stays in Shell: every action it exposes writes Users'/Profiles' tables through their services and none writes `auth_role_assignments`. The system-role admin pages are the section's other half: `SystemRolesController` (`/Auth/Admin/Roles`, `/Auth/Admin/{id}/Roles/Add`, `/Auth/Admin/{id}/Roles/{roleId}/Revoke`), its `Views/SystemRoles/*`, and the System Roles card on the admin human-detail page, contributed to the `AdminDetail` user-part slot by `SystemRolesCardViewComponent` (`IUserPart`; Weight 50). `ISectionAdminNav` adds the "Roles" item to the Users admin group. The project is a Razor SDK project for those views; the controller, models and view component are `internal`/section-local. The assign/revoke audit entries are written by `SystemRoleService`, unchanged.

The section's outbound reference set is `Humans.Notifications` (personal delivery), `Humans.Teams.Contracts` (`TeamsRoles`), `Humans.Users.Contracts` (display stitching, `IUserService`, `IUserEmailService`) and `Humans.Email` (the sign-in-link send through its contracts), each with a reason recorded beside it in `Humans.Auth.csproj`.

- `SystemRoleService` lives in `Humans.Auth/Services/` and depends on Base abstractions, horizontal sections' contracts and the Users/Teams `.Contracts` leaves (`IUserService`, `TeamsRoles`). It never imports `Microsoft.EntityFrameworkCore`.
- `ISystemRoleRepository` (impl `Humans.Auth/Data/SystemRoleRepository.cs`) owns the SQL surface for `auth_role_assignments`, reading/writing through `IDbContextFactory<AuthDbContext>` so the repository is registered Singleton while `AuthDbContext` itself stays Scoped. `auth_role_assignments` lives in its own `AuthDbContext` (own `__EFMigrationsHistory_Auth` table). Same database and connection; the split is code-side only.
- **Section-only role reads.** `HeldRoles` and `SystemRoleDetailSnapshot` stay internal under `Services/`. `GetByIdAsync` belongs to existing internal `ISystemRoleManagement`; the admin controller reuses that injected interface for its preflight read. Public role reads and management still resolve the same singleton decorator. Cache identity, snapshot fields, active-at boundaries, per-role authorization and mutation/audit behavior are unchanged.
- **Caching decorator.** `CachingSystemRoleService` (Singleton, `TrackedCache<Guid, HeldRoles>`) wraps the keyed Scoped inner `ISystemRoleManagement` (internal, `: ISystemRoleService, ISystemRoleWrite`; the singleton backs all three faces) and resolves it per call through `IServiceScopeFactory` — the decorator wraps the service interface, never the repository. It holds each person's active roles under their user id, so "has role X" and a user's roles are one lookup; ended and future rows are not held. The load notes the next date a held role ends or a future one starts, and a read past that date reloads, so roles still start and end on their dates with no write; invalidation is wholesale. The inner service still calls `Clear()` immediately after acknowledged writes, before Board-team synchronization reads roles. The decorator additionally evicts after assign, end and bulk-revoke calls succeed or throw, including cancellation and lost save acknowledgements; the next claims/count read reloads persisted rows. Explicit assignment/ending refusals and zero-row revocations preserve the warmed snapshot. Merge and erasure still reach the protected inner directly and retain their existing eviction paths; no fan-out registrations change. Warm-up runs from a hosted service at startup. See `Docs/health.md` §3 for the warm path's known cost.
- **Permission source.** The same singleton keeps every role's permission keys as a second, lazy snapshot (`Auth.SystemRolePermissions`, cleared after each save) and is Auth's `IPermissionSource`. Its `Version` moves with either snapshot, and once a role has started or ended on its date.
- **Demo story.** `AuthDemoStory` (non-production only) ticks every system-wide permission onto Teams Admin through the real save, so the role keys page and `/Permissions/Admin` show a role holding keys as data. A key an admin had already ticked is left alone; retiring unticks only the rows the demo made.
- **Section boundary shape** — only `AuthEmails` localizes (`IStringLocalizer<AuthResource>`); no `DbContext`/store in `Services/`, public surface confined to the `Contracts/` folder. `SignInLinkService` takes no `EmailSettings`/`IDataProtectionProvider` parameter and no repository parameter (URL construction sits behind `ISignInLinkUrlBuilder`). These are documentation, not pinned tests — a test asserting a type lacks a constructor parameter is forbidden by [`no-tests-for-absences`](../../../../memory/architecture/no-tests-for-absences.md).
- **No cross-domain navs:** `SystemRole` has no `User` or `CreatedByUser` nav property. The repository does not `.Include()` them; the service stitches display data in memory from `IUserService.GetUserInfosAsync` (§6b).
- `SignInLinkService` owns no tables and writes no other section's; account lookups go through `IUserService`. Token verification checks the exact requested identity with `GetRawUserInfoAsync`, never redirecting a merged ID to its survivor, and propagates cancellation; login links bind to the verified email row's owner ID, and display data resolves through `GetUserInfoAsync`. Verified-email lookup goes through `IUserEmailService.FindByAddressAsync`. Data-Protection token generation/validation and URL construction sit behind `ISignInLinkUrlBuilder`; replay-protection and both rate-limit cooldowns sit behind `ISignInLinkRateLimiter`. That arrangement keeps `SignInLinkService` free of any `DbContext`, `EmailSettings`, `IDataProtectionProvider`, and `IMemoryCache`.

### Touch-and-clean guidance

- Do **not** reintroduce `.Include(ra => ra.User | ra.CreatedByUser)` anywhere. New read paths go through `ISystemRoleRepository` (or extend the repository with a new narrowly-shaped query) and stitch display data in `SystemRoleService` via `IUserService`.
- Do **not** inject a `DbContext` into `SystemRoleService` or `SignInLinkService`; `AuthDbContext` is internal and only the repository takes it.
- Do **not** inject `IMemoryCache` into `SignInLinkService`. Use `ISignInLinkRateLimiter` (or add a new cross-cutting abstraction) for cache-backed state.
- Do **not** add a sign-in call with `isPersistent: false`. There are zero left in `src/`; `SecurityHeaderTests` pins the resulting cookie policy.
- Nothing outside the section reads `auth_role_assignments` directly: `AuthDbContext` is `internal` to `Humans.Auth`, so the compiler enforces it. Cross-section reads go through `ISystemRoleService` in `Contracts/`. `ISystemRoleWrite` carries the role mutations and cache invalidation other sections call; the internal `ISystemRoleManagement : ISystemRoleService, ISystemRoleWrite` adds the owner-only reads. `ISystemRoleWrite.RevokeRoleAsync` revokes one system role whatever its role; its one outside caller, Governance's `GovernanceBoardSeats`, checks the row is a Board seat first. All three registrations resolve the same singleton caching decorator.
