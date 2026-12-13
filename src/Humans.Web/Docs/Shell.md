<!-- freshness:triggers
  src/Humans.Web/**
  src/Humans.Base/Interfaces/ISection*.cs
  src/Humans.Base/Interfaces/IUserPart.cs
  src/Humans.Base/ViewComponents/**
  src/Sections/Humans.Agent/Services/Preload/AgentPreloadAugmentor.cs
  src/Sections/Humans.Auth/Contracts/RoleCatalog.cs
  src/Sections/Humans.Consent/Section.cs
  src/Sections/Humans.Cron/Section.cs
  src/Sections/Humans.Debug/Section.cs
  src/Sections/Humans.Debug/Services/DataMigrationService.cs
  src/Sections/Humans.Debug/ViewComponents/UserSetMembershipCardViewComponent.cs
  src/Sections/Humans.Development/Views/Shared/_DevLoginPanel.cshtml
  src/Sections/Humans.Gdpr/Controllers/UserController.cs
  src/Sections/Humans.Gdpr/Views/User/Status.cshtml
  src/Sections/Humans.Settings/Contracts/ISectionSettings.cs
  src/Sections/Humans.Settings/ViewComponents/SettingsTabComposition.cs
-->
<!-- freshness:flag-on-change
  Shell ownership, route gates, contribution contracts and their composers. Flag when a listed seam, policy, route or hosting behavior changes.
-->

# Humans.Web — the Shell

`src/Humans.Web` hosts the application, provides shared chrome, and composes section contributions. Sections own their data and decisions. See [Shell contribution rules](../../../docs/architecture/design-rules.md#section-contributions-to-the-shell) and [operating invariants](health.md).

## Hosting

- `Program.cs` composes persistence, authorization, infrastructure and the request pipeline. MVC feature providers discover internal section controllers and view components. `SystemDbContext` owns the platform's data-protection keys.
- Section discovery registers active sections and publishes the full inventory through `ISectionCatalog`. `SectionActivation` derives direct consumers from assembly references. It reports unmet dependencies in the startup log and on `/Debug/Sections` without disabling the consumer. See the [startup rules](../../../memory/architecture/no-startup-guards.md).
- Shared MVC validation resolves translated messages at bind or render time so cached metadata works across cultures.
- `GatedUploadsFileProvider` excludes private uploads from static lookup and directory listings. The filesystem store treats missing files and directories as read misses. I/O and access errors during file reads and enumeration are logged and propagate. Invalid keys also propagate. Upload statistics surface inventory failures.

## Navigation

- `/` serves the public landing page and the member dashboard. Signed-in users pass the name and membership filters before reaching the dashboard. Rejected accounts see `/Gdpr/Status`, where Consent contributes the rejection reason through the AccountStatus slot.
- `/Account` hosts sign-in and signup. Users and Auth own identity. The Development section supplies the dev login panel when enabled.
- `/About` links to the logo library and `/Accessibility`. Signed-in visitors also see a link to Staff, which groups active assignments by role name and uses that name for localized blurbs.
- `/Admin` opens Operations for users who meet `AnyAdminRole`. The sidebar, tabs, row reads and tools apply their respective policies. Section admin pages live under `/<Section>/Admin/*` per the [admin URL rule](../../../memory/architecture/no-admin-url-section.md).

## Seam catalog

Discovery registers each stateless `ISectionContribution` implementation against its seam interfaces. Section-owned page seams are composed by the owner.

| Seam | Composer and contract |
|---|---|
| `ISectionNav` | `SectionNavViewComponent` checks visibility and policy on each item and dropdown child. A dropdown with no visible children is omitted. |
| `ISectionAdminNav` | `AdminNavComposition` merges groups by label and orders groups alphabetically. The Shell sidebar and tabs resolve visible items through `AdminNavItems`. |
| `ISectionAdminTiles` | `AdminSummaryViewComponent` orders by weight, then ordinal key. It checks the tile policy before reading and checks each tool separately. A read returning null omits the row. A failed read leaves an unavailable row with its authorized tools. |
| `ISectionChrome`, `ISectionMemberDashboard` | `ChromeSlotViewComponent` renders named slots in layouts and the member dashboard. Operations renders `AdminProblems` before its activity panel and `AdminDashboard` after queues. Debug contributes Community to `AdminDashboard` for Board and Admin. |
| `ISectionThingsToDo`, `IUserPart` | `ThingsToDoViewComponent` renders member tasks. `UserPartsViewComponent` renders contributions to the host's named user slots. |
| `ISectionJobs` | Cron owns scheduling and execution of discovered job descriptors. |
| `ISectionHealthChecks`, `ISectionConfiguration`, `ISectionEndpoints` | The host registers health checks, collects settings in `ConfigurationRegistry`, and maps contributed endpoints. |
| `ISectionPolicies`, `ISectionRoles` | `AuthorizationPolicyExtensions` registers contributed policies. Auth's `RoleCatalog` collects grantable roles. |
| `ISectionAnnotations` | `SectionCatalogBuilder` adds section metadata to the published catalog. Unmatched annotations appear in startup logs and on `/Debug/Sections`. |
| `ISectionSettings` | Settings filters tabs by policy. Authenticated users with no visible tabs still get the empty Settings page. |
| `ISectionAccessMatrix`, `ISectionHelp` | `AccessMatrixViewComponent` and the Assistant use the matrix and help entries in their explicit order. |
| `ISectionDataMigrations`, `ISectionHandovers` | Debug composes operator-run copies and their handovers at `/Debug/DataMigrations`. The database migration runner applies retired handovers. |

Member links and dropdown children, and admin links within a group, sort stably by weight. A typed component contribution must match the arguments declared on its slot. `ViewComponentSlotContractTests` checks the binding.
