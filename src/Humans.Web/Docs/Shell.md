<!-- freshness:triggers
  src/Humans.Web/**
  src/Humans.Base/Interfaces/ISection*.cs
  src/Humans.Base/Interfaces/IUserPart.cs
  src/Humans.Base/ViewComponents/**
-->
<!-- freshness:flag-on-change
  What the Shell holds and how it composes section contributions. Flag when a seam, a composer, a hosting provider or a platform service is added, moved or removed.
-->

# Humans.Web — the Shell

`src/Humans.Web` is the host: chrome, page composition, platform context. Nothing references it. The rules it obeys live in [`design-rules.md`](../../../docs/architecture/design-rules.md) (*Section contributions to the Shell*); this doc says what the Shell holds and how each seam is composed.

## What it holds

Shared background utilities respect Bootstrap’s `bg-opacity-*` on panels, badges and avatar placeholders while retaining their theme colors at full opacity. Explicit text-color utilities take precedence on green badges so count intensities remain readable.

- **Compiled section references:** Users and Auth (the identity core) and Issues (`PrivateUploadMiddleware`'s issue-attachment check). `SectionActivation.ShellDependencies` reads them off the assembly; anything else reaches the Shell through a seam. Views sign-in-check with `User.Identity.IsAuthenticated`, never `SignInManager<User>`, which only Users injects.
- **Composition root.** `Program.cs` builds the app from the discovered sections: `AddHumansPersistence` (the per-section contexts and the migration runner), `AddHumansAuthorizationPolicies`, `AddHumansInfrastructure`, section discovery and contribution registration (`Extensions/SectionDiscoveryExtensions.cs`), `SectionCatalogBuilder` → `ISectionCatalog`, `SectionActivation` (an inactive section that Shell or a running section still consumes is logged at Error at boot and shown on `/Debug/Sections`; the app boots regardless, per [`no-startup-guards`](../../../memory/architecture/no-startup-guards.md)), recurring jobs (`RecurringJobExtensions.UseHumansRecurringJobs`). The one remaining by-name section wiring is `Extensions/Sections/AdminSectionExtensions.cs`. `AddHumansInfrastructure` also registers Base's caller context (`ICurrentUserContext`, `ISystemCallerScope`). The host-owned bindings no one section owns (`EmailSettings`, `GitHubSettings`, telemetry, the configuration inventory) live under `Extensions/Infrastructure/`; a section's own options bind in its `Section.Register` (Google's `GoogleWorkspaceOptions`, Tickets' `TicketVendorSettings`).
- **Hosting** (`Hosting/`): `SectionControllerFeatureProvider` and `SectionViewComponentFeatureProvider` (route internal section controllers and components), `DevLoginControllerExclusionProvider`, `GatedUploadsFileProvider`, `TempDataCookieValidationMiddleware`.
- **Chrome:** `_Layout`, `_AdminLayout`, `_LoginPartial`, `_LanguageChooser`, `_AuthorizationPill`, `_VersionInfo`, `_HighContrast` under `Views/Shared/`; the admin composers `AdminSidebar`, `AdminTabs`, `AdminSummary` and the `SignInMethodCard` under `ViewComponents/`; `ShellChrome` is the Shell's own `ISectionChrome` contribution, registered by name because discovery walks section assemblies only.
- **Clipboard controls:** the shared `data-copy` handler copies field values or element text. Unsupported clipboard APIs, synchronous failures and rejected writes show an error toast; the optional copied notification appears only after success. Diagnostics never contain the copied text. Member-layout errors reuse the translated `Common_Error`; the operator layout supplies plain English.
- **Browser timezone reporting:** when the session lacks a zone, automatic detection posts the browser zone without blocking the page. HTTP refusals and network failures log a warning without leaving an unhandled promise rejection. A later page load retries while the session still lacks a zone.
- **Shell frames, not sections:** `/` (Home), `/About` (plus the top-level `/Accessibility` statement), `/Account`, `/Admin/*` and the language and timezone endpoints (`Controllers/`). `/Admin/*` is a nav holder for admin-only actions whose services belong to the sections they act on; new admin pages live at `/<Section>/Admin/*` ([`no-admin-url-section`](../../../memory/architecture/no-admin-url-section.md)).
- The member dashboard model carries only its rendered identity and display name. Profile images, completion nudges and the tier badge (Governance, via `UserPartSlots.NameBadge`) are rendered by their owning components, without copied dashboard fields. A Rejected account never reaches it: `MembershipRequiredFilter` walls it at `/Gdpr/Status`, where Consent renders the reason.
- Home dashboard and About staff reads pass request cancellation directly to their user and role reads. Caller cancellation propagates; unrelated staff-load failures retain the existing empty-page fallback.
- Staff role sections carry only their rendered title, blurb, icon and holders; role keys are used to group assignments before constructing the view model.
- **Platform context:** `SystemDbContext` + its factory (`Data/`), holding the framework-owned tables no section could plausibly own (today `DataProtectionKeys`); its migrations under `Migrations/System/`. Adding a table to it is Peter's call.
- **Platform services** (`Services/`): `FileSystemFileStorage` (the one `IFileStorage`), client/HTTP/user-activity stats trackers (the user-activity tracker publishes `humans.active_users`), `TrackingMemoryCache`, the login throttles and previews, `AdminDatabaseDiagnosticsService` with its repository under `Repositories/Admin/`.
- **Cross-cutting request plumbing:** `Middleware/` (CSP nonce, client stats, private uploads, user activity, view-component tag survival), `ExceptionHandlers/`, `Filters/AuthorizationPillFilter`, `Localization/` (invariant form reading and form-value rendering), `ModelBinders/`, `Health/ConfigurationHealthCheck`, `Authorization/` (policy registration, claims transformation, the membership and name-required filters). No resource authorization handler lives here.

## Seam catalog

A section contributes to the Shell by implementing a seam on its `Section` class. The seams are the `ISectionContribution`-derived interfaces in `Humans.Base/Interfaces/`; discovery registers every implementation as a singleton against each seam it implements. The composers below are where each contribution is rendered or applied.

| Seam | Contributes | Composed by |
|---|---|---|
| `ISectionNav` | Member top-nav links (and dropdown `Children`) | `SectionNavViewComponent` (base) |
| `ISectionAdminNav` | Admin sidebar groups and items | `AdminNavComposition.Compose` (base) — merges contributions into shared groups by `AdminNavGroup.Label`; rendered by `AdminSidebarViewComponent`, `AdminTabsViewComponent` (Shell) and `AdminSectionNameViewComponent` (base) |
| `ISectionAdminTiles` | Admin dashboard summary tiles | `AdminSummaryViewComponent` (Shell); a `null` tile value renders nothing, not a zero |
| `ISectionChrome` | Layout-embedded view components | `ChromeSlotViewComponent` (base), named slots in `ChromeSlots` |
| `ISectionMemberDashboard` | Member-dashboard view components | `ChromeSlotViewComponent`, same slots |
| `ISectionThingsToDo` | Member things-to-do entries | `ThingsToDoViewComponent` (base); returning nothing is the normal case |
| `IUserPart` | View components on another section's user-facing page, into slots named in `UserPartSlots` | `UserPartsViewComponent` (base) |
| `ISectionJobs` | Job descriptors (id, type, cron, description) | The Cron section runs them; Shell only discovers the contributions |
| `ISectionHealthChecks` | Health checks | builder-time, against `IHealthChecksBuilder` in `Program.cs` |
| `ISectionConfiguration` | The appsettings keys and environment variables the section's code reads | builder-time, into `ConfigurationRegistry` via `AddConfigurationMetadata` — the inventory behind the admin Configuration page |
| `ISectionEndpoints` | Endpoint mapping (SignalR hubs, hubs routing cannot discover) | endpoint-mapping time, against `IEndpointRouteBuilder` in `Program.cs` — necessarily later than `ISection.Register` |
| `ISectionPolicies` | Authorization policy registration | `AuthorizationPolicyExtensions` → `Configure<AuthorizationOptions>` (additive; a section's own policy names live on its `<Section>Policies` contracts class, `PolicyNames` keeps the cross-section names, and a cross-section policy is registered by the section its consumers already depend on — Tickets' `ScannerAccess`/`GateAdmit`, Consent's `ReviewQueueAccess`). Every `PolicyNames` constant must resolve to a registered policy |
| `ISectionRoles` | Grantable roles (`RoleDefinition`) | Auth's `RoleCatalog` singleton — role assignment, the Staff page, Guide headings, dev personas and the `AnyAdminRole` policy |
| `ISectionAnnotations` | Per-section facts for the published catalog (guide page, agent doc key, issue queue) | `SectionCatalogBuilder` → `ISectionCatalog`, rendered at `/Debug/Sections`; unmatched annotations are logged at startup and shown there |
| `ISectionSettings` (Settings' `Contracts/`) | `/Settings` tabs (key, label, view component, policy) | Settings' own `SettingsTabComposition` — filters each tab by its `Policy`; rendered by `SettingsTabsViewComponent` |
| `ISectionAccessMatrix` | Help-widget access-matrix rows | `AccessMatrixViewComponent` (base) and the agent's preloaded corpus; entries carry an explicit `Order` |
| `ISectionHelp` | Guide/Glossary help content (Markdown in the section's `Docs/help/`, embedded) | `AccessMatrixViewComponent`'s modal and the agent's preloaded glossary corpus; entries carry an explicit `Order` |
| `ISectionDataMigrations` | Operator-run legacy → new data copies | Debug's `DataMigrationService` — `/Debug/DataMigrations` and the anonymous counts-only `/api/data-migrations` |
| `ISectionHandovers` | The same copies written as SQL, so start-up can run them on other deployments once retired | Debug's `DataMigrationService` while on the page; `DatabaseMigrationHostedService` once retired |

Section-owned seams that are not Shell composition but follow the same discovery (`ICampPart` on Camps' `.Contracts` leaf, `IIssueQueueOwner` in Base's `Issues/`, `ISearchContributor` in Base's `Interfaces/`, composed by Search's `SearchService`) are documented by their owning sections.

## Composition mechanics

- **Ordering.** The descriptor seams (`ISectionNav`, `ISectionAdminNav` items, `ISectionAdminTiles`, `ISectionChrome`, `ISectionMemberDashboard`, `ISectionThingsToDo`, `ISectionSettings`) carry a `Weight` and sort by it alone, stably, nested lists included; `ISectionHelp` and `ISectionAccessMatrix` order by their entries' explicit `Order`. Admin sidebar groups are the exception: they carry no weight and sort alphabetically by label. The member nav reproduces an editorial order accumulated over time; its weights are not to be re-derived.
- **Policy on descriptors.** `ISectionSettings` is the descriptor seam whose entries carry a policy. The composer filters: a tab whose policy the user fails is absent from the strip, a tab declaring no policy is offered to every authenticated user (and decides itself whether it renders editable or read-only), and `/Settings` never 404s — a user who passes no policy gets the page with an empty state.
- **View component slots.** `ChromeComponent`, `SettingsTab` and `UserPart` carry the component as a `Type`; the host names the slot (`ChromeSlots.HeaderRight`, `UserPartSlots.BoardVoteApplicant`) and declares its `TArgs` with `[ViewComponentSlot]`. `ViewComponentSlotContractTests` checks every contributed type against its slot; `ViewComponentTagSurvivalMiddleware` is the dev/QA response scanner that warns when an unresolved `<vc:…>` tag survives into the output.
- **Which instance a section forwards** to a contributor interface follows where the read is served: forward the caching decorator only when the fan-out read projects from its cached snapshot, otherwise the inner scoped service.

## Behavioural notes

- Outline-primary buttons use umber text so idle labels meet 4.5:1 contrast on vellum card footers. Gold borders and ink-on-gold focus/hover states retain their existing colours.

- Below 600px, buttons, `.form-control` fields and `.form-select` controls have a minimum height of 40px, including compact variants. Desktop sizing stays with Bootstrap.

- Admin navigation exposes its active destination through `aria-current`: Dashboard is the current page; a sidebar section is the current location because its link opens the section’s first tab. Inactive links omit the attribute.

- The logo museum reads only its displayed run statistics: minutes, output tokens and cost.

- Shared form validation is a Shell concern: `AddHumansInfrastructure` configures MVC's model-binding and numeric client-validation messages through `SharedResource` in all supported cultures, resolved at bind or render time so cached MVC metadata does not freeze the first request's culture. Section annotations use the same resource through the Shell's data-annotation localizer; section-specific business errors stay section-owned.
- Shell UI fallbacks (admin-summary reads, navigation pill counts, bundled About statistics) log unexpected failures at Error with the original exception and keep their omission fallbacks; admin-summary request cancellation propagates through the failure-handler filter. About’s optional statistics fallback covers file lookup, opening and JSON parsing, including I/O and access failures.
- The filesystem store logs unexpected save, non-missing read and temporary-file cleanup failures at Error with their exceptions; cleanup preserves the original save failure or cancellation; a missing file or parent directory is a normal read miss. Other read failures propagate after logging rather than appearing to be missing files.
- Upload inventories return an empty list only when the requested prefix is absent. Access, traversal and invalid-prefix failures are logged and propagate; the public file-statistics endpoint cannot report them as zero uploads.
