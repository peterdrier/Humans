# Freshness sweep: 2026-11-29

**Mode:** diff (run on request, outside the Wednesday slot)
**Previous anchor:** `48eb2e5b`
**New anchor:** `42e6082e` (upstream/main)
**Worktree base:** `origin/main` @ `6423c22b` (frozen at start; contains upstream/main)
**Diff window:** 516 commits, 4,958 files over three weeks (the 2026-11-18 run never started and the 2026-11-25 run skipped at 18 open PRs). Big themes: AuditLog renamed to Audit (subject/target), Roles and Permissions sections, Governance bodies replacing system teams, the org time-zone setting replacing hard-coded Madrid, the sign-in link rename, 2027 ticket checkout, Tasks, high contrast, IIssueQueueOwner and ApiClientBase moving into Base. 165 marked editorial docs and every mechanical entry were dirty.

**Result:** 111 editorial docs and 7 mechanical entries updated. `diff-mode.sh` passes 17/17; `run-all.sh` passes 8/9 (`dev-stats` fails only because this container's local `main` ref is stale; against `origin/main` the 2026-11-28 row is current).

## Updated automatically

- `reforge-history`: 16 days appended.
- `dev-stats`: 25 days appended (2 days used the regex fallback for class counts).
- `dependency-graph`: regenerated, no change.
- `service-data-access-map`: 12 missing service headings added; new Permissions and Roles maps; stale BudgetReader dropped; repo deps fixed; DbContext table rollup re-resolved (incl. DevelopmentDbContext); cache inventory rebuilt.
- `guid-reservations`: No change: table matches source (blocks 0000-0004, 0010, 0026).
- `docs-readme-index`: Added 9 missing rows (BoxOffice, HiEvents, Pretix invariants; Backdoor MCP, Stripe mirror, Tasks, Ticket checkout + design record, ticket delivery), repointed sign-in-link-auth, removed deleted Gate spec row.
- `about-page-packages`: OpenIddict.AspNetCore replaced by the six OpenIddict 7.9.0 packages Backdoor references; QRCoder 1.8.1 to 1.9.0.
- `authorization-inventory`: new maps for BoxOffice, HiEvents, Pretix, Roles, Tasks, Permissions; new Tickets controllers; drifted rows fixed in Users, Store, Teams, Agent, Development, Holded, Rideshare; global AuthorizeAsync call-site table and view-map line numbers rebuilt; Roles/Tasks/EarlyEntry policies and roles added.
- `code-analysis-suppressions`: checked, no change.

## Editorial drift fixed

- `docs/sections/admin-shell.md`: Sidebar groups and role matrix updated to current nav (Consent review queue, Tasks group, RolesAdmin/TasksAdmin, 18 admin roles, Pre-Approvals label, Development non-prod gate, audit.total tile, High contrast card).
- `src/Humans.Base/Docs/Base.md`: Audit/ and FAQ folder names; added Issues/, Demo/, Http/, SectionBase, SectionRepository, SectionDesignTimeDbContextFactory, ApiControllerBase, Owner, IOrgTimeZone, search/retention seams, _HighContrast partial.
- `src/Humans.Web/Docs/Shell.md`: _HighContrast chrome partial; IIssueQueueOwner in Base Issues/; ISearchContributor seam.
- `docs/architecture/roslyn-analysis.md`: Rule count 29 -> 34 (HUM0042-46), next id HUM0047, analyzers attach to test projects with Architecture category off.
- `docs/architecture/code-review-rules.md`: Removed nonexistent CachingConsentService.InvalidateUser reference; IInvalidator family at zero.
- `docs/architecture/conventions.md`: Added CellFormat.Human to list-table formats.
- `docs/seed-data.md`: Added TicketSettingsConfiguration HasData row; Development nav gate argument is environmentGate.
- `docs/features/global/background-jobs.md`: New ticket, Stripe and Backdoor jobs; Google sync settings at /Settings#google-sync; Hangfire Admin+Board; deletion job holds ticket takers; SectionBase sample.
- `docs/features/global/gdpr-export.md`: RoleAssignments->SystemRoles, CachingShiftService, RefusalReason->Outcome; added BoardPosition, AuditTemporary, BackdoorConnections, VolunteerBuildStatuses, HoldedCreditorContacts, four TicketCheckout slices.
- `docs/features/global/preapprovals.md`: Table prefix preapproval_; management FinanceAdmin/Admin, Board read-only.
- `docs/features/global/workgroup-budget.md`: IHoldedClient -> IHoldedService.
- `docs/features/global/section-activation.md`: Startup reports dependency breaches (Error log + /Debug/Sections) instead of refusing to boot; SectionBase sample.
- `docs/features/global/administration.md`: audit.total/Audit tile; High contrast card; RolesAdmin/TasksAdmin rows; no breadcrumb.
- `docs/guide/Admin.md`: No breadcrumb; temporary audit entries expire per /Settings#retention.
- `docs/guide/Tickets.md`: Ticket card links to Humans buy page and /Tickets/Buy/Mine while sales open; scheduled sync is a /Settings switch, off by default; post-event hold noted.
- `src/Sections/Humans.Tickets/Docs/features/event-participation.md`: Attended no longer irreversible: gate-undo transition (ITicketWrite.UndoCheckInAsync, Attended -> Ticketed).
- `src/Sections/Humans.Tickets/Docs/features/ticket-vendor-integration.md`: Removed POST /check_ins gate-admit mirror (CreateCheckInAsync dropped from port).
- `src/Sections/Humans.Tickets/Docs/Tickets.md`: Audit-action list completed (settings, erasure, 2027 checkout); added /Tickets/ScheduledSync and /Tickets/PostEventHold routes.
- `src/Sections/Humans.Backdoor/Docs/Backdoor.md`: Key-handling POSTs check own key or AdminOnly imperatively, not a per-POST AdminOnly attribute.
- `src/Sections/Humans.Development/Docs/Development.md`: Dropped Shifts/Settings deps of the removed dashboard seeder; added IAccountDeletionService; owning services now two seeders plus demo runner.
- `docs/guide/Governance.md`: Approval/lapse via Colaboradores/Asociados bodies (Google group, files), not system teams; Board seats on /Governance/Board; RolesAdmin/TasksAdmin.
- `src/Sections/Humans.Governance/Docs/features/asociado-applications.md`: Approval puts member on the body; body sync replaces team sync.
- `src/Sections/Humans.Governance/Docs/features/membership-tiers.md`: Approval no longer writes state history; Board role holder's badge shows Board.
- `src/Sections/Humans.Governance/Docs/features/board-voting.md`: Finalize writes no history; approval syncs body group and files.
- `src/Sections/Humans.Governance/Docs/features/assembly-votes.md`: governance_assembly_* tables; org time-zone setting, not Europe/Madrid; no Votes top-nav entry.
- `src/Sections/Humans.Governance/Docs/Governance.md`: Removed deleted membership-calculator invariants (moved to Consent); org time zone, table names, body sync; body-links/body-files/board-positions tables.
- `src/Sections/Humans.Notifications/Docs/Notifications.md`: Contracts list includes public INotificationMeterContributor and NotificationMeter.
- `src/Sections/Humans.Notifications/Docs/features/notification-inbox.md`: SendAsync on INotificationEmitter; only SendToRoleAsync on INotificationService; removed cached meter counts.
- `src/Sections/Humans.Notifications/Docs/features/notification-board.md`: Meters contributed by sections; consent rows owned by Consent.
- `src/Sections/Humans.Campaigns/Docs/Campaigns.md`: GetGrantsForUserAsync on internal ICampaignManagement; AuditLog dependency renamed Audit.
- `src/Sections/Humans.Google/Docs/Google.md`: Dropped leftover helper-delegation prose; Base Truncate, CachingSyncSettingsService, IWorkspaceIdentityManagement drive-email methods, vc:human settings updater.
- `src/Sections/Humans.Google/Docs/features/workspace-account-provisioning.md`: ProvisionAccountAsync returns Task; WorkspaceCredentials email signature takes userId first.
- `src/Sections/Humans.Google/Docs/features/google-integration.md`: Coordinator resource management via Google.ManageResources; GroupSettingsPolicy.BuildExpected; LookUpDriveLinkAsync; Workgroups group source.
- `src/Sections/Humans.Calendar/Docs/Calendar.md`: Viewer zone falls back to IOrgTimeZone; removed hard-coded CanEdit; audit targetType constant; Users seams in Base.
- `src/Sections/Humans.Calendar/Docs/features/community-calendar.md`: Madrid fallbacks replaced by IOrgTimeZone; relatedEntityId -> targetId.
- `src/Sections/Humans.MailerLite/Docs/features/audience-debug-screen.md`: Reads from in-memory snapshot refreshed by POST /MailerLite/Admin/Refresh.
- `src/Sections/Humans.Pleo/Docs/Pleo.md`: PleoTextBounds -> Base Truncate; settled window uses org-zone dates.
- `src/Sections/Humans.Permissions/Docs/Permissions.md`: Tasks declares and checks Tasks.Manage.
- `docs/guide/Profiles.md`: Pending-consents banner replaces pending-tier banner; no tier card on edit page.
- `src/Sections/Humans.Users/Docs/Users.md`: DeletionHeldForTicket/MedicalConditionsRevealed audit actions; Email Problems merge links to Account Merges; OAuth UnlinkAsync.
- `src/Sections/Humans.Users/Docs/features/profile-pictures-birthdays.md`: Picture cache 1y immutable with v, else 1h; reads use cached UserInfo.ProfilePictureUrl.
- `src/Sections/Humans.Users/Docs/features/contact-accounts.md`: Contacts get a verified UserEmail row; index filter ExternalSourceId IS NOT NULL.
- `src/Sections/Humans.Users/Docs/features/email-flag-violations-remediation.md`: Admin ClearPrimary only on N>1 violations.
- `src/Sections/Humans.Users/Docs/features/preferred-email.md`: Verification is 1h Data Protection link merging on conflict; primary demoted before removal; Google column.
- `src/Sections/Humans.Users/Docs/features/user-search-overhaul.md`: Name match reads UserInfo.BurnerName, no DisplayName fallback.
- `src/Sections/Humans.Users/Docs/features/profiles.md`: Names live on User; edit page has three cards, no tier card.
- `src/Sections/Humans.Users/Docs/features/contact-fields.md`: ContactField.UserId non-nullable.
- `src/Sections/Humans.Users/Docs/features/profile-search-detail.md`: Per-result email/contact/avatar from cached UserInfo.
- `docs/guide/Expenses.md`: Withdraw only while waiting or coordinator-endorsed.
- `src/Sections/Humans.Expenses/Docs/Expenses.md`: Claimable preapprovals via PreapprovalGrantQueries.ListClaimableAsync over AllUserIds.
- `src/Sections/Humans.Surveys/Docs/Surveys.md`: SurveyQuestion.Comment (SurveyCommentSettings jsonb).
- `docs/guide/Onboarding.md`: Sign-in link wording; removed gone tier card; Shifts Admin no longer has review-queue access.
- `src/Sections/Humans.Onboarding/Docs/Onboarding.md`: Backdoor key requests skip gates via [AllowAnonymous]; sign-in link; IIssueQueueOwner in Base.
- `src/Sections/Humans.Onboarding/Docs/features/volunteer-status.md`: Backdoor key requests pass the filter via [AllowAnonymous].
- `src/Sections/Humans.Onboarding/Docs/features/onboarding-pipeline.md`: Removed the one-shot tier card (members apply from Governance pages); sign-in link.
- `docs/guide/Camps.md`: 'Show lead positions' is admin-only; per-event registration info on Settings Barrios tab.
- `src/Sections/Humans.Camps/Docs/Camps.md`: CampSettings legacy columns dropped; drill-downs and Compliance admit Board; RegistrationInfo route, CampRegistrationInfoUpdated audit, camp_event_settings table.
- `src/Sections/Humans.Camps/Docs/features/Camps-feature.md`: Lead-positions toggle on CampsPolicies.Read; compliance matrix keyed by event, admits Board; registration-info criterion.
- `src/Sections/Humans.Scanner/Docs/Scanner.md`: IIssueQueueOwner from Base (Issues reference gone); added Tickets Section.cs trigger (ScannerAccess/GateAdmit registered there).
- `src/Sections/Humans.Scanner/Docs/features/gate-terminal-login.md`: Added Tickets Section.cs trigger (ScannerAccess/GateAdmit registered there).
- `src/Sections/Humans.Shifts/Docs/Shifts.md`: CachingShiftService is the IUserMerge/IUserDataContributor; MergeAsync; dropped VEP columns and dashboard cache; EventParticipation is Tickets'; Cantina owns dietary banner; EarlyEntryClose is Settings'.
- `src/Sections/Humans.Shifts/Docs/features/coordinator-roles.md`: ShiftsAdmin has no consent review queue access.
- `src/Sections/Humans.Shifts/Docs/features/department-coverage-pies.md`: Fixed dead Shifts.md anchor.
- `src/Sections/Humans.Shifts/Docs/features/shift-management.md`: Dashboard memo removed; sub-period starts on /Settings#shifts; no legacy calendar columns; admin detail /Users/Admin/{id}.
- `src/Sections/Humans.Shifts/Docs/features/post-event-stats.md`: GetShiftPeriod takes IEventSettingsInfo.
- `src/Sections/Humans.Shifts/Docs/features/workload-dashboard.md`: Reads IShiftRotaRows.
- `src/Sections/Humans.Shifts/Docs/features/email-a-rota.md`: AuditLog -> Audit.
- `src/Sections/Humans.Audit/Docs/Audit.md`: vc:audit-log subject-*/include-targets attributes; /Audit/Actions route; 'Audit entries' tile; SubjectId/TargetId; Budget consumer (BudgetChanged temporary).
- `src/Sections/Humans.Audit/Docs/features/audit-log.md`: /Budget/Admin/Changes is FinancePolicies.Read over BudgetChanged entries.
- `src/Sections/Humans.Roles/Docs/Roles.md`: Tests line adds RolesControllerTests.
- `src/Sections/Humans.HiEvents/Docs/HiEvents.md`: EraseEventPersonalDataAsync documented as no-op.
- `src/Sections/Humans.Store/Docs/Store.md`: (orchestrator) audit-log attribute include-related -> include-targets.
- `docs/guide/Store.md`: Bank transfers, write-offs, Stripe refund check, product/Map accounts and Team transfers pages, kept deposits at 21%, Holded email after issuance.
- `src/Sections/Humans.Store/Docs/features/Store-feature.md`: RecordFinancePayment; bank transfer and write-off built; pending refunds count toward balance; Permissions/Budget/Finance deps.
- `src/Sections/Humans.Store/Docs/Store.md`: StoreSettingsUpdated audit; Holded doc reads on IHoldedService; public surface DTOs and constants; IPermissionService; bank transfers live.
- `docs/guide/Budget.md`: Edit budget permission replaces team coordination; changes kept one season; Holded/SEPA links in Finance nav.
- `src/Sections/Humans.Budget/Docs/Budget.md`: BudgetReader and BudgetYearManagement folded into BudgetService; IIssueQueueOwner in Base; Audit label.
- `src/Sections/Humans.Budget/Docs/features/Budget-feature.md`: Budget.Edit via IPermissionService; BudgetChanged on Audit temporary side; CashFlow from /Finance only.
- `src/Sections/Humans.Holded/Docs/Holded.md`: Base-address validation shared via ApiClientBase.
- `src/Sections/Humans.Holded/Docs/Holded-connector.md`: HoldedTransport derives from ApiClientBase; added its trigger.
- `src/Sections/Humans.TicketTailor/Docs/TicketTailor.md`: Base dependency includes ApiClientBase; added its trigger.
- `docs/guide/Teams.md`: System teams are Volunteers/Coordinators/Barrio Leads (Governance owns Board/Asociados/Colaboradores); sync list; Retire plus Admin-only Erase members; early-entry grants per event.
- `src/Sections/Humans.Teams/Docs/Teams.md`: Audit label; Governance.Contracts reference unused; erase-retired-team-members admin action.
- `src/Sections/Humans.Teams/Docs/features/Teams-feature.md`: Board/Asociados/Colaboradores no longer Teams system teams.
- `src/Sections/Humans.Email/Docs/features/communication-preferences.md`: 400 for locked category; 401 for merged-away or erased account.
- `src/Sections/Humans.Email/Docs/Email.md`: PreferenceUpdateOutcome.Locked; Audit label; nine Email_Outbox_* keys.
- `src/Sections/Humans.Settings/Docs/Settings.md`: Dropped dead CachingShiftViewService trigger (view cache removed, Shifts no longer listens); removed Development IEventSettingsSeeding row; Audit label.
- `docs/guide/YourData.md`: Ticket hold covers any unfinished event; a later ticket pushes the erase date out.
- `src/Sections/Humans.Events/Docs/Events.md`: Camps read via GetCampsForEventAsync; EventVenue Name 120 / Description 500; EventModerationAction.
- `docs/guide/CityPlanning.md`: Registration-page markdown per event on /Settings#barrios; polygon history expires after retention.
- `src/Sections/Humans.CityPlanning/Docs/CityPlanning.md`: Dropped unused ICampService.GetSettingsAsync; Audit; IIssueQueueOwner in Base; hub mapped via ISectionEndpoints.
- `src/Sections/Humans.Workgroups/Docs/Workgroups.md`: Removed refs to deleted partial files; subject/target audit wording; WorkgroupGoogleGroupSet; Drive root readers from ISystemRoleService.
- `src/Sections/Humans.Tasks/Docs/Tasks.md`: Audit wording: subject TaskItem, person is target.
- `docs/guide/SigningIn.md`: 'Send me a sign-in link' button; sign-in link wording.
- `src/Sections/Humans.Auth/Docs/Auth.md`: RoleAssignment -> SystemRole; VerifySignInTokenAsync returns SignInLinkFailure?; SignInLinkPreview; no Backdoor filter case; TeamPermissionRequirements via PermissionHandler.
- `src/Sections/Humans.Auth/Docs/features/authentication.md`: SystemRole; Backdoor passes gates via [AllowAnonymous]; NameRequiredFilter exemptions.
- `src/Sections/Humans.Auth/Docs/features/sign-in-link-auth.md`: Sign-in link naming; button label, email subject, return type.
- `src/Sections/Humans.Agent/Docs/features/Agent-feature.md`: No handoffs-only filter on /Agent/Conversations; balance panel always unavailable; fallback outcome 'failed'.
- `src/Sections/Humans.Agent/Docs/Agent.md`: Outcome 'failed'; Anthropic SDK 13.10.0; 'consented user' -> 'active user' (no consent gate).
- `src/Sections/Humans.Cantina/Docs/features/dietary-nudge.md`: Cantina owns the /Shifts banner; save/decline refuse missing or tombstoned accounts.
- `src/Sections/Humans.Cantina/Docs/features/daily-roster.md`: Day totals from DailyMatrixDto; BurnerName only from User.
- `src/Sections/Humans.Cantina/Docs/Cantina.md`: Banner is Cantina's; references Shifts project; IUserMerge in Base; MedicalConditions not cached.
- `src/Sections/Humans.Preapprovals/Docs/Preapprovals.md`: ClaimBy in org time zone.
- `src/Sections/Humans.Monitor/Docs/features/drive-activity-monitoring.md`: EntityId -> SubjectId; JobName field.
- `src/Sections/Humans.Monitor/Docs/Monitor.md`: AuditLog -> Audit.
- `docs/guide/LegalAndConsent.md`: Review queue is Consent Admin/Board/Admin only; Coordinator -> Consent Admin.
- `src/Sections/Humans.Consent/Docs/Consent.md`: Owns consent-deadline audience (moved from Governance); consent_* tables; policies in Consent's Section; ConsentReviewNeeded retired for the meter; Consent Admin; stripped history aside.
- `src/Sections/Humans.Issues/Docs/features/issues-system.md`: Out-of-reach mutations return not-found; only thread reads throw.
- `src/Sections/Humans.Grants/Docs/features/grants.md`: Tickets prices tickets from active grants.
- `src/Sections/Humans.Grants/Docs/Grants.md`: IGrantService (GetActiveGrantsAsync, GetProgramSummariesAsync) read by Tickets.
- `src/Sections/Humans.Containers/Docs/Containers.md`: Active-event year from ISettingsService.GetActiveEventSettings; Settings dependency.

## Dead trigger globs

### Repaired

- `docs/guide/Shifts.md`: `src/Sections/Humans.Shifts/Contracts/ShiftSignupsViewComponent.cs` → `src/Sections/Humans.Shifts/ViewComponents/ShiftSignupsViewComponent.cs`
- `docs/guide/Google.md`: `src/Sections/Humans.Google/Contracts/GoogleResource.cs` → `src/Sections/Humans.Google/GoogleResource.cs`
- `docs/guide/Google.md`: `src/Sections/Humans.Google/Contracts/SyncServiceSettings.cs` → `src/Sections/Humans.Google/Domain/SyncServiceSettings.cs`
- `docs/guide/Governance.md`: `src/Sections/Humans.Auth/Domain/RoleAssignment.cs` → `src/Sections/Humans.Roles/Domain/RoleAssignment.cs`
- `src/Sections/Humans.Scanner/Docs/Scanner.md`: `src/Sections/Humans.Issues/Contracts/IIssueQueueOwner.cs` → `src/Humans.Base/Issues/IIssueQueueOwner.cs`
- `src/Sections/Humans.Shifts/Docs/features/shift-management.md`: `src/Sections/Humans.Shifts/Contracts/ShiftSignupsViewComponent.cs` → `src/Sections/Humans.Shifts/ViewComponents/ShiftSignupsViewComponent.cs`
- `src/Sections/Humans.Auth/Docs/features/authentication.md`: `src/Sections/Humans.Auth/Domain/RoleAssignment.cs` → `src/Sections/Humans.Roles/Domain/RoleAssignment.cs`
- `src/Sections/Humans.Google/Docs/features/google-integration.md`: `src/Sections/Humans.Google/Contracts/SyncServiceSettings.cs` → `src/Sections/Humans.Google/Domain/SyncServiceSettings.cs`

### Unresolved

- `src/Sections/Humans.Settings/Docs/Settings.md`: `src/Sections/Humans.Shifts/Services/CachingShiftViewService.cs`. Force-included; the drift-fix dropped it (the Shifts view cache and its settings listener are gone).

Triggers also added: `src/Sections/Humans.Tickets/Section.cs` to Scanner.md and gate-terminal-login.md; `src/Humans.Base/Http/ApiClientBase.cs` to Holded-connector.md and TicketTailor.md; TicketCheckoutService and BackdoorConnectionService to gdpr-export.md.

## Pruned

Nothing. `docs/plans/2026-08-07-fk-cut-inventory.md` is cited by the NoDestructiveMigrationOps baseline; the freshness-sweep, debt-sweep and section-doctor designs are the live designs cited by their runbooks and skill (see Needs Peter); `users-decomposition-plan.md` and `tasks-section-design.md` are under 60 days old.

## Unmarked editorial (add `freshness:triggers`)

`src/Sections/Humans.Tickets/Docs/features/checkout-design.md`, `src/Sections/Humans.Tickets/Docs/features/checkout.md`, `src/Sections/Humans.Stripe/Docs/features/stripe-mirror.md`, `src/Sections/Humans.Agent/Docs/CONTEXT.md`, `src/Sections/Humans.Surveys/Docs/features/ranked-choice-voting.md`, `src/Sections/Humans.Surveys/Docs/features/grid-questions.md`, `src/Sections/Humans.Surveys/Docs/features/survey-preview.md`, `src/Sections/Humans.Surveys/Docs/features/survey-information-blocks.md`, `src/Sections/Humans.Surveys/Docs/features/survey-intro-markdown.md`, `src/Sections/Humans.Surveys/Docs/features/survey-invitation-email-copy.md`, `src/Sections/Humans.Tasks/Docs/features/Tasks-feature.md`, `src/Sections/Humans.Backdoor/Docs/features/finance-read-api.md`, `src/Sections/Humans.Backdoor/Docs/features/mcp.md`, `src/Sections/Humans.Backdoor/Docs/CONTEXT.md`, `src/Sections/Humans.BoxOffice/Docs/CONTEXT.md`, `src/Sections/Humans.Budget/Docs/CONTEXT.md`, `src/Sections/Humans.Auth/Docs/CONTEXT.md`, `src/Sections/Humans.Audit/Docs/CONTEXT.md`, `src/Sections/Humans.Finance/Docs/features/sepa-payout.md`, `src/Sections/Humans.Notifications/Docs/features/notification-api.md`

## Noted, no decision needed

- Google DriveAccessClaims/DrivePermissionPlanning internal helpers still exist despite the one-service fold
- Stripe.md method count '10 + 3 flags' unverified; StripeMirrorClient not in services list
- IConsentReviewQueueService.cs XML summary still says 'Consent Coordinator' (code, out of sweep scope)
- CacheKeys.Metadata still declares an unused 'NavBadge' prefix (dead code)
- Pleo category HasData uses real Pleo GUIDs (external ids), left out of guid-reservations by design
- `tests/e2e/tests/admin-shell.spec.ts` excludes the 'Pre-approvals' group, but its label is now 'Pre-Approvals'.

## Proposed for review

None. Open decisions are listed in the PR body under Needs Peter.

## Skipped (errors)

None.
