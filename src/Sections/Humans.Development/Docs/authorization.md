# Development — Authorization

| Controller | Scope | Roles | Source |
|---|---|---|---|
| `DevelopmentController` | Class | Signed in | `[Authorize]` and `[AllowBeforeActiveMembership]`. All five tabs and the sample-only POST allow access before name entry. Deleted and merged accounts stay on the status wall. |
| `DevLoginController` | Class | `AllowAnonymous` | Sign-in runs before there is a principal |
| `DevSeedController` | Class | `[Authorize]` (authenticated) | — |
| `DevSeedController.Index` / `RunDemo` | Action | `Admin` | `PolicyNames.AdminOnly` |
| `DevSeedController.SeedBudget` | Action | `FinanceAdmin, Admin` | `FinancePolicies.Manage` |
| `DevSeedController.SeedCampRoles` | Action | `CampsAdmin, Admin` | `CampsPolicies.Manage` |
