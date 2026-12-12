<!-- freshness:triggers
  src/Sections/Humans.Development/**
  src/Humans.Web/Hosting/DevLoginControllerExclusionProvider.cs
  src/Humans.Web/Views/Account/Login.cshtml
-->

# Development - Section Invariants

Dev-only tooling: persona sign-in, fixture seeding and the demo world. Never reachable in Production. Owns one table, the demo ledger, which exists only outside Production.

## Concepts

- **Persona** - a named, deterministic dev user. `DevPersonaSeeder.PersonaGuid(slug)` is a SHA-256 of `dev-persona:{slug}`, so the same slug is the same user id across restarts and machines, and seeding is idempotent. Every role in Auth's `RoleCatalog` becomes a persona automatically (`PascalToKebab` of its name, labelled with its catalog title), plus seven hand-written ones: `guest`, `no-name`, `volunteer`, `barrio-1-lead`, `barrio-2-lead`, `coordinator`, `city-planning`.
- **Fixture seeder** - a dev-only writer that builds realistic demo data through *other* sections' service interfaces. Two live here (personas, camp roles); a third, `DevelopmentBudgetSeeder`, lives in `Humans.Budget` behind `IBudgetDemoSeeder` because it drives Budget's whole write surface.
- **Dev-auth gate** - `DevAuth:Enabled` (a `ConfigurationRegistry` setting in the `Development` category) **and** a non-Production host environment. Both are required.
- **Admin opt-in** - `DevAuth:AllowAdmin` (same category), which re-admits the Admin persona and Admin impersonation on a deployed host. Set only on per-PR previews, by `docker-entrypoint.sh`.

## Data Model

One entity, `DemoLedgerEntry` (`demo_ledger`, `DevelopmentDbContext`): one row per row the demo world made in another section, holding that row's id, the story key, the generation and a state (`Pending`, `Made`, `Retired`, `LeftBehind`). Its id is a hash of key and generation. It holds ids only, of rows that belong to invented cast members, so it carries no personal data and needs no GDPR contributor. Everything the demo creates belongs to another section and is created through that section's service.

The context is registered only outside Production, with the rest of the section, so the table never exists in Production.

## Routing

| Route | Method | Auth | Purpose |
|-------|--------|------|---------|
| `/dev/login/{persona}` | GET | Anonymous | Seed (idempotently) and sign in as a named persona; `guest` mints a fresh profileless account per click. The `admin` persona 404s outside a dev host or a preview |
| `/dev/login/users` | GET | Anonymous | User chooser - first 100 humans by burner name, ephemeral guests filtered out |
| `/dev/login/users/{id}` | GET | Anonymous | Sign in as an existing user by id; 404s outside a dev host or a preview when that human holds an active Admin assignment |
| `/dev/seed` | GET | `AdminOnly` | The admin nav's "Development" page: POST buttons for the budget and camp-role seeds |
| `/dev/seed/budget` | POST | `FinancePolicies.Manage` | Budget demo data, via `IBudgetDemoSeeder` in Budget's `Contracts/` folder |
| `/dev/seed/camp-roles` | POST | `CampsPolicies.Manage` | Five system camp-role definitions |
| `/dev/seed/demo` | POST | `AdminOnly` | Build or top up the demo world in the background; with `reset=true`, retire it first |
| `/dev/seed/scrub-contacts` | POST | `AdminOnly` | Blank the contact fields and emergency contact of every real account |

Every route 404s when the dev-auth gate is closed. `/dev/login/*` additionally does not exist at all in Production - see Negative Access Rules.

## Actors & Roles

| Actor | Capabilities |
|-------|--------------|
| Anyone (anonymous) | `/dev/login/*`, in dev/preview only. This is the point of the section: it exists to get *into* an account |
| Finance Admin / Admin | `/dev/seed/budget` |
| Camps Admin / Admin | `/dev/seed/camp-roles` |
| Admin | `/dev/seed` (the seed page) |
| Admin | `/dev/seed/demo`, `/dev/seed/scrub-contacts` |
| Everyone, in Production | Nothing |

## Invariants

- Seed/reset account preflight honours the action's cancellation token before any
  seeder is resolved or invoked. The environment gates and seed/reset tokens remain
  the same.

- The persona seeder aborts when Users refuses a verified-email addition, before subsequent profile setup or reporting that user as seeded. An already-present address without a refusal remains an idempotent no-op.

- **The demo world sits on top of what the database already holds.** Each section's `IDemoStory` (`Humans.Base.Demo`) tells its part through its own services; `DemoWorldRunner` orders them by `After`, records every created row in the ledger through `IDemoWorld.EnsureAsync`, and a second run adds nothing and repairs only demo rows that vanished. Rows the demo did not make are never read or changed.
- **Reset never adds a delete verb.** It first tops up, so no row is left half-made, then stories retire in reverse order through actions the app already has; the cast is retired with `IAccountDeletionService.PurgeAsync`. What cannot be retired is marked `LeftBehind` and reported. The generation then goes up and the stories build a fresh copy. Cast emails are `demo-<generation>-<n>@localhost`: not a `.local` tombstone, and Email drops them.
- **The contact scrub blanks, never deletes an account.** `ContactScrubber` empties the contact fields and the emergency contact of every account that is not fake, erased or merged, through Users' own save paths, and writes one `ContactDetailsScrubbed` audit entry per account it changed. The account, its names, its sign-in emails and the rest of the profile stay. It exists so a test host that real people signed up on stops holding ways to reach them; a second run changes nothing.
- **Any section's `IDemoSafetyCheck` stops a demo run before it writes.** Google refuses while any sync mode is not `None` with real credentials; MailerLite refuses while it has an API key.
- **The demo run is a background job, started only from the page.** Never at deploy or start-up. One run at a time (`DemoRunStatus`); its report is held in memory and shown on `/dev/seed`.
- **Nothing in this section is reachable in Production.** Three independent mechanisms, deliberately not one: the seeders are not registered (`Section.Register` returns early), `DevLoginController` is removed from MVC's controller feature by Shell's `DevLoginControllerExclusionProvider`, and both controllers' own `IsDevAuthEnabled()` / `IsDevSeedEnabled()` guards return `NotFound()`.
- **`Section.Register` fails closed.** `ISection.Register` takes no `IHostEnvironment`, so it reads `HostDefaults.EnvironmentKey` from the configuration Shell hands it. An environment name it cannot read registers *nothing* - the failure lands as dev login 404ing in the test host, not as dev seeders reaching Production. Pinned by `DevelopmentArchitectureTests.Register_ProductionOrUnknownEnvironment_BindsNothing`.
- **Dev login never yields an Admin session outside a dev host.** A "dev host" is `Development`, the in-process `Testing` integration host, or any host that sets `DevAuth:AllowAdmin` - QA runs `Staging` with `DevAuth:Enabled` on and real Google Workspace data, so an anonymous URL that mints Admin there is a live privilege escalation. Both doors are shut: the `admin` persona (matched by its slug, `PascalToKebab(RoleNames.Admin)`, before any seeding runs) and impersonation of any human with an active `RoleNames.Admin` assignment (`ISystemRoleService.IsUserAdminAsync`). `_DevLoginPanel` renders `DevLoginController.PersonasFor(env, config, catalog)` so the button and the route share one predicate. Covered by `DevLoginControllerTests`.
- **Per-PR previews are the exception, and only the entrypoint can name them.** A preview container runs the same `Staging` environment name as QA, so the discriminator lives where the difference is already known: `docker-entrypoint.sh` derives `PR_ID` from Coolify's container name/FQDN, points the connection string at `humans_pr_{N}`, and defaults `DevAuth__AllowAdmin=true` **inside that same block** - the flag means "this container is on a throwaway PR database", so it must follow the switch actually happening, not `PR_ID` alone. A container that could not switch (no `DB_PASSWORD`, or a hand-supplied connection string) is still on the inherited QA connection, and anonymous Admin over QA data is exactly the escalation this invariant closes. QA never sets the flag. It is only a *default*, so a deploy that wants a preview without Admin can set it to `false`.
- **Every write to another section goes through that section's service.** The section's only repository is the demo ledger's; every seeder and story takes only application-service dependencies for other sections' data.
- **Persona seeding is idempotent and repairs.** `EnsurePersonaAsync` returns the existing user when there is one, and `EnsureActiveAsync` runs on *every* sign-in: it submits any missing required consents through the canonical consent path and lifts a consent suspension, because personas hold governance roles and the nightly `SuspendNonCompliantMembersJob` suspends them otherwise (nobodies-collective/Humans#867).
- **Every persona except `guest` is marked fake** (`IUserWrite.MarkFakeAsync`) on creation and every sign-in, which keeps them out of Consent's review queue. Guests stay unmarked so onboarding can be tested end to end.
- **The `no-name` persona is re-blanked on every sign-in** so the onboarding name gate (#812) re-triggers each time.
- **The `guest` persona is never reused** - each click mints a new profileless account, so parallel testers do not collide.

## Negative Access Rules

- A non-privileged authenticated human cannot invoke any `/dev/seed/*` action: `302 -> /Account/AccessDenied` (cookie authentication's `AccessDeniedPath`, app-wide - not a bare `403`). Pinned by `DevelopmentPageRenderTests`.
- No type in the section may take `IStringLocalizer<T>` for **any** `T`. The section carries no resource set, no `Development_*` key and no `Enum_Development*` key: every string is English developer copy. Adding localized copy must start by carving a resource set. Not pinned by a test, deliberately - there is no resource set to bind against; grep for `IStringLocalizer<` in the section returns only the `_ViewImports.cshtml` comment.
- The seeders must not be reachable from production code paths. They are `internal` to this assembly and registered only outside Production.
- No anonymous visitor to QA or Production may reach an Admin session through `/dev/login/*`, with `DevAuth:Enabled` on or off: `GET /dev/login/admin` and `GET /dev/login/users/{id}` for an active Admin both `404`. Only `Development`, `Testing` and a host with `DevAuth:AllowAdmin` (per-PR previews) allow either. Consequence: the Playwright suite runs against QA (`Staging`, no opt-in) and so has **no admin persona** - `AdminOnly` routes are covered in-process by `Humans.Integration.Tests` (`DevPersona.Admin`, a `Testing` host) instead.

## Triggers

- `GET /dev/login/{persona}` seeds or repairs the persona, then signs in.
- `POST /dev/seed/*` seeds on demand and never deletes. `POST /dev/seed/demo` enqueues `DemoWorldJob`.
- `POST /dev/seed/scrub-contacts` blanks real accounts' contact details, in the request.
- Nothing here runs on a schedule and nothing subscribes to another section's events.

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
| Budget | `IBudgetDemoSeeder` (`Contracts/` folder) |
| Audit | `IAuditLogService`: one entry per account the contact scrub changed |

Nothing depends on Development in the other direction. Shell reaches it twice and neither is a type reference: `/Account/Login` renders `_DevLoginPanel` by partial name, and `DevLoginControllerExclusionProvider` resolves the controller by name through `SectionDiscoveryExtensions`.

## Architecture

**Owning services:** None - controllers over the internal fixture seeders and the demo world runner.
**Owned tables:** `demo_ledger` (outside Production only).
**Status:** Own project at `src/Sections/Humans.Development`, with `DevelopmentDbContext` registered outside Production only.

- `DevLoginController` and `DevSeedController` are `internal sealed` in `Humans.Development.Controllers`, routed by Shell's `SectionControllerFeatureProvider`.
- No `Humans.Infrastructure` reference (Scanner's and Cantina's shape, not Debug's): every write goes through another section's published contract.
- `Contracts/` is an empty folder. Folder-vs-project is decided by where the consumer lives, and there is no compile-time consumer at all.
- `DevPersonaSeeder` takes no `IMemoryCache`: every role and team write goes through the owning section's service, which evicts its own caches.
- **Gap #5 from the G0 audit is closed.** `DevPersonaSeeder` and the demo cast create accounts through Users' `IAccountProvisioningService.CreateAccountAsync`; the section never names the `User` entity (HUM0039).
- **Gap #6 from the G0 audit is closed.** Shifts, Teams and Settings carried out their read-splits; the demo departments and rotas are now told by Teams' and Shifts' own stories. No baselined entity-returning read remains in this section.
- **Known deviation, carried from the G0 audit (gap #4):** the Production exclusion covers `DevLoginController` only. `DevSeedController` stays in the MVC graph in Production behind its action-level guards. Generalising the provider to the whole section's controller surface is behavioural.
- **No renames.** `DevelopmentCampRoleSeeder` duplicates the section name, but `DevPersonaSeeder`, `DevLoginController` and `DevSeedController` all use the shorter `Dev` prefix, so stripping it would leave the section inconsistently named. `nameof(DevPersonaSeeder)` is also written to `consent_records.user_agent` on every seeded consent, which makes that one a persisted string.
- **Decorator decision - no caching decorator.** The ledger is read once per demo run.
- **Cross-domain navs:** none; the ledger stores foreign ids without navigations.
