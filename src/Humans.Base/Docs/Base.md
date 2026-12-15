<!-- freshness:triggers
  src/Humans.Base/**
  src/Directory.Build.props
  src/Sections/Humans.Audit/Services/AuditLogService.cs
  src/Sections/Humans.Gdpr/Services/GdprService.cs
  src/Sections/Humans.Users/Data/CachingUserService.cs
  src/Sections/Humans.Users/Data/UsersDbContext.cs
  src/Sections/Humans.Permissions/Section.cs
  src/Sections/Humans.Permissions/Services/PermissionService.cs
  src/Humans.Web/Authorization/MembershipRequiredFilter.cs
  src/Humans.Web/Authorization/SystemRoleClaimsTransformation.cs
  src/Humans.Web/Extensions/PersistenceServiceCollectionExtensions.cs
  src/Humans.Web/Views/Shared/_Layout.cshtml
  src/Humans.Web/Views/Shared/_AdminLayout.cshtml
  src/Humans.Web/wwwroot/js/site.js
  tests/Humans.Base.Tests/**
  tests/Humans.Web.Tests/Architecture/**
-->
<!-- freshness:flag-on-change
  Base dependencies, section contracts, Users snapshot and membership boundaries, cache and persistence guarantees, and shared Razor contracts.
-->

# Humans.Base

Base is the bottom of the application dependency graph and the only project every section may reference. It owns shared contracts and mechanisms. Sections own business rules and tables. The Shell assembles their contributions. See the [design rules](../../../docs/architecture/design-rules.md) and [Shell](../../Humans.Web/Docs/Shell.md).

## Dependencies and assembly

Base has no application project references. The compiler loads `Humans.Analyzers` through an analyzer-only reference. Base may use NuGet packages and shared frameworks it needs. Its `Microsoft.AspNetCore.App` framework reference flows transitively to consumers, including Contracts projects with a reference path to Base. See the [shared build properties](../../Directory.Build.props).

Most types use `Humans.Base` namespaces. The Audit, GDPR, Issues, Permissions and Users contracts use their section's `Humans.<Section>.Contracts` namespace and compile into the `Humans.Base` assembly. Razor binds tag helpers by assembly name using `@addTagHelper *, Humans.Base`. The Razor SDK compiles the shared MVC views. Moving Base's `Views/Shared/_ViewImports.cshtml` to `Views/` would collide with the Shell's generated root imports type because the Shell can see Base internals.

## Section contracts

- `Interfaces/` and `Attributes/` define architecture roles, section registration and contribution points. The Shell owns discovery and composition. `Demo/` gives sections the shared demo registration contract. See the [Shell contribution contracts](../../Humans.Web/Docs/Shell.md#seam-catalog).
- `Permissions/` lets sections declare permissions, provide owner kinds and holdings, and check the current caller through `IPermissionService`. `PermissionRequirement` connects checks to ASP.NET authorization. The Permissions section evaluates grants. See [Permissions](../../Sections/Humans.Permissions/Docs/Permissions.md).
- `IAuditLogService` is the audit append contract. Audit owns reads. `IUserDataContributor` lets sections contribute their own data for export and erasure. `IIssueQueueOwner` lets sections declare ownership of an issue queue.

## Current caller and Users snapshots

`CurrentUserContext` reads the authenticated request's identity. Entering a named system scope hides the HTTP identity in that async flow and disposal restores the previous scope. `RequireUserId` throws `AccessDeniedException` when no person is available.

The MVC and API base controllers are authenticated by default. `GetCurrentUserId` reads the GUID from the principal's name-identifier claim and returns null for a missing or invalid claim. An action that needs the account record uses the Users read contract.

Users owns the tables, EF mapping and cache for `User` and `UserEmail`, whose entities and cross-section read contracts are declared in Base. `IUserService.GetUserInfoAsync` returns the living survivor for a merged ID and null for a missing or erased account. `GetRawUserInfoAsync` exposes the original row, including its tombstone. The batch read resolves merged IDs and retains erased rows for display. `User.Email` and `UserInfo.Email` prefer a verified primary address, keep the first tie in each getter's input order and fall back to the legacy Identity column when no verified row supplies an address. See [Users](../../Sections/Humans.Users/Docs/Users.md).

The Shell stamps the stored state from the raw Users snapshot, so a merged account keeps its own state. `MembershipRequiredFilter` routes authenticated requests using that claim. Ordinary member actions require Active state. The filter handles public and pre-membership exceptions and sends deleted or merged accounts to the status page unless the route is public or explicitly allows terminal accounts.

## Caching and persistence

- `CacheKeys.Metadata` classifies current cache prefixes for diagnostics; retired prefixes are removed without renumbering `CacheKeyType` values.
- `TrackedCache` wraps service reads with section-owned loaders. An ordinary per-key miss forwards cancellation to the loader. A completed load may publish after cancellation if its mutation generation still matches.
- Full warmups use the supplied publisher so overlapping mutations discard partial rows and retry under the same warmup lock. Cancellation, including after the loader returns, and loader failures discard the attempt and leave the cache cold. Startup failures warn and allow boot to continue. Host cancellation propagates.
- `DeleteKey` preserves a warm snapshot after confirmed deletion. `Invalidate` marks a startup-warmed cache cold when it removes a present key. A missing key leaves its warmth unchanged. A failed, cancelled or superseded replacement evicts its key and marks startup-warmed caches cold even if the key was never cached. Detached committed-write refreshes use no caller cancellation.
- `MemoryCacheExtensions.TryReserveAsync` gives one caller an exclusive reservation for a token or cooldown until expiry.
- `AddSectionDbContext` registers a scoped context and singleton factory sharing singleton options. One configuration callback supplies query monitoring, registered interceptors exactly once, and development diagnostics for both resolution paths. Design-time and runtime configuration derive the migrations history table from the context name. The migration runner records a baseline without running it only when the history is empty and the section's sentinel table exists. The Shell wires startup migration and database diagnostics.

`ApiClientBase` supplies shared vendor HTTP send and cursor paging. The client owns its error types and the page-fetch delegate owns request cancellation. The Guide and community FAQ content sources share a GitHub Markdown reader for file, folder and tree reads. Each source owns its repository settings and access constraints.

## Shared Razor behavior

- `Common_GalleryNoParameters` supplies the component gallery’s empty-parameter hint in all supported cultures.

Base supplies `SharedResource`, shared tag helpers, view components and partials. The section help widget localizes its common controls in Base and renders each section's own help content and access matrix. The Shell owns layouts and navigation composition.

- Shared Markdown sanitizes rendered HTML and allows inputs only as disabled task-list checkboxes.
- Table enum badges encode an optional display label while retaining enum values and registered colours. Boolean check icons resolve the shared Yes translation in the current UI culture on every render.
- A client table with a declared matching sort key exposes the existing direction through `aria-sort`. The first click reverses that order. Grouped and headerless tables omit the initial client sort state. Server tables use `.ServerMode(...)`. Empty tables use a localized default unless the caller supplies a custom message, which Razor encodes. Client filters preserve that empty-data message. When filters hide every data row, a distinct localized status asks the reader to change or clear them; matching rows hide the status again.
- The human-search picker keeps focus in the combobox, supports arrow keys and Enter, and ignores IME keystrokes while composing. Dismissal invalidates pending lookups. Each input rejects stale responses independently.
- Only the latest preview for each email modal can update its frame, subject or error.
- Shared dismiss controls use `Common_Close`. Both Shell layouts supply that accessible label to the toast helper.

`CultureScope` preserves both ambient cultures for blank or unknown codes and restores them on disposal for valid scopes. With a logger, an unknown code logs a warning containing the rejected code and fallback. `SlugHelper.GenerateSlug` lowercases invariantly and replaces each run outside ASCII letters and digits with a single hyphen before trimming edge hyphens. Callers handle empty and reserved results.

## Tests

[Base tests](../../../tests/Humans.Base.Tests) cover the shared behavior. [Shell architecture tests](../../../tests/Humans.Web.Tests/Architecture) cover entity ownership, Razor binding, view component slots and the memory-cache baseline.
