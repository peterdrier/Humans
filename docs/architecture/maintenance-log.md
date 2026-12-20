# Maintenance Log

Tracks when recurring maintenance jobs last ran.

**The [dispatcher](../maintenance/dispatcher.md) is the single source of truth for schedules.** A row exists only for a job with a dispatcher slot or its own scheduled task (Codex nightly debt). No slot, no row; one-time work never gets a row either, since PRs and history record it. Each job's doc ends with a step that updates its own row, so this table stays true without anyone running it by hand. Section doctor is the exception: it never edits this log ([`maintenance-log-update`](../../memory/process/maintenance-log-update.md)).

**Notes are one line: current state + links.** Run narrative belongs in the run's PR body (or the
job's own per-run file, e.g. `docs/health/runs/`) — never in this table. A job that opens no PR
skips its bump, so Last Run means the last run that left something behind.

| Process | Last Run | Next Due | Cadence | Notes |
|---------|----------|----------|---------|-------|
| Dependency upgrades | 2026-12-20 | 2026-12-27 | Weekly (Sun) | [`dependency-upgrades.md`](../maintenance/dependency-upgrades.md); also covers vendored front-end libraries, Docker tags, SDK band, AI model catalog, About page packages, NuGet vulnerabilities. Last (2026-12-20): MailKit, Google.Apis.Auth, Roslynator, pretix 2026.9.4; most other bumps under 3 days old. |
| Section doctor | see `docs/health/runs/` | — | Mon, Tue, Thu, Fri | [`section-doctor/README.md`](../maintenance/section-doctor/README.md); each run writes `docs/health/runs/<date>-<Section>.md` and never this log. |
| Freshness sweep | 2026-12-02 | 2026-12-09 | Weekly (Wed) | [`freshness-sweep/README.md`](../maintenance/freshness-sweep/README.md); report at `docs/freshness/last-report.md`. |
| Drift radar | 2026-12-12 | 2026-12-19 | Weekly (Sat) | [`drift-radar.md`](../maintenance/drift-radar.md); the first Saturday of the month runs Reality check instead. Last: peterdrier/Humans#3137 (signed-in id guard answers four ways). |
| Reality check | — | 2027-01-02 | Monthly (first Sat); quarterly items Jan/Apr/Jul/Oct | [`reality-check.md`](../maintenance/reality-check.md); first run pending. |
| Issue drain | 2026-12-19 | 2026-12-20 | Daily | [`issue-drain.md`](../maintenance/issue-drain.md). 2026-12-19: page controllers read a non-nullable `CurrentUserId`, so the missing-id guard is gone (HUM0074); Asociado applicants tick the membership-policy criteria they meet and the Board sees them (nobodies-collective/Humans#77). |
| Debt review | 2026-12-20 | — | When a `codex/daily-debt/*` PR is open | [`debt-review/README.md`](../maintenance/debt-review/README.md). Last: nobodies-collective/Humans#1414 (12 kept, 0 repaired, 0 reverted). |
| Questions for Peter | 2026-12-19 | 2026-12-20 | Daily, when a `question` is open | [`questions-for-peter.md`](../maintenance/questions-for-peter.md). 2026-12-19: work group members read closed survey results (all), jQuery validation stack replaced, lining digits in labels; Didit, budget event id, key scopes and SPF headers left as to-dos. |
| Debt sweep (Codex nightly) | 2026-12-12 | 2026-12-13 | Daily | Own scheduled task; [debt workflow](../../.codex/prompts/daily-debt.md); central and section debt ledgers. |
| Prod triage | — | — | Every 6 hours | [`prod-triage.md`](../maintenance/prod-triage.md); production logs through the Humans MCP server. Files issues, opens no PR, so never bumps this row. |
| Flaky tests | — | 2026-12-21 | Weekly (Mon) | [`flaky-tests.md`](../maintenance/flaky-tests.md); report in the open `flaky-tests` tracker issue. First run pending. |

## Section Refactor History

Tracks per-section surface-refactor lanes (Reforge-guided reductions, read-splits) so targeting
doesn't default to "biggest score wins" — the biggest sections have also absorbed the most refactoring attention, and score-only ranking starves the small sections
indefinitely.

**Selection rule for new waves:** never-served sections first (current score descending); among
already-served sections, prioritize by score growth since the last lane (Score − Post-Lane Score —
a large delta means the section is re-accumulating debt fastest), tie-break by Last Lane ascending.
Skip sections with in-flight or imminently-planned feature work (check the active sprint plan).

**Maintaining the table:** each lane records its Post-Lane Score (the section's built
`reforge surface-score` after the final accepted commit) and Last Lane (date + PR) in one
wave-end docs commit. Each wave also re-snapshots the
Score column for all sections from `reforge surface-score --format compact` so deltas stay honest.

Scores below are the 2026-06-11 wave-end snapshot (solution combined: 59182, built at c698496bc
after the Events #967 merge; CityPlanning #970 still open, so its Score is pre-merge). Post-Lane
Score is seeded "—" for lanes that predate this table — no built post-lane scores were recorded
for the 2026-05-24→06-01 wave, so the 2026-06-11 snapshot is everyone's baseline.

| Section | Score | Post-Lane Score | Last Lane | What |
|---------|-------|-----------------|-----------|------|
| Users | 8480 | — | 2026-05-30 | #838 Reforge surface reduction; dead cross-section nav strip #920 (06-09); account-merge consolidation #899 (06-07) |
| Shifts | 5335 | — | 2026-05-30 | #820 service+repo surface refactor; ShiftRepository convergence #882 (06-04); /section-align 05-12 |
| Teams | 4385 | — | 2026-06-01 | #850 route consumers onto ITeamServiceRead + TeamInfo; read-split reference #678 |
| Camps | 3688 | — | 2026-05-29 | #822 cached read model + read surface |
| GoogleIntegration | 3586 | — | 2026-05-30 | #835 Reforge surface reduction; /section-align 05-12 (#500) |
| Tickets | 3293 | — | 2026-05-30 | #833 Reforge surface reduction; ticket read service #744 (05-25); buyer-fallback retirement #953 (06-11) |
| Events | 3218 | 3218 | 2026-06-11 | #967 refactor-swarm deep lane: dead-surface cleanup (GetPreferenceAsync + EventPreferenceInfo DTO, IsSubmissionOpenAsync, duplicate IUserServiceRead DI); boundary already clean — read-split done previously |
| Platform | 2227 | 2207 | 2026-06-11 | refactor-swarm deep lane closed at stasis, 0 commits — group is orchestrator-protected cross-cutting infra (jobs/seeders/cache plumbing); genuine debt (jobs injecting foreign repositories) is owned by other sections, needs cross-section lanes |
| Email | 2123 | — | 2026-05-30 | #837 Reforge surface reduction; IEmailService collapse to SendAsync(EmailMessage) #844 |
| (ungrouped) | 1870 | — | 2026-05-29 | #829 assigned ungrouped surface-score ownership |
| Budget | 1805 | — | 2026-05-30 | #836 Reforge surface reduction; ticketing-budget repo surface removal #815 (05-28) |
| Governance | 1634 | — | 2026-06-01 | #851 read/write split (IApplicationServiceRead + IMembershipCalculatorRead) + dead-surface trim |
| Expenses | 1680 | — | 2026-05-30 | #830 service surface refactor |
| Store | 1628 | — | — | never served |
| Agent | 1318 | — | 2026-05-31 | #849 dead-parameter drop (minor) |
| Consent | 1292 | — | 2026-06-01 | #854 duplicate-read collapse + dead consent-workflow surface deletion |
| Campaigns | 1233 | — | 2026-05-31 | #847 ICampaignServiceRead carve |
| Admin | 1226 | — | 2026-05-30 | #842 admin-nav realign (nav holder, not a section — lanes belong to the owning sections) |
| Auth | 1091 | — | — | never served (horizontal — lanes need extra care) |
| Notifications | 1012 | — | 2026-06-01 | #852 dead-surface deletion + emit-only consumer narrowing; badge-count caching move #954 (06-11) |
| Issues | 1011 | — | 2026-05-31 | #848 forwarding-overload collapse |
| CityPlanning | 975 | 906 | 2026-06-11 | #970 refactor-swarm deep lane: ICityPlanningServiceRead carve (4 consumers routed), CampPolygonSaveResult entity-leak fix, duplicated GeoJSON upload pipeline collapse, dead surface deletions (7 commits, −69) |
| Finance | 899 | — | — | never served |
| AuditLog | 876 | — | — | never served (horizontal — lanes need extra care) |
| Feedback | 873 | — | — | never served |
| Calendar | 769 | — | — | never served |
| Containers | 687 | — | — | never served |
| Dashboard | 451 | — | — | never served |
| Cantina | 304 | — | — | never served |
| Search | 132 | — | 2026-06-07 | #906 relevance-ranked, cache-only search rewrite |
| Gdpr | 81 | — | — | never served |
