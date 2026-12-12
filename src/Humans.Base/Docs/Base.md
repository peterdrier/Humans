<!-- freshness:triggers
  src/Humans.Base/**
-->
<!-- freshness:flag-on-change
  What Humans.Base holds and why. Flag when a folder, marker, attribute or shared view-layer piece is added, moved or removed.
-->

# Humans.Base — the base

`src/Humans.Base` is the bottom of the dependency graph and the only project every section may reference. The rules it enforces live in [`design-rules.md`](../../../docs/architecture/design-rules.md); this doc says what the project holds and why.

## Invariant

`User.Email` and `UserInfo.Email` directly select a verified primary-preferred row, retaining the first source row on equal flags and the legacy Identity-column fallback when no verified row supplies an address.

**No `Humans.*` project reference.** Anything every section needs lives here; a type that needs another project's types does not belong here. External dependencies are unrestricted (Peter, 2026-08-15): the base may take any NuGet package or shared framework it needs, and today carries `Microsoft.AspNetCore.App`, EF Core + Npgsql (+ NodaTime provider), NodaTime, CsvHelper, Serilog, Octokit, HtmlSanitizer, Markdig and AngleSharp. Reason about placement from the reference rule and from whether a type is genuinely cross-section, never from package count. The csproj's header comment records which arrival forced each package.

## Namespaces

Types live under `Humans.Base.<folder>`, folder-mirrored (`Humans.Base.Authorization.PolicyNames`, `Humans.Base.Extensions.DateTimeDisplayExtensions`). The section cores that moved down whole keep their section namespace: `Users/` is `Humans.Users.Contracts`, `Audit/`, `Gdpr/` and `Issues/` likewise. The assembly Razor binds by name is `Humans.Base`, which is what `@addTagHelper *, Humans.Base` names.

## What it holds

| Folder | Holds |
|---|---|
| `Interfaces/` | The role markers (`IApplicationService`, `IRepository` under `Repositories/`, `IOrchestrator`, `IFanout`, `IInvalidator`, `ISection`, `IRecurringJob`); `SectionBase`, the base of every section's `Section`; the contribution seams (`ISectionContribution` and every `ISection*` seam, `IUserPart`, `ISearchContributor`, `IRetentionPeriodContributor`, with their slot name classes `ChromeSlots` and `UserPartSlots`); `ISectionCatalog`; `IEntityNameContributor`; `IFileStorage`; `IOrgTimeZone`; the stats and metering seams the Shell implements |
| `Attributes/` | The architecture attributes the analyzers key on: `DontFixAttribute`, `SurfaceBudgetAttribute`, `ExternalWriteAttribute`, `ExpiresOnAttribute`, `ViewComponentSlotAttribute`, plus `AllowBeforeActiveMembershipAttribute` and `MarkdownContentAttribute` |
| `Caching/` | `TrackedCache<TKey, TValue>`, the primitive every section caching decorator inherits or composes, and `CacheKeys` |
| `Data/`, `Hosting/` | The per-section persistence seam: `SectionRepository<TContext>`, `AddSectionDbContext<TContext>` and `SectionDbContextRegistration`, `SectionDesignTimeDbContextFactory`, `SectionMigrationsHistory.TableFor<TContext>()`, `SectionMigrationRunner` and `DatabaseMigrationHostedService`, the query-monitoring interceptor, `PolledGaugeService` |
| `Users/` | The Users core: the `User` and `UserEmail` entities (their tables and EF mapping stay in `Humans.Users`), `UserInfo`, `IUserService`, `IUserEmailService` and the enums they name. Naming `User` or `UserEmail` outside the base and Users is HUM0039 |
| `Audit/` | The audit write face: `IAuditLogService` (`LogAsync` only), `AuditActionDefinition`, `IAuditActionContributor`, `AuditSubjectTypes`. Audit reads live in the Audit section |
| `Gdpr/` | `IUserDataContributor` and `UserDataSlice`, the GDPR contributor seam |
| `Issues/` | `IIssueQueueOwner`, a section's declaration that it owns an issue queue |
| `Demo/` | The demo-story seam: `IDemoStory`, `DemoCast`, `DemoRegistration`, `NoDemoStoryAttribute` |
| `Authorization/` | `PolicyNames` (the cross-section policies), `RoleChecks`, `IDescribedRequirement`, `Owner`; the caller context: `ICurrentUserContext` (the signed-in person, else the system caller's name), `ISystemCallerScope` (enters a named system caller for the current async flow) and `AccessDeniedException` (the Shell answers 403, MCP a protocol error) |
| `Configuration/` | `ConfigurationRegistry`, the inventory `ISectionConfiguration` contributions feed |
| `Controllers/` | `HumansControllerBase`, `ApiControllerBase` |
| `Http/` | `ApiClientBase`, the shared vendor HTTP send and cursor-paging path; page-fetch delegates own request cancellation |
| `Services/` | The GitHub content sources behind the guide and community FAQ — the one place Octokit is used. Both use the internal `GitHubMarkdownReader` for file/folder/tree reads, caller cancellation, missing-list results and truncated-tree reporting. Repository settings, tokens, product headers and the community source’s folder-only restriction stay with each source. |
| `Csv/`, `Logging/`, `Metering/`, `Threading/`, `Diagnostics/`, `Helpers/`, `Extensions/`, `Constants/`, `Enums/` | Section-agnostic utilities: the single CSV seam, Serilog enrichers and the in-memory sink, meters, display extensions, reserved ids |

## The shared view layer

The base builds with `Microsoft.NET.Sdk.Razor` + `AddRazorSupportForMvc` to host it.

- **Localization:** `SharedResource` and its satellite resx files in every supported culture. The member-facing section-help widget's tooltip, close label, tabs and feature header use it; contributed help content and access-matrix rows stay owned by their sections.
- **Tag helpers** (`TagHelpers/`): `AuthorizeView`, `EmptyState`, `MarkdownEditor`, `Nonce`, `PageHeader`, `StatusBadge`.
- **View components** (`ViewComponents/`): the section-agnostic ones — `Human`, `HumanSearch`, `TempDataAlerts`, `AccessMatrix`, `Breadcrumb` — and the composers that render section contributions: `SectionNav`, `ChromeSlot`, `ThingsToDo`, `UserParts`, `AdminSectionName` and `AdminNavComposition` (see [`Shell.md`](../../Humans.Web/Docs/Shell.md) for the seam catalog).
- **Shared partials** (`Views/Shared/`): `_Table`, `_Pager`, `_StatTile`, `_DashboardActionCard`, `_EmailComposer`, `_EmailPreviewModal`, `_MarkdownHelp`, `_TabbedMarkdownDocuments`, `_ValidationScriptsPartial`, `_VolunteerSearchScript`, `_GitHubFolderPathScript`. The chrome (`_Layout`, `_AdminLayout`, `_LoginPartial`, `_LanguageChooser`, `_AuthorizationPill`, `_VersionInfo`, `_HighContrast`) is the Shell's.
- **View models** (`Models/`): the generic table models (`Models/Tables/`), `PagerViewModel`, `PagedListViewModel`, the help and access-matrix models, the human-search picker models.

### Behavioural notes

- Shared MVC/API current-user resolution guards treat missing and tombstoned account snapshots as unavailable, returning the helper's existing NotFound, Challenge or Unauthorized result. Live merge survivors resolve to their canonical account; lookup cancellation still propagates. Tombstone refusals log Warning with the account ID.

- Memory-cache helpers cover exclusive token/cooldown reservations and camp-contact rate-limit invalidation.

- Bulk cache warmups use a coordinator-supplied row publisher guarded by the existing mutation generation. A concurrent mutation during loading, publication or finalization discards the partial attempt and retries the complete snapshot and derived indexes under the existing warmup lock. Cancellation and loader failures discard all rows published by the aborted attempt and leave the cache cold, so a later successful snapshot cannot retain rows absent from its source. Cancellation is checked again after the loader returns, including when it did not throw. Startup load failures still warn and allow the host to boot.

- Per-key cache misses forward cancellation to their loaders without an extra post-load check. A completed result may populate the cache after the caller stops waiting; mutation-generation checks still prevent stale publication. Warmups and committed-write replacement reloads keep their own token boundaries.

- Replacement cache reloads use the existing mutation generation to guard publication. Cancellation after the loader returns follows the failed-reload path: evict the affected row, mark warmed caches cold and propagate cancellation so the next read retries source. Detached committed-write refreshes remain non-cancellable. An intervening cache mutation discards the affected row and marks warmed caches cold, so a later read retries source instead of publishing an older value or deletion. Other rows remain cached.

- Shared Markdown renders only disabled checkbox inputs for task lists. Authored hidden, text, submit and image inputs are removed so content cannot introduce active form controls; checked and unchecked task lists remain visible.

- Client tables can declare their existing row order with `.Build(sortBy, sortDesc)` and a matching column `.Sort(key)`. The shared header displays the direction and exposes `aria-sort` before interaction; the first click reverses that order. This does not reorder rows on load. Unspecified, grouped and headerless tables receive no initial client-sort indicator. Server-mode state stays with `.ServerMode(...)`.

- Shared tables use a localized, neutral empty message when the caller supplies no `.Empty(...)` text. Custom messages remain encoded caller-owned text.

- Shared dismiss controls (member alerts, Markdown help, login errors, dynamically created toasts) use `Common_Close` for their accessible label; both Shell layouts supply it to the toast helper.
- The human-search picker exposes combobox/listbox semantics, keeps focus in the input and supports arrow-key navigation with Enter selection. Native caret-editing keys remain available, and IME composition never selects a result. Escape and Tab dismiss results and cancel pending lookups; selecting a result updates the same submitted identity as mouse selection.

- The human-search picker rejects stale searches: a lookup dismissed with Escape or an outside click is invalidated, timers and response versions belong to each input, and an older response never replaces a newer result.
- The email composer preview is ordered per modal: only the latest preview can replace its frame, subject or error, and separate modal instances stay independent.

- `CultureScope` leaves both ambient cultures unchanged for blank or unknown culture codes. When supplied a logger, an unknown culture emits a Warning with the rejected code and fallback, without an exception stack; valid scopes restore both prior cultures on disposal.
- `SlugHelper.GenerateSlug` lowercases invariantly, replaces each run outside ASCII letters and digits with one hyphen, and trims edge hyphens. It does not transliterate diacritics; empty results and reserved names remain caller-owned decisions.

## Tests

The architecture tests over the base and the section graph live in `tests/Humans.Web.Tests/Architecture/` (entity ownership per context, view component slot contracts, tag helper binding, the `IMemoryCache` allowlist); `TrackedCache` has its own unit tests in `tests/Humans.Base.Tests/Caching/`.
