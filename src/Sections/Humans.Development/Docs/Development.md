<!-- freshness:triggers
  src/Sections/Humans.Development/**
  docs/design/screen-rules.md
  src/Humans.Web/Hosting/DevLoginControllerExclusionProvider.cs
  src/Humans.Web/Views/Account/Login.cshtml
-->

# Development - Section Invariants

Development hosts the signed-in design reference in every environment. Persona sign-in, fixture seeding and the demo ledger exist only outside Production.

## Concepts

- **Persona** - a named, deterministic dev user. `DevPersonaSeeder.PersonaGuid(slug)` is a SHA-256 of `dev-persona:{slug}`, so the same slug is the same user id across restarts and machines, and seeding is idempotent. Every role in Auth's `RoleCatalog` becomes a persona automatically (`PascalToKebab` of its name, labelled with its catalog title), plus seven hand-written ones: `guest`, `no-name`, `volunteer`, `barrio-1-lead`, `barrio-2-lead`, `coordinator`, `city-planning`.
- **Fixture seeder** - a dev-only writer that builds realistic demo data through *other* sections' service interfaces. Two live here (personas, camp roles); a third, `DevelopmentBudgetSeeder`, lives in `Humans.Budget` behind `IBudgetDemoSeeder` because it drives Budget's whole write surface.
- **Dev-auth gate** - `DevAuth:Enabled` (a `ConfigurationRegistry` setting in the `Development` category) **and** a non-Production host environment. Both are required.
- **Admin opt-in** - `DevAuth:AllowAdmin` (same category), which re-admits the Admin persona and Admin impersonation on a deployed host. Set only on per-PR previews, by `docker-entrypoint.sh`.

## Data Model

One entity, `DemoLedgerEntry` (`demo_ledger`, `DevelopmentDbContext`): one row per row the demo world made in another section, holding that row's id, the story key, the generation and a state (`Pending`, `Made`, `Retiring`, `Retired`, `LeftBehind`). Its id is a hash of key and generation. It holds ids only, of rows that belong to invented cast members, so it carries no personal data and needs no GDPR contributor. Everything the demo creates belongs to another section and is created through that section's service.

The context is registered only outside Production, with the seeders, so the table never exists in Production.

## Routing

| Route | Method | Auth | Purpose |
|-------|--------|------|---------|
| `/Development` | GET | Signed in | Color palette, controls, typography and a contrast preview |
| `/Development/Components` | GET | Signed in | Shared widgets and section examples |
| `/Development/Components/TableDemo/Approve` | POST | Signed in | Toggle a sample row for the next render only |
| `/Development/ScreenRules/{section?}` | GET | Signed in | Illustrated screen rules. Unknown sections return 404 |
| `/Development/DateFormats` | GET | Signed in | Date formatter outputs and parse patterns |
| `/Development/Translations` | GET | Signed in | Search resource keys and translations, filter by set or missing values |
| `/dev/login/{persona}` | GET | Anonymous | Seed (idempotently) and sign in as a named persona; `guest` mints a fresh profileless account per click. The `admin` persona 404s outside a dev host or a preview |
| `/dev/login/users` | GET | Anonymous | User chooser - first 100 humans by burner name, ephemeral guests filtered out |
| `/dev/login/users/{id}` | GET | Anonymous | Sign in as an existing user by id; 404s outside a dev host or a preview when that human holds an active Admin assignment |
| `/Development/Seed` | GET | `AdminOnly` | Seed data tab with demo controls, single seeds and contact scrubbing |
| `/Development/Seed/budget` | POST | `FinancePolicies.Manage` | Budget demo data, via `IBudgetDemoSeeder` in Budget's `Contracts/` folder |
| `/Development/Seed/camp-roles` | POST | `CampsPolicies.Manage` | Five system camp-role definitions |
| `/Development/Seed/demo` | POST | `AdminOnly` | Build or top up the demo world in the background. With `reset=true`, retire it first |
| `/Development/Seed/scrub-contacts` | POST | `AdminOnly` | Blank the contact fields and emergency contact of every real account |

Dev login and all routes under `/Development/Seed` require the dev-auth gate. Their actions return 404 when it is closed. Production also removes the dev login controller.

## Actors & Roles

| Actor | Capabilities |
|-------|--------------|
| Anyone (anonymous) | `/dev/login/*`, in dev/preview only |
| Finance Admin / Admin | `/Development/Seed/budget` |
| Camps Admin / Admin | `/Development/Seed/camp-roles` |
| Admin | `/Development/Seed`, `/Development/Seed/demo`, `/Development/Seed/scrub-contacts` |
| Signed-in accounts, including before name entry | The reference tabs in every environment |

## Invariants

- Gallery components without parameters use the shared hint localized in every supported culture.
- The dev-login panel, human chooser and sign-in failure responses use localized copy in every supported culture. Chooser links encode both URLs and translated labels. Persona names remain seeded identity data; environment, Admin, seeding and local-return checks retain their existing behaviour.

- The admin sidebar's **Development** link opens the palette at `/Development` in every environment. Admins see the reference tabs in the admin shell, with **Seed data** last only when the dev-auth gate is open. Other signed-in accounts use the same reference tabs in the member layout. The main navigation has no Development link.
- `DevelopmentController` requires sign-in. Its reference actions are exempt from the name gate and carry `[AllowBeforeActiveMembership]`. Deleted and merged accounts still reach the status wall.
- Component table demos localize column headings, search hints, group and badge captions, detail copy and empty states in every supported culture. Sample names posted by approval forms, enum grouping keys, row ordering and numeric values remain stable.
- Non-table component samples localize their displayed values and input hints in every supported culture. Translated breadcrumb text is HTML-encoded; field names, DOM identifiers, routes, enum values, sample numbers and inert form behaviour remain stable.
- The component gallery localizes navigation, reference descriptions, parameter help, variant annotations and comparison guidance in every supported culture. Technical examples are encoded arguments to HTML-localized copy; private helpers preserve the existing markup. Access-pill contents keep their documented English-only exemption.
- Components uses the viewer or sample data. Each section supplies its own cards through `ChromeSlots.WidgetGallery`. The member dashboard is shown as markup because rendering it can finalize lapsed assembly votes. The antiforgery-protected table demo passes only known sample names through a redirect using TempData. It has no shared or persistent state.
- Screen-rule table examples localize captions, sample text, empty-state guidance and explanations in every supported culture. Deliberate do/don’t contrasts retain their layout, links, amount alignment and date ordering. Team-color examples use stable team identifiers separately from translated labels; email status badges use localized enum labels.
- Non-table screen-rule examples localize their sample copy, input hints and explanations in every supported culture. Deliberate wording and capitalization contrasts remain distinct; leaked enum names, resource keys and database diagnostics remain technical examples. Breadcrumb labels are HTML-encoded, tab identities stay stable, and the examples remain inert.
- Screen-rule guidance for omitted examples is localized when rendered, so the shared guide metadata does not capture a culture. Rule prose and section names remain quotations from the embedded source document.
- The palette localizes swatch captions, control samples, component guidance, accessibility labels and typography labels in every supported culture. Technical CSS identifiers, font names and Latin samples stay stable; sample dates use the shared formatter and the unset-color message is JSON-encoded for JavaScript. Contrast preview, control targets and component state retain their existing behaviour.
- Date formats reflect over `DateFormattingExtensions`. Translations reads `SharedResource` and each section's resource set via `ISectionCatalog` and `IStringLocalizerFactory`.

- Seed/reset account preflight honours the action's cancellation token before any
  seeder is resolved or invoked. The environment gates and seed/reset tokens remain
  the same.

- The persona seeder aborts when Users refuses a verified-email addition, before subsequent profile setup or reporting that user as seeded. An already-present address without a refusal remains an idempotent no-op.

- **The demo world sits on top of what the database already holds.** Each section's `IDemoStory` (`Humans.Base.Demo`) tells its part through its own services; `DemoWorldRunner` orders them by `After`, records every created row in the ledger through `IDemoWorld.EnsureAsync`, and a second run adds nothing and repairs only demo rows that vanished. Rows the demo did not make are never read or changed.
- **Reset never adds a delete verb.** Before retirement starts it tops up, so no row is left half-made, then records `Retiring` for the made rows before invoking any story. Stories retire in reverse order through actions the app already has; the cast is retired with `IAccountDeletionService.PurgeAsync`. What cannot be retired is marked `LeftBehind` and reported. If the current generation already has `Retiring`, `Retired` or `LeftBehind` rows, either Build or Reset resumes retirement without telling that generation again. Historical retired generations do not trigger another reset. The generation then goes up and the stories build a fresh copy. Cast emails are `demo-<generation>-<n>@localhost`: not a `.local` tombstone, and Email drops them.
- **The contact scrub blanks, never deletes an account.** `ContactScrubber` empties the contact fields and the emergency contact of every account that is not fake, erased or merged, through Users' own save paths, and writes one `ContactDetailsScrubbed` audit entry per account it changed. The account, its names, its sign-in emails and the rest of the profile stay. It exists so a test host that real people signed up on stops holding ways to reach them; a second run changes nothing.
- **Any section's `IDemoSafetyCheck` stops a demo run before it writes.** Google refuses while any sync mode is not `None` with real credentials; MailerLite refuses while it has an API key.
- **The demo run is a background job, started only from the page.** Never at deploy or start-up. One run at a time (`DemoRunStatus`). Its report is held in memory and shown on `/Development/Seed`.
- **Production never exposes seeders or dev login.** The seeders are not registered (`Section.Register` returns early), `DevLoginController` is removed from MVC's controller feature by Shell's `DevLoginControllerExclusionProvider`, and both controllers' own `IsDevAuthEnabled()` / `IsDevSeedEnabled()` guards return `NotFound()`.
- **`Section.Register` fails closed.** `ISection.Register` takes no `IHostEnvironment`, so it reads `HostDefaults.EnvironmentKey` from the configuration Shell hands it. An environment name it cannot read registers no seed services - the failure lands as dev login 404ing in the test host, not as dev seeders reaching Production. Pinned by `DevelopmentArchitectureTests.Register_ProductionOrUnknownEnvironment_BindsNothing`.
- **Dev login never yields an Admin session outside a dev host.** A "dev host" is `Development`, the in-process `Testing` integration host, or any host that sets `DevAuth:AllowAdmin` - QA runs `Staging` with `DevAuth:Enabled` on and real Google Workspace data, so an anonymous URL that mints Admin there is a live privilege escalation. Both doors are shut: the `admin` persona (matched by its slug, `PascalToKebab(RoleNames.Admin)`, before any seeding runs) and impersonation of any human with an active `RoleNames.Admin` assignment (`ISystemRoleService.IsUserAdminAsync`). `_DevLoginPanel` renders `DevLoginController.PersonasFor(env, config, catalog)` so the button and the route share one predicate. Covered by `DevLoginControllerTests`.
- **Per-PR previews are the exception, and only the entrypoint can name them.** A preview container runs the same `Staging` environment name as QA, so the discriminator lives where the difference is already known: `docker-entrypoint.sh` derives `PR_ID` from Coolify's container name/FQDN, points the connection string at `humans_pr_{N}`, and defaults `DevAuth__AllowAdmin=true` **inside that same block** - the flag means "this container is on a throwaway PR database", so it must follow the switch actually happening, not `PR_ID` alone. A container that could not switch (no `DB_PASSWORD`, or a hand-supplied connection string) is still on the inherited QA connection, and anonymous Admin over QA data is exactly the escalation this invariant closes. QA never sets the flag. It is only a *default*, so a deploy that wants a preview without Admin can set it to `false`.
- **Every write to another section goes through that section's service.** The section's only repository is the demo ledger's; every seeder and story takes only application-service dependencies for other sections' data.
- **Persona seeding is idempotent and repairs.** `EnsurePersonaAsync` returns the existing user when there is one, and `EnsureActiveAsync` runs on *every* sign-in: it submits any missing required consents through the canonical consent path and lifts a consent suspension, because personas hold governance roles and the nightly `SuspendNonCompliantMembersJob` suspends them otherwise (nobodies-collective/Humans#867).
- **Every persona except `guest` is marked fake** (`IUserWrite.MarkFakeAsync`) on creation and every sign-in, which keeps them out of Consent's review queue. Guests stay unmarked so onboarding can be tested end to end.
- **The `no-name` persona is re-blanked on every sign-in** so the onboarding name gate (#812) re-triggers each time.
- **The `guest` persona is never reused** - each click mints a new profileless account, so parallel testers do not collide.

## Negative Access Rules

- A signed-in Volunteer cannot see the seed tab, open `/Development/Seed` or invoke its actions. Cookie authentication redirects denied requests to `/Account/AccessDenied`. Pinned by `DevelopmentPageRenderTests`.
- Signed-out visitors must sign in to view any reference tab, including the palette. The reference grants no access to Debug or dev tools.
- The seeders must not be reachable from production code paths. They are `internal` to this assembly and registered only outside Production.
- No anonymous visitor to QA or Production may reach an Admin session through `/dev/login/*`, with `DevAuth:Enabled` on or off: `GET /dev/login/admin` and `GET /dev/login/users/{id}` for an active Admin both `404`. Only `Development`, `Testing` and a host with `DevAuth:AllowAdmin` (per-PR previews) allow either. Consequence: the Playwright suite runs against QA (`Staging`, no opt-in) and so has **no admin persona** - `AdminOnly` routes are covered in-process by `Humans.Integration.Tests` (`DevPersona.Admin`, a `Testing` host) instead.

## Triggers

- `GET /dev/login/{persona}` seeds or repairs the persona, then signs in.
- `POST /Development/Seed/demo` enqueues `DemoWorldJob`. The budget and camp-role actions seed on demand.
- `POST /Development/Seed/scrub-contacts` blanks real accounts' contact details in the request.
- Nothing here runs on a schedule and nothing subscribes to another section's events.

## Screen rules guide

- `/Development/ScreenRules` reads `docs/design/screen-rules.md`, embedded in the assembly at build time (the Dockerfile copies the file in), so the page shows the file's own words and cannot drift from it. `ScreenRulesFile` parses it: a section is a `## ` heading holding `- R<n>. ` lines; a rule runs on over indented lines; its tags are the backticked words ending it.
- A `look` rule's example is a view at `Views/ScreenRules/Examples/_R<n>.cshtml`, rendered twice (do, then don't) from one `RuleExampleSide`; the don't sets a one-line `Why`. The view's presence is what puts the rule's example on the page. A look rule an example cannot honestly show has a reason in `ScreenRulesGuide.NotShown` instead.
- Every `look` rule has an example or a reason, and the guide names only look rules the file has: `ScreenRulesGuideTests`.
- Each example in `Views/ScreenRules/Examples/` marks its deliberate rule violation with a `screen-rules: exempt` comment. The examples are `inert` and show made-up content only.

## Cross-Section Dependencies

Development is a pure consumer and depends on more sections than any other:

| Section | Surface used |
|---------|--------------|
| Users / Profiles | `IUserSignInService`, `IAccountProvisioningService.CreateAccountAsync`, `IUserService`, `IUserWrite`, `IUserEmailService`, `IProfileEditorService`, `IContactFieldService`, `IHumanLifecycleService`, `IAccountDeletionService` (demo cast retirement) |
| Auth | `ISystemRoleService` for login eligibility; `ISystemRoleWrite` for persona role seeding; `RoleCatalog` for the persona list |
| Teams | `ITeamService`, `ITeamWrite`, `ITeamSeeding`, `ISystemTeamSync` |
| Roles | `IRoleSeeding`: the Coordinator and City Planning personas' coordinator roles |
| Camps | `ICampService`, `ICampSeeding`, `ICampRoleSeeding` |
| Consent | `IConsentSubmission`, `IConsentService` (`Contracts/` folder) |
| City Planning | `CityPlanningOptions` (contracts leaf) - the dev city-planning team slug |
| Email | `MessageCategory` for the sample composer |
| Tickets | `TicketAttendeeStatus` for sample table rows |
| Budget | `IBudgetDemoSeeder` (`Contracts/` folder) |
| Audit | `IAuditLogService`: one entry per account the contact scrub changed |

Nothing depends on Development in the other direction. Shell reaches it twice and neither is a type reference: `/Account/Login` renders `_DevLoginPanel` by partial name, and `DevLoginControllerExclusionProvider` resolves the controller by name through `SectionDiscoveryExtensions`.

## Architecture

**Owning services:** None - controllers over the internal fixture seeders and the demo world runner.
**Owned tables:** `demo_ledger` (outside Production only).
**Status:** Own project at `src/Sections/Humans.Development`, with `DevelopmentDbContext` registered outside Production only.

- `DevelopmentController`, `DevLoginController` and `DevSeedController` are `internal sealed` in `Humans.Development.Controllers`, routed by Shell's `SectionControllerFeatureProvider`.
- No `Humans.Infrastructure` reference (Scanner's and Cantina's shape, not Debug's): every write goes through another section's published contract.
- `Contracts/` is an empty folder. Folder-vs-project is decided by where the consumer lives, and there is no compile-time consumer at all.
- `DevPersonaSeeder` takes no `IMemoryCache`: every role and team write goes through the owning section's service, which evicts its own caches.
- The demo cast runs the normal Volunteers membership check for eligible people on creation. A fresh database can have no required documents, so completing a profile need not trigger a consent change.
- **Gap #5 from the G0 audit is closed.** `DevPersonaSeeder` and the demo cast create accounts through Users' `IAccountProvisioningService.CreateAccountAsync`; the section never names the `User` entity (HUM0039).
- **Gap #6 from the G0 audit is closed.** Shifts, Teams and Settings carried out their read-splits; the demo departments and rotas are now told by Teams' and Shifts' own stories. No baselined entity-returning read remains in this section.
- **Known deviation, carried from the G0 audit (gap #4):** the Production exclusion covers `DevLoginController` only. `DevSeedController` stays in the MVC graph in Production behind its action-level guards. Generalising the provider to the whole section's controller surface is behavioural.
- **No renames.** `DevelopmentCampRoleSeeder` duplicates the section name, but `DevPersonaSeeder`, `DevLoginController` and `DevSeedController` all use the shorter `Dev` prefix, so stripping it would leave the section inconsistently named. `nameof(DevPersonaSeeder)` is also written to `consent_records.user_agent` on every seeded consent, which makes that one a persisted string.
- **Decorator decision - no caching decorator.** The ledger is read once per demo run.
- **Cross-domain navs:** none; the ledger stores foreign ids without navigations.
