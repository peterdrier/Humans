# Service Data Access Map

Audit of which services access which database tables and cache keys, organized by section.
The goal is to identify cross-section table overlap, duplicated caching, and cache configuration issues.

> **Methodology.** Tables are resolved by following each service's injected
> repository interface to its EF-backed implementation in the section's own
> `Data/Repository.cs` (or `Data/Repositories/*.cs`) under `src/Sections/`,
> then mapping the `DbSet<>` (or bare `Set<T>()`) usage to the declaring
> context in that same section's `Data/` folder. Every repository,
> `DbContext`, and service lives under `src/Sections/`; the handful of true
> Web-layer platform services that own no application table
> (`AdminDatabaseDiagnosticsService`) live in `src/Humans.Web/Services/` instead. There is no
> shared `HumansDbContext` — every context below is internal-sealed with its
> own `IDbContextFactory<T>`/direct-injection pattern, against the same
> database/connection. Each context gets its own `__EFMigrationsHistory_<Section>`
> table, except `UsersDbContext`, which carries forward the original
> unsuffixed `__EFMigrationsHistory` table (dropping the old name is a
> pending cleanup):
>
> | DbContext | Owns |
> |-----------|------|
> | `UsersDbContext` | `Profiles`, `ContactFields`, `UserEmails`, `VolunteerHistoryEntries`, `AccountMergeRequests`, `ProfileLanguages`, plus the Identity base (`IdentityDbContext<User, IdentityRole<Guid>, Guid>`: `users`/`roles`/`user_roles`/`user_claims`/`user_logins`/`role_claims`/`user_tokens`). Own project, `src/Sections/Humans.Users/` (Profiles folded in — no separate Profiles project). |
> | `TeamsDbContext` | `Teams`, `TeamMembers`, `TeamJoinRequests`, `TeamJoinRequestStateHistories`, `TeamRoleDefinitions`, `TeamRoleAssignments`, `TeamEarlyEntryGrants` — owned by `src/Sections/Humans.Teams`; `TeamRepository` injects `IDbContextFactory<TeamsDbContext>` |
> | `AuditLogDbContext` | `AuditLogEntries`, `TemporaryAuditLogEntries` (`audit_log_temporary_entries`) — owned by `src/Sections/Humans.Audit` (a *horizontal* section — see [AuditLog](../../src/Sections/Humans.Audit/Docs/data-access.md)) |
> | `LegalDbContext` | `LegalDocuments`, `DocumentVersions`, `ConsentRecords`, `consent_reviews`, `consent_reminders` — own project, `src/Sections/Humans.Consent/Data/`. `ConsentRecords` lives here (not a separate Consent context) — Consent has never owned its own DbContext. |
> | `ShiftsDbContext` | `EventSettings`, `Rotas`, `Shifts`, `ShiftSignups`, `ShiftTags`, `RotaShiftTags` (`shift_rota_tags` — the implicit many-to-many mapped by `ShiftTagConfiguration` via `UsingEntity`), `VolunteerEventProfiles`, `GeneralAvailability`, `VolunteerBuildStatuses`, `VolunteerTagPreferences` (own project, `src/Sections/Humans.Shifts/`) |
> | `TicketsDbContext` | `TicketOrders`, `TicketAttendees`, `TicketSyncStates`, `TicketSettings`, `TicketTransferRequests`, `EventParticipations` (`ticket_event_participations`), `TicketingSettings` (`ticket_sales_events`), `TicketCheckoutOrders`, `TicketCheckoutRefunds`, `TicketCheckoutOrderEvents`, `TicketCheckoutTickets`, `TicketResaleOffers`, `TicketCompanionRequests` — owned by `src/Sections/Humans.Tickets`, alongside a `src/Sections/Humans.Tickets.Contracts` leaf and the `src/Sections/Humans.TicketTailor` vendor adapter (see [Tickets](../../src/Sections/Humans.Tickets/Docs/data-access.md)) |
> | `AuthDbContext` | `SystemRoles` (`auth_role_assignments`) (own project, `src/Sections/Humans.Auth/`) |
> | `GovernanceDbContext` | `Applications`, `ApplicationStateHistories`, `BoardVotes`, `AssemblyVotes`, `AssemblyVoteOptions`, `AssemblyVoteRosterEntries`, `AssemblyBallots`, `AssemblyBallotHistories`, `AssemblyVotePeeks`, `governance_membership_tiers`, `governance_body_links`, `governance_body_files`, `governance_board_positions` (own project, `src/Sections/Humans.Governance/`) |
> | `CampaignsDbContext` | `Campaigns`, `CampaignCodes`, `CampaignGrants` (own project, `src/Sections/Humans.Campaigns/`) |
> | `GoogleIntegrationDbContext` | `GoogleResources`, `GoogleSyncOutboxEvents`, `SyncServiceSettings`, `GoogleSyncLog`, `google_workspace_identities` (own project, `src/Sections/Humans.Google/`; owns no table beyond these — see [Monitor](../../src/Sections/Humans.Monitor/Docs/data-access.md) for the related horizontal section) |
> | `CityPlanningDbContext` | `CityPlanningSettings`, `CampPolygons`, `CampPolygonHistories` (own project, `src/Sections/Humans.CityPlanning/`) |
> | `BudgetDbContext` | `BudgetYears`, `BudgetGroups`, `BudgetCategories`, `BudgetLineItems`, `BudgetChanges`, `TicketingProjections` (own project, `src/Sections/Humans.Budget/`) |
> | `CampsDbContext` | `Camps`, `CampSeasons`, `CampHistoricalNames`, `CampImages`, `CampSettings`, `CampEventSettings`, `CampMembers`, `CampRoleDefinitions`, `CampRoleAssignments` (own project, `src/Sections/Humans.Camps/`) |
> | `GateDbContext` | `GateScanEvents`, `GateSettings` (own project, `src/Sections/Humans.Gate/`, table names `gate_scan_events` / `gate_settings`) |
> | `SystemDbContext` | `DataProtectionKeys` — ASP.NET Data Protection key ring storage, wired directly in `src/Humans.Web/Program.cs`; **no owning Application section, no repository, no service** |
> | `EmailDbContext` | `EmailOutboxMessages`, `EmailDailySendCounts` (`email_daily_send_counts`), `CommunicationPreferences` (`email_communication_preferences`) (own project, `src/Sections/Humans.Email/`) |
> | `CalendarDbContext` | `CalendarEvents`, `CalendarEventExceptions`, `CalendarFeedTokens` (`calendar_feed_tokens` — per-user iCal feed tokens) (own project, `src/Sections/Humans.Calendar/`) |
> | `NotificationsDbContext` | `Notifications`, `NotificationRecipients` (own project, `src/Sections/Humans.Notifications/`) |
> | `IssuesDbContext` | `Issues`, `IssueComments` (own project, `src/Sections/Humans.Issues/`) |
> | `SurveysDbContext` | `Surveys`, `SurveyQuestions`, `SurveyQuestionOptions`, `SurveyInvitations`, `SurveyResponses`, `SurveyAnswers` (own project, `src/Sections/Humans.Surveys/`) |
> | `AgentDbContext` | `AgentConversations`, `AgentMessages`, `AgentSettings` (own project, `src/Sections/Humans.Agent/`) |
> | `SettingsDbContext` | `Setting`, `EventSettings` — tables `settings_system_values` and `settings_events` (own project, `src/Sections/Humans.Settings/`) |
> | `ContainersDbContext` | `Containers`, `ContainerPlacements`, `ContainerImages` (own project, `src/Sections/Humans.Containers/`) |
> | `RolesDbContext` | `role_definitions`, `role_assignments` (own project, `src/Sections/Humans.Roles/`) |
> | `TasksDbContext` | `task_items`, `task_assignments`, `task_dependencies` (own project, `src/Sections/Humans.Tasks/`) |
> | `ExpensesDbContext` | `ExpenseReports`, `ExpenseLines`, `ExpenseAttachments`, `HoldedExpenseOutboxEvents` (own project, `src/Sections/Humans.Expenses/`) |
> | `FinanceDbContext` | `HoldedCategoryMap`, `HoldedCreditorContacts`, `HoldedManagedAccounts`, `SepaPayoutFiles`, `SepaPayoutTransfers`, `finance_payment_details`, `StripeLedgerLinks`, `finance_settings`, `PleoBookingClaims`, `PleoReceiptUploads` (own project, `src/Sections/Humans.Finance/`). The ledger mirror (`HoldedLedgerLines`, its sync state, the chart-of-accounts cache, and the API call log) lives in the separate `HoldedDbContext` below. |
> | `HoldedDbContext` | `HoldedLedgerLines`, `HoldedSyncStates`, `HoldedAccounts`, `HoldedApiCalls`, `HoldedPurchaseDocs`, `HoldedContacts`, `HoldedBankMovements` (own project, `src/Sections/Humans.Holded/`). The daybook-journal ledger mirror, purchase-document, contact and bank-movement mirrors, chart-of-accounts cache, and Holded API call-log/metering — split out of Finance so the two sections that both touch Holded data stay structurally isolated from each other. |
> | `PleoDbContext` | `PleoEntries`, `PleoEmployees`, `PleoAccounts`, `PleoBalances`, `PleoSyncStates`, `PleoCategories` (own project, `src/Sections/Humans.Pleo/`). The read-only Pleo mirror plus the hand-linked category → Holded account mapping. |
> | `StripeDbContext` | `StripeBalanceTransactions`, `StripePayouts`, `StripeBalances`, `StripeSyncStates` (own project, `src/Sections/Humans.Stripe/`). The read-only Stripe mirror across every configured account. |
> | `EventGuideDbContext` | `EventGuideSettings`, `EventCategories`, `EventVenues`, `Events`, `EventModerationActions`, `EventPreferences`, `EventFavourites` (own project, `src/Sections/Humans.Events/`; the Shifts-owned `EventSettings` / `EventParticipations` tables deliberately stay off this context, despite the name collision) |
> | `StoreDbContext` | `Products`, `Orders`, `OrderLines`, `Payments`, `Invoices`, `Settings` (own project, `src/Sections/Humans.Store/`, table names `store_products` / `store_orders` / `store_order_lines` / `store_payments` / `store_invoices` / `store_settings`) |
> | `BackdoorDbContext` | `backdoor_api_keys`, `backdoor_oauth_connections`, `backdoor_oauth_tokens` (own project, `src/Sections/Humans.Backdoor/`) |
> | `MailerLiteDbContext` | `MailerLiteSyncStates` (`mailerlite_sync_states`) (own project, `src/Sections/Humans.MailerLite/`) |
> | `RideshareDbContext` | `RideshareTrips`, `RideshareRequests`, `RideshareInterests`, `RideshareSettings` (own project, `src/Sections/Humans.Rideshare/`, table names `rideshare_trips` / `rideshare_requests` / `rideshare_interests` / `rideshare_settings`) |
> | `WorkgroupsDbContext` | `workgroups`, `workgroup_members`, `workgroup_meetings`, `workgroup_log_entries`, `workgroup_documents`, `workgroup_document_comments`, `workgroup_settings` (own project, `src/Sections/Humans.Workgroups/`) |
> | `CantinaDbContext` | `cantina_dietary_profiles` (own project, `src/Sections/Humans.Cantina/`) |
> | `GrantsDbContext` | `Programs` (`grant_programs`), `Managers` (`grant_program_managers`), `Grants` (`grants`) (own project, `src/Sections/Humans.Grants/`) |
> | `PreapprovalsDbContext` | `preapproval_programs`, `preapproval_program_managers`, `preapproval_grants`, `preapproval_sent_reminders` (own project, `src/Sections/Humans.Preapprovals/`) |
> | `DevelopmentDbContext` | `DemoLedger` (`demo_ledger`) (own project, `src/Sections/Humans.Development/`; `IDemoLedgerRepository`, called by `DemoWorldRunner`; no section map) |
>
> Each context applies its `IEntityTypeConfiguration` classes explicitly (no
> assembly scanning), so a section's model can never accrete another
> section's tables by accident. Below, each section header states which
> DbContext backs its tables; per-table `DbContext` notes appear only where
> a section's tables span more than one context.
>
> The marker-only project `src/Humans.Base/` holds the shared
> `IApplicationService`, `IRepository`, `IOrchestrator`, `IFanout`, and
> `IInvalidator` marker interfaces (no data-access behavior of its own), plus
> the cache infrastructure: `Caching/CacheKeys.cs`,
> `Extensions/MemoryCacheExtensions.cs`, and the `TrackedCache<TKey, TValue>`
> base class (`Caching/TrackedCache.cs`) that every section-owned Singleton
> caching decorator below inherits. No `I*Invalidator` interface remains:
> each cache owner evicts on its own writes, and HUM0028 blocks new ones.
> Section-decorator `TrackedCache<TKey, TValue>` subclasses live beside
> their inner service in each section's own `Services/` (or `Data/`) folder —
> e.g. `CachingUserService` is `src/Sections/Humans.Users/Data/CachingUserService.cs`
> — and are resolved from their DI wiring in
> each section's own `Section.cs` (`ISection.Register`). `src/Humans.Web/Extensions/Sections/` retains only `AdminSectionExtensions` and `AuthSectionExtensions`, neither of which registers a decorator.
>
> At our small single-server scale this map is diagnostic, not gating —
> **cross-section table reads are flagged as design-rule violations per
> [`design-rules.md`, *Service ownership*](design-rules.md#service-ownership)**, but
> serve as a backlog rather than a blocker.

---


## Per-Section Maps

Each section's table/cache map lives in its own project at
`src/Sections/Humans.<Section>/Docs/data-access.md` — regenerated per-section so a change
inside one section only touches that section's file. This global file keeps only what is
genuinely cross-section: the Web platform services (no section of their own), the
cross-section analysis, the cache inventory, and the out-of-service access appendices.

---
## Web Platform Services

### AdminDatabaseDiagnosticsService (Scoped — `src/Humans.Web/Services/`)

Repository: `IAdminDatabaseDiagnosticsRepository` (`src/Humans.Web/Repositories/Admin/`, opens
`SystemDbContext`) — raw diagnostics over the database: migration-history status across every
section's `__EFMigrationsHistory*` table, Hangfire lock clearing, and the `/Debug/Database` page
(server summary, per-table sizes and scan counts, indexes, connections, settings, extensions) read
from PostgreSQL catalog and statistics views only — never a section's application tables. No owning
section, no owned application tables. No cross-section service calls, no `IMemoryCache`.

The member and admin dashboards have no orchestrator service: `/` and `/Admin` are
Shell frames whose cards are section-contributed (`ISectionChrome` slots), each card
reading through its own section's services.

---


## Cross-Section Analysis

### Tables Accessed by Multiple Sections (via repository)

**No cross-section repository-level table reads remain.** The consolidated
`IUserRepository` is the single owner of every per-user table across the
Users+Profiles section merge, so per-user email, login and profile reads are
internal reads/writes of the unified User+Profile owner, not a cross-section
violation.

This is enforced at the schema level too: cross-section EF foreign-key
constraints and navigation properties are absent from the model
entirely — a cross-section table read can no longer be expressed as an
`.Include()` even by accident; it would have to be a hand-written query
against a foreign `DbContext`, and the per-section DbContext split (see the
intro table) means that context injection isn't even available outside the
owning section's repository.

Every table is owned by exactly one repository; there are no HUM0025
`[Grandfathered]` markers left for cross-section repository reads:

| Table | Owning Section | Routed via |
|-------|----------------|--------|
| **GoogleSyncOutboxEvents** | Google | `TeamService` appends via `IGoogleSyncOutboxService` inside a `TransactionScope`. |
| **EventSettings** (`shift_event_settings`, the Shifts per-event knobs) | Shifts | `ShiftRepository`. |
| **ShiftSignups** | Shifts | `ShiftRepository`. |
| **Settings** (`settings_system_values`, `settings_events`) | Settings | Single owner `Repository`; consumers route through `ISettingsService`. `settings_events` is the app-wide event calendar every event-facing section reads (Shifts via `EventCalendarResolver`). |

### Notable Cross-Section Patterns

1. **`IUserMerge` retired most cross-section profile/identity writes; the
   merge surface lives in Users.** `AccountMergeService` and
   `DuplicateAccountService` (plus `AccountMergeRepository` and the
   `AccountMergeRequests` table) live in the Users section.
   `AccountMergeService` does not inject profile-owned repositories
   directly — it fans out over `IEnumerable<IUserMerge>`, with each
   section's service implementing `IUserMerge` to reassign its own owned
   rows. `DuplicateAccountService` is **detection-only** (no
   repository, no DB access) — it reads through `IUserService` /
   `ITeamService` / `ISystemRoleService` / `IGovernanceService` /
   `IConsentService` only, and writes one audit entry through `IAuditLogService`. The three Profiles
   repositories are collapsed into `IUserRepository`, so what looked like
   cross-section reads/writes between the Profiles and Users sections is
   internal to the unified Users+Profiles section owner.

2. **Read/write surface split (read-split interfaces).** Several sections
   now expose a budgeted cross-section read interface that external sections
   inject instead of the full service: `IUserService` (writes other sections
   need: `IUserWrite`), `ITeamService` (`ITeamWrite`), `ISystemRoleService`
   (`ISystemRoleWrite`), `IConsentService`,
   `ICampService`, `ITicketService`, `IGoogleSyncService`
   (foreign writes go through `IGoogleSyncWrite`), `ITeamResourceService`, `IFinanceService`
   (writes via `IFinanceWrite`),
   `ICampaignService` (consumed by `TicketQueryService`; writes via
   `ICampaignWrite`),
   `IEventService` (consumed by `EventsCardViewComponent`
   for the camp detail page's events card),
   `ICityPlanningService` (exposes `IsContainerPlacementOpenAsync` /
   `GetLegacyRegistrationInfoAsync` / `IsCityPlanningTeamMemberAsync` — current
   consumers are Web-layer controllers/handlers, no Application-layer
   service consumer yet), and
   Governance's `IGovernanceService`
   (no foreign writes).
   Several of these are the Singleton caching decorators re-cast
   to a narrow surface; the Governance read interfaces are plain
   read-only contracts the section's services implement directly. All keep
   the cross-section coupling minimal and `[SurfaceBudget]`-bounded.

3. **Profile reads and writes go through `IUserService`.** The unified
   User+Profile read-model sits behind `IUserService`; `ProfileEditorService`
   and `ContactFieldService` live in `Humans.Users/Services/` as
   section-internal collaborators, and `ProfileService` is a thin
   `IProfilePictureService` implementation for picture-bytes IO.

4. **Tickets ↔ Profiles email lookup.**
   `TicketRepository` does not project `UserEmail` rows directly.
   `TicketSyncService.BuildEmailLookupAsync` fans out over
   `IUserService.GetAllUserInfosAsync` and synthesises the
   verified-email → user-id map from the cached `UserInfo` slices.
   `UserEmails` is read only by the consolidated `IUserRepository`
   for `UserInfo` projection — internal to the unified Users+Profiles owner,
   not a cross-section reach.

5. **Teams ↔ Google outbox goes through the owning service.**
   `TeamService` appends `GoogleSyncOutboxEvents` via
   `IGoogleSyncOutboxService.AddAsync` / `AddRangeAsync` inside a
   `TransactionScope`, so each team mutation stays atomic with its outbox
   event without `TeamRepository` reaching into the table. The Google
   Integration section owns the table end-to-end (write surface
   `GoogleSyncOutboxService`, read/process via `IGoogleSyncOutboxRepository`).

6. **DriveActivityMonitor user fallback uses UserInfo; state via the Settings
   service.** `DriveActivityMonitorService` — the
   [Monitor](../../src/Sections/Humans.Monitor/Docs/data-access.md)
   section's own — resolves Google
   `people/{client_id}` actors through Directory first, then through a per-run
   Google provider-key -> `UserInfo` index from
   `IUserService.GetAllUserInfosAsync`. It has no repository; the
   last-run marker
   (`SettingKeys.DriveActivityMonitorLastRunAt`) is read/written
   through `ISettingsService` — a contract-compliant cross-section service
   call, not a foreign repository read.

7. **Settings' tables are owned by a single section/repository.**
   `settings_system_values` (key/value) and `settings_events` (the app-wide event
   values) are both owned by the Settings section's `Repository`; consuming
   sections route through `ISettingsService` rather than touching the tables
   from their own repository:

   | Key | Consuming section | Routed via |
   |-----|-------------------|------------|
   | `IsEmailSendingPaused` | Email | `EmailOutboxService` → `ISettingsService` |
   | `DriveActivityMonitor:LastRunAt` | Monitor | `DriveActivityMonitorService` → `ISettingsService` |
   | `Workgroups:RootDriveFolderId` | Workgroups | `WorkgroupService` → `ISettingsService` (legacy read fallback only; Workgroups owns its root folder in `workgroup_settings`) |

   New keys should be added to `SettingKeys` and accessed through
   `ISettingsService`. The first two keys move to their own sections' settings
   later; the shared key/value store is not where new per-section state belongs.

8. **Cached read-models cover almost all per-key `IMemoryCache`
   entries.** Singleton decorators inheriting `TrackedCache<TKey, TValue>`
   own the canonical projections across most sections:
   - `CachingUserService` → `UserInfo` per user (Users + Profiles
     unified read-model).
   - `CachingTeamService` → `TeamInfo` per team (replaced `ActiveTeams`).
   - `CachingShiftService` → `ShiftAdminRota` per rota (`Shifts.Rota`).
   - `CachingTicketQueryService` → `Tickets.Orders` + `Tickets.UserHoldings`.
   - `CachingCampService` → `CampInfo` per camp + settings slot.
   - `CachingCalendarService` → `CalendarEventInfo` per event.
   - `CachingEventService` → `ApprovedEventView` + category/venue/settings
     snapshots.
   - `CachingConsentService` → `UserConsentInfo` per user.
   - `CachingLegalDocumentSyncService` → `LegalDocumentInfo` per document.
   - `CachingSystemRoleService` → `SystemRoleRow` set.
   - `CachingRoleService` → `RoleInfo` per role.
   - `CachingGovernanceService` / `CachingGovernanceManagement` → tier per member, unvoted count per Board member.
   - `CachingSettingsService` → one settings snapshot (events, timezone, key/value pairs).
   - `CachingSyncSettingsService` → `SyncServiceSettingsInfo` per sync service.
   - `CachingRideshareService`, `CachingWorkgroupService`, `CachingTicketVendorService` → see the table above.
   All are surfaced on `/Debug/CacheStats` via `ICacheStats` and evicted
   by their owning decorator on its own writes (or EF
   `SaveChangesInterceptor`s for Legal / User-Identity writes) — no direct
   `IMemoryCache` coupling in the Application layer.

9. **Notification meters are computed, not queried.**
   `NotificationMeterProvider` reads no other section: each section pushes
   its own meters through `INotificationMeterContributor`, computing and
   caching the counts over its own data.

10. **HUM analyzers enforce the boundaries at compile time.** Roslyn
    analyzers ratchet the layering rules: `HUM0008` blocks any per-section
    application `DbContext` in controllers, `HUM0009` blocks one
    in Application-layer services that don't implement `IRepository`
    (matching "any application DbContext" generically, not one named type).
    See [`code-analysis.md`](code-analysis.md) for the full analyzer list.

11. **Provider-based fan-out for derived data.** `IEarlyEntryService`
    aggregates per-user grants over `IEnumerable<IEarlyEntryProvider>`
    implementations (currently Camps, Shifts, and Teams).
    `IUserMerge`,
    `IUserDataContributor`, and `IMailerLiteAudience` use the same
    enumerable-injection pattern. This keeps the orchestrator
    section-agnostic; new contributors register a single service
    interface in their section's DI extension.

12. **Surveys section uses cross-section read-split surfaces exclusively.**
    `SurveyService` fans out over `ITeamService`,
    `IUserService`, `ITicketService`, `IShiftView`, `IGovernanceService` and
    `IConsentService` for
    audience resolution and display-name stitching — never a foreign
    repository. `IGoogleTranslationService` (Google section)
    is the translation bridge for the admin pre-fill helper. No
    cross-section table reads. There is no public `ISurveyService` contract — no other
    section consumes one; the section's only outbound service contract is
    `ISurveyAnalysisRead` (Backdoor's machine API).

13. **ICalFeed is a pure fan-out orchestrator.** `ICalFeedService`
    owns no repository and touches no table directly. Token validation
    routes through Calendar's own `ICalendarFeedTokenService`
    (`CalendarFeedTokens`); `IUserService.GetUserInfoAsync` is only the
    missing/merged-user guard.
    Shift and Event items are contributed by `ShiftSignupService` and
    `EventService` respectively, each reading their own owned tables through
    their own repositories — `ShiftsDbContext` for Shifts,
    `EventGuideDbContext` for Events. The sequential (non-parallel) fan-out
    pattern mirrors `GdprService` and `EarlyEntryService`: each
    contributor uses its own DbContext instance. EF forbids concurrent
    operations against the same instance, not independent contexts;
    sequential iteration is a consistency and simplicity choice.

14. **Gate composes cached cross-section reads and never touches a foreign
    table.** `GateService` resolves a scanned barcode by filtering
    the cached `ITicketService.GetTicketOrdersAsync` projection in
    memory (no new interface method), checks early entry via
    `IEarlyEntryService`, looks up checkout-issued tickets via
    `ITicketGateLookup`, and searches people via `IUserService`; supervisor
    overrides verify the shared `Gate:SupervisorPin`. All are
    contract-compliant service-interface calls.
    Its one cross-section **write** — projecting an admit onto the guest's
    participation record as `Attended` — goes through the
    owning `ITicketWrite.RecordParticipationAsync` (Tickets), so no
    design-rule violation. `IGateRepository` reads/writes only the two
    Gate-owned tables. The section deliberately has **no caching
    decorator**: admission verdicts must be live.

15. **The per-section DbContext split is complete — "one
    table, one repository" is a compile/schema-enforced boundary for
    every table-owning section, with no shared context left.** Every section
    context (see the full DbContext table in the intro Methodology block
    above) maps **only** its own section's tables via explicit
    `ApplyConfiguration` calls (no assembly scanning), so a section's
    repository cannot accidentally `Set<T>()` a foreign table without
    first injecting that section's `IDbContextFactory<T>` — a conspicuous,
    reviewable change. Combined with the cross-section FK and nav-property
    removal (point 1 above), the boundary is enforced at the schema level
    too, not just at the DI-injection level. The only table-owning context
    without a per-section owner is `SystemDbContext` (`DataProtectionKeys`,
    framework-only, no owning Application section). Every
    context points at the same physical database/connection — this is a
    code-side EF model partition, not a database migration — and each
    context has its own `__EFMigrationsHistory_<Section>` table
    except `UsersDbContext`, which carries forward the original
    unsuffixed `__EFMigrationsHistory` (dropping the old table name is a
    pending cleanup).

16. **Backdoor is a key-authed machine API, not a table consumer.** The
    `/api/backdoor/*` controllers are thin orchestrators: each calls exactly
    one other section's read/triage contracts interface —
    `IAgentTranscriptRead` (Agent), `IIssueTriage` (Issues),
    `ISurveyAnalysisRead` (Surveys) — and formats the result.
    Backdoor's own services touch only its own repositories:
    `IBackdoorApiKeyRepository` (`backdoor_api_keys`) and `IBackdoorOAuthRepository`
    (`backdoor_oauth_connections`, `backdoor_oauth_tokens`). The four consumed
    interfaces exist solely for the Backdoor API and carry no other
    caller, so their `###` headings live in the owning section's own
    `Docs/data-access.md`, not here.

---


## Cache Inventory

### All Cache Keys

Sourced from `src/Humans.Base/Caching/CacheKeys.cs` and
`src/Humans.Base/Extensions/MemoryCacheExtensions.cs`. TTL/type
classification mirrors `CacheKeys.Metadata` (surfaced on the Admin
`/Debug/CacheStats` page). Note: most section projections are
`TrackedCache` dictionaries (not `IMemoryCache` keys) and are listed
separately below the key table.

| Key | TTL | Type | Populated By | Invalidated By |
|-----|-----|------|-------------|----------------|
| `Legal:{slug}` | 1 hr | Per-Entity | LegalDocumentService (GitHub-source read-through) | LegalDocumentService |
| `CampContactRateLimit:{userId}:{campId}` | 10 min | Rate Limit | CampContactService | CampContactService |
| `magic_link_used:{tokenDigest}` | 15 min | Rate Limit | SignInLinkRateLimiter (`Humans.Auth`) | SignInLinkRateLimiter |
| `magic_link_signup:{normalizedEmail}` | 60 sec | Rate Limit | SignInLinkRateLimiter (`Humans.Auth`) | SignInLinkRateLimiter |
| `GateSignInFailures:{source}` | 1 min window | Rate Limit | GateSignInThrottle (Web) | GateSignInThrottle (reset on success) |
| `GatePinFailures:{key}` | 15 min lockout after 5 failures | Rate Limit | GatePinThrottle (`Humans.Gate`) | GatePinThrottle (only a correct PIN clears it) |
| `tickets:rules:{folder}` | 10 min (1 min after a failed read) | Per-Entity | GitHubTicketRulesSource (`Humans.Tickets`) | expiry, or a forced refresh |
| `guide:{stem}` | `CacheTtlHours` (min 1 hr) | Per-Entity | GuideContentService (`Humans.Guide`) | expiry |
| `agent:preload`, `agent:section:{key}`, `agent:feature:index`, `agent:feature:{stem}`, `agent:community-faq:index`, `agent:community-faq:doc:{stem}` | held until restart | Static | Agent preload readers (`Humans.Agent/Services/Preload/`) | `AgentPreloadCorpusBuilder` rebuild replaces `agent:preload` |

> Of the keys above, only `CampContactRateLimit`, `Legal` and `magic_link_*` are declared in `CacheKeys.cs`
> (which also holds `SepaStuckBankLines`, the Finance tracked-cache entry key).
> The `Gate*`, `tickets:rules`, `guide` and `agent` keys are owned by the helper that sets them
> (`GateSignInThrottle` in `src/Humans.Web/Services/`, `GatePinThrottle` in
> `src/Sections/Humans.Gate/Services/Stores/`) and have no `CacheKeys.Metadata` entry.
> `CacheKeys.Metadata` still lists a `NavBadge` prefix that no code sets.

### Section Decorator Caches (`TrackedCache`, not `IMemoryCache`)

| Cache | Section | Key | Type | Populated By | Invalidated By |
|-------|---------|-----|------|-------------|----------------|
| `TrackedCache<Guid, UserInfo>` | Users (+Profiles) | `User.UserInfo` | Per-User | CachingUserService warmup + lazy load | own write pass-throughs + section-internal `IUserInfoSliceRefresher` (`UserInfoSaveChangesInterceptor`, Users' own services) |
| `TrackedCache<Guid, TeamReadSnapshot>` | Teams | `Team.TeamInfo` | Per-Entity | CachingTeamService warmup + lazy load | own writes, `IUserMerge`, GDPR erasure; member display data resolves live from Users |
| `TrackedCache<Guid, ShiftAdminRota>` | Shifts | `Shifts.Rota` | Per-Entity | CachingShiftService warmup | reload after every rota, shift or signup write; user-wide writes, merge, erasure and event deletion reload every rota |
| `TrackedCache<Guid, TicketOrderInfo>` | Tickets | `Tickets.Orders` | Per-Entity | CachingTicketQueryService warmup + lazy load | own write pass-throughs (clear-all on sync, transfer, contact import, erasure, merge) |
| `TrackedCache<Guid, CachedUserTicketHoldings>` | Tickets | `Tickets.UserHoldings` | Per-User (5-min freshness in value) | CachingTicketQueryService lazy load | own write pass-throughs (both users on merge; clear-all otherwise) |
| `TrackedCache<Guid, CampInfo>` + settings slot | Camps | `Camp.CampInfo` | Per-Entity / Static | CachingCampService warmup + lazy load | own writes, role writes, merge, GDPR erasure (`RefreshAll`) |
| `TrackedCache<Guid, RoleInfo>` | Roles | `Roles.Role` | Per-Entity | CachingRoleService warmup | full `Clear()` after every write, merge and GDPR erasure |
| `TrackedCache<Guid, CalendarEventInfo>` | Calendar | `Calendar.Event` | Per-Entity | CachingCalendarService warmup + lazy load | per-event `ReplaceAsync` after delegated write |
| `TrackedCache<Guid, ApprovedEventView>` + category/venue/settings snapshots | Events | `Event.ApprovedEventView` | Per-Entity / Static | CachingEventService warmup + lazy load | inline per write |
| `TrackedCache<Guid, UserConsentInfo>` | Consent | `Consent.UserConsentInfo` | Per-User | CachingConsentService lazy load | synchronous per-user evict on submit; merge reloads via `UserInfo.AllUserIds` |
| `TrackedCache<Guid, ActiveRequiredLegalDocumentSnapshot>` | Legal | `Legal.LegalDocumentInfo` | Per-Entity | CachingLegalDocumentSyncService warmup + lazy load | `CachingLegalDocumentSyncService.InvalidateAll` (called directly by `LegalDocumentSyncService` after each write) |
| `TrackedCache<Guid, SystemRoleRow>` | Auth | `Auth.SystemRoleRow` | Per-Entity | CachingSystemRoleService warmup + lazy load | wholesale `Clear()` by the inner `SystemRoleService` after each repository write |
| `TrackedCache<Guid, RideshareSnapshot>` | Rideshare | `Rideshare.Snapshot` | Per-Event | CachingRideshareService lazy load | full `Clear()` after every delegated write |
| `TrackedCache<byte, IReadOnlyList<WorkgroupInfo>>` | Workgroups | `Workgroups.Register` | Single entry | CachingWorkgroupService lazy load | full `Clear()` after every delegated write |
| `TrackedCache<string, CachedVendorEventSummary>` | Tickets | `Tickets.VendorEventSummary` | Per-Entity (15-min freshness in value) | CachingTicketVendorService lazy load | own `GetOrdersAsync` pass-through (per event, after a successful pull) |
| `TrackedCache<string, Dictionary<string, int>>` | Finance | `Finance.SepaStuckBankLines` | Single entry | Finance `Service` sweep | Finance `Service` (cleared when no line is stuck) |
| `TrackedCache<Guid, MembershipTier>` | Governance | `Governance.MembershipTiers` | Per-User | CachingGovernanceService lazy load | full `Clear()` by `MembershipTierService` (expiry, merge) and `ApplicationDecisionService` (tier grant) |
| `TrackedCache<Guid, int>` | Governance | `Governance.UnvotedApplicationCounts` | Per-User | CachingGovernanceManagement lazy load | `ApplicationDecisionService`: full `Clear()` on submit, withdraw, decision and merge; per-voter evict on a Board vote |
| `TrackedCache<int, SettingsSnapshot>` | Settings | `Settings.Events` | Single entry | CachingSettingsService warmup | `ReloadAsync` by the inner `Service` after each write |
| `TrackedCache<SyncServiceType, SyncServiceSettingsInfo>` | Google | `Google.SyncServiceSettings` | Per-Entity | CachingSyncSettingsService warmup | full `Clear()` after each mode update |

### Cache Issues / Notes

1. **The voting nav badge is a tracked cache.** `Governance.UnvotedApplicationCounts` on
   `CachingGovernanceManagement` holds each Board member's unvoted count.
   Notifications reads unread recipient counts and Issues reads actionable counts directly, without badge caches.

2. **Ticket user holdings are tracked, not `IMemoryCache` keys.**
   `CachingTicketQueryService` keeps user holdings in `Tickets.UserHoldings`,
   a `TrackedCache` keyed by user id. Transfer, contact import, account merge,
   and full ticket sync paths clear the affected tracked entries in the
   decorator's own write pass-throughs; stale entries also reload after the 5-minute
   freshness deadline stored in the tracked value.

3. **Caching decorators live beside their inner service in each section's
   own project**, not in a shared Infrastructure layer. Every decorator
   listed above lives in its owning section's `Services/` (or, for Users,
   `Data/`) folder. They are transparent
   decorators over an inner Scoped service (registered keyed
   `"user-inner"`, `"team-inner"`, `"shift-inner"`,
   `"ticket-query-inner"`, `"camp-inner"`, `"calendar-inner"`,
   `"event-inner"`, `"system-role-inner"`, `"roles-inner"`, `"governance-inner"`,
   `"governance-management-inner"`, `"settings-inner"`, `"legal-document-sync-inner"`,
   `"consent-inner"`, `"rideshare-inner"`, `"workgroups-inner"`, `"sync-settings-inner"`,
   `"ticket-vendor-inner"`) and inherit
   `TrackedCache<TKey, TValue>` (`src/Humans.Base/Caching/TrackedCache.cs`)
   rather than using `IMemoryCache` for their projection state.

---


## Appendix A: Out-of-Service Database Access

Controllers and view components that inject a `DbContext` or
repositories directly, bypassing the service layer.

### Controllers

None. Every write (`User`/`Profile`/`UserEmail`,
system-team membership, dev barrio camp/season/lead via `ICampSeeding` /
`ICampRoleSeeding`, city-planning team, role assignments, contact fields)
goes through the owning section's service interface per design-rules.md, *Service ownership*.
`DevLoginController` injects `IUserSignInService`,
`IUserEmailService`, `ISystemRoleService`, and `DevPersonaSeeder`
(`src/Sections/Humans.Development/Services/DevPersonaSeeder.cs`, which
itself owns no DbContext). `AdminController`'s direct DB reads go behind
`IAdminDatabaseDiagnosticsService`. All web
controllers (Email, Google, Profile, Board, Budget, CampAdmin, Guest,
Unsubscribe, TeamAdmin, ShiftAdmin, Calendar, Issues, Tickets,
Finance, DevLogin, etc.) go entirely through service interfaces.

### View Components (cache populators)

No view component populates a cache; all read via owning services.

### Background Jobs

Every recurring job lives in its owning section's `Jobs/` folder. Only
the DI registration and the roll-call entry are Shell's, because
`UseHumansRecurringJobs` names each job by concrete type. Mutation-heavy
logic funnels into services even from jobs
(e.g. `CleanupNotificationsJob` calls `INotificationRepository` via
`NotificationService`; `LegalDocumentSyncService` runs via Hangfire and
goes through its own repository). Specific jobs and their tables vary;
treat each as an audit item per the caching-pattern carve-outs.

---


## Appendix B: Out-of-Service Cache Access

Controllers and components that touch `IMemoryCache` directly.

| Controller / Component | Cache Operation | Key |
|------------------------|-----------------|-----|
| **GateSignInThrottle** (Web infrastructure, used by the gate-terminal sign-in) | TryGetValue / Set / Remove | `GateSignInFailures:{source}` |
| **GatePinThrottle** (`Humans.Gate/Services/Stores/`; used by `GateService` for the supervisor PIN) | TryGetValue / Set / Remove | `GatePinFailures:{key}` |

The caching-pattern work continues to push cache populators into the owning service
behind transparent decorators. No view component injects `IMemoryCache`; the voting nav
badge count is the `Governance.UnvotedApplicationCounts` tracked cache.
