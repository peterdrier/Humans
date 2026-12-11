# Users — Authorization

| Controller | Scope | Roles | Source |
|---|---|---|---|
| `ProfileController` (own profile), `ProfileEmailsController` (email grids), `ProfileViewController` (others' profiles, picture, popovers) — all `[Route("Profile")]` | Class | `[Authorize]` (authenticated) | — |
| `ProfileController` / `ProfileEmailsController` own-profile actions (`Index`, `Me`, `UsersMe` (`/Users/Me`), `Me/Edit`, `Me/Medical`, `SetHighContrast` (`Me/HighContrast`), `Emails`, `AddEmail`, `SetPrimary`, `SetEmailVisibility`, `DeleteEmail`, `ClearPrimary`, `Link`, `Unlink`, `UnlinkLinkedAccount`) | Action | `[Authorize]` (authenticated) | `[AllowBeforeActiveMembership]` — own-profile maintenance stays reachable before Active; `ProfileViewController` has none |
| `UserEmailConfirmationController` (`/Users/Emails/Confirm`, `/Users/Emails/Merge`) | Class | Authenticated | `[Authorize]`; `Confirm` (GET), `ConfirmAddress` (`Confirm` POST) and `Merge` carry `[AllowBeforeActiveMembership]`, and each requires the signed-in account to be the one the emailed token names |
| `ProfileViewController.Picture` | Action | `AllowAnonymous` | Override |
| `ProfileViewController.RevealMedical` (POST `{id:guid}/Medical/Reveal`) | Action | `Admin, Board` | `UsersPolicies.MedicalDataViewer` — returns the medical-conditions text as JSON and writes a `MedicalConditionsRevealed` audit entry per reveal, which is what admits Board |
| `ProfileViewController.PublicPopover` | Action | `AllowAnonymous` | Override (`[HttpGet("{id:guid}/PublicPopover")]`; 404s unless target is a coordinator on a public-page team) |
| `ProfileEmailsController.AdminAddVerifiedEmail` (`{id:guid}/Admin/Emails/AddVerified`) | Action | `Admin` | `PolicyNames.AdminOnly` |
| `ProfileEmailsController.AdminVerifyEmail` (`{id:guid}/Admin/Emails/Verify`) | Action | `Admin` | `PolicyNames.AdminOnly` |
| `UsersController` (`/Users/Birthdays`, `/Users/Map`) | Class | `[Authorize]` (authenticated) | — (no per-action overrides; no role check beyond sign-in) |
| `UsersAdminController` | Class | `UsersAdmin, Board, Admin` | `UsersPolicies.Read` (class-level — `AdminList`, `AdminDetail` inherit); `SuspendHuman`, `UnsuspendHuman`, `RejectSignup` carry `UsersPolicies.Manage` (`UsersAdmin, Admin`) |
| `ProfileEmailsController` email-action runtime guards | In-method | `authorizationService.AuthorizeAsync(User, userId, UserEmailOperations.Edit)` — every mutating `Me/Emails/*` and `{id}/Admin/Emails/*` action plus `Me/LinkedAccounts/Unlink`, except the `AdminOnly` overrides above. The `{id}/Admin/Emails` GET checks `UserEmailOperations.View`, which also admits Board; the view hides every edit control unless the viewer passes `UsersPolicies.Manage`. The Google column's `/Google/WorkspaceEmail` and `/Google/Admin/{id}/WorkspaceEmail` are Google's `WorkspaceIdentityController` (Users decomposition commit 15; see that section's authorization.md) | Resource-based (see handler below) |
| `ProfileApiController` | Class | `[Authorize]` (authenticated) | — |
| `ProfileApiController.Search` | Action | `[Authorize]` inherited (`[HttpGet("search")]`) | — (people search; admin bit never set on this endpoint) |
| `ProfileApiController.BurnerNameCount` | Action | `[Authorize]` inherited (`[HttpGet("burner-name-count")]`) | — (excludes the authenticated viewer; self-exclusion uses session identity, not a caller-supplied id) |
| `ProfileApiController.GetByUserId` | Action | `[Authorize]` inherited (`[HttpGet("by-userid/{userId:guid}")]`) | — |
| `UsersAdminController.PurgeHuman` | Action | `Admin` | `PolicyNames.AdminOnly` (override on the class-level `UsersPolicies.Read` controller) |
| `UsersAdminController.Audience` | Action | `Admin` | `PolicyNames.AdminOnly` (override on the class-level `UsersPolicies.Read` controller) |
| `UsersAdminAccountMergesController` | Class | `Admin` | `PolicyNames.AdminOnly` (account-merge surface at `/Users/Admin/AccountMerges`; `Index` and `Merge` inherit) |
| `UsersAdminErasedAddressesController` | Class | `Admin` | `PolicyNames.AdminOnly` (erased list at `/Users/Admin/ErasedAddresses`; `Index`, `Check` and `Remove` inherit) |
| `ProfileAdminController` | Class | `Admin` | `PolicyNames.AdminOnly` |

## Resource-Based Authorization Handler

| Handler | Requirement | Resource | Path |
|---|---|---|---|
| `UserEmailAuthorizationHandler` | `UserEmailOperationRequirement` (`View`: self, UsersAdmin, Admin, Board; `Edit`: self, UsersAdmin, Admin) | `Guid` (target user id) | `Authorization/UserEmailAuthorizationHandler.cs` (registered in `Section.cs`; an adapter over `UsersCaller.CanReachEmailsAsync`, so the rule lives once in the service layer) |

Email self-access compares the resolved actor's surviving id with the exact target id; it never expands credential ownership to merged-away ids. A missing actor has no self grant. Role grants do not require an actor lookup.
