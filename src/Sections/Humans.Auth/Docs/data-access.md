# Auth — Data Access

## Auth

Folder: `src/Sections/Humans.Auth/Services/`, including `SignInLinkService`
and its two collaborators. **DbContext:** `AuthDbContext`, internal to the
section. `SystemRoleRepository` injects `IDbContextFactory<AuthDbContext>`
directly. Owns `RoleAssignments` (`auth_role_assignments`) and `SystemRolePermissions`
(`auth_role_permissions`).

`ISystemRoleService`, `ISystemRoleWrite` and the internal
`ISystemRoleManagement` all alias the same singleton.
The inner `ISystemRoleManagement` is wrapped by
`Humans.Auth.Services.CachingSystemRoleService`
(Singleton decorator inheriting `TrackedCache<Guid, HeldRoles>`).
The full `auth_role_assignments` row set is held in memory so
every active-role read (`GetActiveCountsByRoleAsync`, `GetActiveForUserAsync`,
`HasActiveRoleAsync` and its `IsUser*` shorthands, `HasAnyActiveAssignmentAsync`,
`GetActiveUserIdsInRoleAsync`, `GetUserIdsWithActiveAssignmentsAsync`) derives at any
clock instant without a query. Cached rows carry canonical role names. Invalidation is service-level:
the inner service clears the decorator's cache (`CachingSystemRoleService.Clear()`,
the concrete owner, no invalidator interface) right after each of its repository writes,
merge fold and erasure included (single writer, so no EF interceptor needed).

### SystemRolesController / SystemRolesCardViewComponent

No repository, no table. Both read `ISystemRoleService` and write only through
`ISystemRoleWrite` (whose service writes the audit entries); display names come
from `IUserService`.

### SystemRolePermissionsController

No repository, no table. Reads and writes role keys through the internal
`ISystemRoleManagement` (`GetRolePermissionsAsync`, `SetRolePermissionsAsync`, whose
service writes the audit entries); the declared permissions come from every
`ISectionPermissions` (Base), their titles through `IStringLocalizerFactory`.

### AuthDemoStory (Scoped, non-production only)

No repository. Ticks every system-wide permission onto Teams Admin through
`ISystemRoleManagement.SetRolePermissionsAsync`, and unticks only the rows it made.

### RoleKeyDefaultsHandover (static; a registered `Handover`)

No repository. Its statements insert into `auth_role_permissions`, Auth's own table, and are
run by the Backfills page's Apply button (`HandoverRunner`), never by Auth's services. After a
run it clears the role key cache through `CachingSystemRoleService.ReloadRolePermissions`.

### SystemRoleService (Scoped — wrapped by CachingSystemRoleService Singleton decorator)

Repository: `ISystemRoleRepository`.

| Table | R/W |
|-------|-----|
| RoleAssignments | R/W |
| SystemRolePermissions | R/W |

| Cache | Invalidate |
|-------|------------|
| `Auth.HeldRoles` TrackedCache (`CachingSystemRoleService`, injected concretely) | yes (wholesale `Clear()` right after each repository write) |

The handovers `auth.role-renames` and `auth.end-retired-roles` (`Data/RoleRenamesHandover.cs`, `Data/RetiredRolesHandover.cs`) write `auth_role_assignments` in SQL, outside the repository and the cache: retired, they run at start-up before the cache warms, so they have no reload.

Cross-section calls via `IUserService`, `ISystemTeamSync`,
`IAuditLogService`, `INotificationEmitter`. Implements `IUserDataContributor` for GDPR exports
and `IUserMerge` for account merges.

### CachingSystemRoleService (Singleton, `Humans.Auth.Services`)

| Cache | Type | Read | Write | Invalidate |
|-------|------|------|-------|------------|
| `TrackedCache<Guid, HeldRoles>` (`Auth.HeldRoles`, in-process, no `IMemoryCache`) | Per-user (warmed on startup) | yes | yes | yes (wholesale `Clear()`, called by the inner `SystemRoleService`) |
| `TrackedCache<byte, …SystemRolePermissionRow…>` (`Auth.SystemRolePermissions`, composed, one snapshot of every role key) | Lazy, loaded on first read | yes | no | yes (`Clear()` after every `SetRolePermissionsAsync`, whatever it returned) |

Implements `ISystemRoleManagement` (hence `ISystemRoleService`, `ISystemRoleWrite`) and
`IPermissionSource` (Base): one system-wide `Holding` per active assignment of a role that carries keys.
Resolves the keyed Scoped inner per-call via `IServiceScopeFactory`.
Surfaced on `/Debug/CacheStats`.

### SignInLinkService (Scoped)

No repository. Uses `IUserEmailService`,
`IUserService` (`GetRawUserInfoAsync` for token-bound identity checks, `GetUserInfoAsync` for display data),
`IEmailService`, the section's own `AuthEmails` builder,
`ISignInLinkRateLimiter`, `ISignInLinkUrlBuilder`. No direct `IMemoryCache` —
rate-limit/replay sentinels are owned by `ISignInLinkRateLimiter`
(same section, `Services/`) which writes `magic_link_used:{sha256(token)}`,
`magic_link_login:{userId}` and `magic_link_signup:{normalizedEmail}` into `IMemoryCache`. Both link types
redeem through the same `magic_link_used:` sentinel — login tokens on
`VerifySignInTokenAsync` (returns `bool`, never the `User`), signup tokens on `ConsumeSignupTokenAsync`, which
`ReleaseSignupToken` reverses when provisioning fails —
and their strings come from different DataProtection purposes, so they cannot
collide. Survey and unsubscribe tokens have their own providers and never
reach this limiter.

### AuthMetricsService (Singleton, hosted)

No repository. Polled gauge service: reads
`ISystemRoleManagement.GetActiveCountsByRoleAsync` per scope to feed the
`humans.system_roles_active` gauge. No cache.

### AuthEmails (Scoped, internal)

No repository. Pure builder — reads `AuthResource` (via
`IStringLocalizer<AuthResource>`), writes nothing. Returns `EmailMessage` values for `SignInLinkService` to pass to
`IEmailService.SendAsync`. Both set `EmailMessage.Urgent` so the outbox
drains a sign-in link immediately. No DB access, no cache.

### AuthEmailPreviews (Scoped)

No repository. Read-only gallery contributor (`IEmailPreviewContributor`) —
builds one sample per template via `AuthEmails` for `/Email/EmailPreview`.
No DB access, no cache.

---
