<!-- freshness:triggers
  src/Sections/Humans.Cantina/**
  tests/Humans.Cantina.Tests/**
-->
<!-- freshness:flag-on-change
  Cantina access gate, weekly-roster aggregation, on-site definition, the dietary-profile store, and the MedicalConditions exclusion — review when Cantina services/controllers/views change, or when Shifts changes the shape of `shift_volunteer_event_profiles` / `shift_signups`.
-->

# Cantina — Section Invariants

Weekly roster surface for the food-service team — who is on site each day of the week and what they can/cannot eat — plus the members' own dietary answers (`cantina_dietary_profiles`), collected by the dietary form and nudge.

## Concepts

- The **Cantina** is the food-service team. It plans meals around who is on site for the week, not who is medically vulnerable.
- A human is **on site for a day** when they hold a Confirmed `ShiftSignup` on a Shift whose `DayOffset` matches that calendar day (relative to `EventSettingsInfo.GateOpeningDate`). All-day shifts cover one day each.
- **Arrival-day rule:** a human is also counted as on site (fed) on the day before their first confirmed shift: `arrivalDay = firstConfirmedShiftDay − 1`. Every roster person's `ArrivesOn` is this date, even when it falls before the requested week. The rule applies to the weekly roster, the per-day summary, the daily drill-down, and the CSV export.
- The **Weekly Roster** is the page payload: the cohort of unique humans on site at any point in the Mon–Sun window, their `ArrivesOn` date, their `NoShift` dates (days within the week with no on-site signup), and their non-medical dietary fields (preference, allergies, intolerances, "Other" free-text). Aggregates (dietary preference roll-up, allergy/intolerance counts) are computed over **unique humans** for the week — never summed per day.
- The **Daily Mini-Summary** lists the same per-day cohort counts as a sanity check; same uniqueness rule applies within the day.
- A **Dietary Profile** is one member's food answers: meal preference, allergies, intolerances and their "Other" texts. A non-empty preference means "answered". Answering is opt-in: a member may instead choose **"I don't want to answer"** (`DeclinedToAnswer`), which stops the prompts. It never holds medical conditions — those stay on the Users `Profile`.

## Data Model

### `cantina_dietary_profiles` (`DietaryProfile`, owned)

| Column | Notes |
|---|---|
| `UserId` | PK, never generated |
| `DietaryPreference` | `varchar(200)?`, free text (the UI offers `DietaryOptions.DietaryPreferences`) |
| `Allergies`, `Intolerances` | `jsonb` lists, filtered against `DietaryOptions` on save |
| `AllergyOtherText`, `IntoleranceOtherText` | `varchar(500)?`, kept only while "Other" is selected |
| `DeclinedToAnswer` | `bool?`, null = unanswered. True after "I don't want to answer": every food field is then empty. Saving answers resets it. |
| `UpdatedAt` | `Instant` |

Context: `CantinaDbContext` (history table `__EFMigrationsHistory_Cantina`).

**Read source.** Dietary answers come only from `cantina_dietary_profiles`. A member without a row has no dietary answer; a saved empty or declined row remains authoritative.

### Read sources

- `shift_signups` — owned by **Shifts** ([`Shifts.md`](../../Humans.Shifts/Docs/Shifts.md)). Filtered to `Status = Confirmed` joined to `shifts` by `DayOffset`. Read **through `IShiftService`** (`GetOnSiteUserIdsAsync`), never the Shifts repository directly.
- `user_profiles` / `users` — owned by **Users/Identity**. Burner names and the merge chain are read via **`IUserService`** (cached `UserInfo`). **`MedicalConditions` is never read by the cantina** — no Cantina DTO has such a field.

## Routing

| Route | Method | Auth | Purpose |
|-------|--------|------|---------|
| `/Cantina/Roster?weekStartOffset=<int>` | GET | `[Authorize(Policy = CantinaPolicies.Read)]` | HTML weekly roster page |
| `/Cantina/Roster/RevealHealth` | POST | same as above | Audited reveal; the next render of that week shows the free-text allergy / intolerance entries |
| `/Cantina/Roster/Csv?weekStartOffset=<int>` | GET | `[Authorize(Policy = CantinaPolicies.Manage)]` | CSV download of the same aggregate |
| `/Cantina/Roster/Day?dayOffset=<int>` | GET | same as above | Per-day drill-down matrix |
| `/Cantina/Roster/Day/RevealHealth` | POST | same as above | Audited reveal; the next render of that day shows the allergy and intolerance columns |
| `/Cantina/Roster/Day/Csv?dayOffset=<int>` | GET | `[Authorize(Policy = CantinaPolicies.Manage)]` | CSV of the per-day matrix |
| `/Cantina/Dietary` | GET/POST | `[Authorize]`, own answers only | The member's dietary form. POST saves answers, or with `DeclineToAnswer=true` (the form's and the `/Shifts` banner's "I don't want to answer" button) records the opt-out without validating answers. `returnAction=shifts` lands on `/Shifts`, otherwise Home. |

`weekStartOffset` is the day-offset of the week's Monday relative to `EventSettingsInfo.GateOpeningDate`. When omitted, the service resolves the week containing today in the event's timezone, off the active event it has already loaded. With no active event the offset is `0` and the page renders its empty state. `/Cantina/Roster/Day` resolves `dayOffset` the same way.

All six roster, reveal and CSV actions reject malformed offset binding with HTTP 400 and a Warning before loading a roster, recording a disclosure or setting a reveal token. Omitted offsets still select the current period. Reveal and CSV actions retain their account preflight before this validation, so missing actors remain Unauthorized.

Numeric offsets must also fit the requested day or full seven-day window within the supported ISO calendar, and leave room for integer navigation and arrival arithmetic even without an active event. The roster service returns no roster for an invalid window before cohort or dietary reads and before disclosure audit; all six actions map that refusal to HTTP 400. Valid empty windows, negative build offsets and current-period defaults retain their existing behavior.

### CSV layout

The weekly CSV starts with a week/date summary, followed by a blank separator and one row per human under `Name,ArrivesOn,NoShift,Dietary,Allergies,AllergyOther,Intolerances,IntoleranceOther`. Arrival and no-shift dates use invariant ISO dates; list values are joined within one CSV cell. `CantinaRosterCsvWriter` owns the serialization.

Weekly files are named `cantina-roster-week-of-<date>.csv`; daily matrices use `cantina-day-<date>-matrix.csv`. The date is the week's Monday or the selected day, with `unknown` when there is no active event. The daily matrix's columns and totals use the same projection as its HTML view.

## Actors & Roles

| Actor | Capabilities |
|-------|--------------|
| Admin, CantinaAdmin | View weekly/daily roster, reveal its allergy / intolerance details (audited), download CSV |
| Board | View the weekly/daily roster and reveal its allergy / intolerance details (audited); no CSV download (`CantinaPolicies.Read`) |
| Any authenticated member (incl. not-yet-Active; the form carries `[AllowBeforeActiveMembership]`) | Read and save **their own** dietary answers, or decline to answer |
| All other authenticated humans | Redirected to `/Account/AccessDenied`; Cantina admin sidebar entry is hidden |
| Anonymous | Standard `[Authorize]` challenge — redirected to sign-in |

`CantinaAdmin` is a grantable role (declared through `ISectionRoles`, so the role-assignment page and `AnyAdminRole` pick it up), aligned with the other per-area `<Area>AdminOrAdmin` policies. There is no team-name-based access path.

## Invariants

- Dietary save and decline actions honour request cancellation while resolving the
  account, before saving. Once started, either mutation finishes independently of
  the browser request; mutation failures retain the form's existing error handling.
  Both writes resolve archived IDs to the survivor and refuse missing or tombstoned
  accounts before storing answers or an opt-out. Refusals report save failure without
  recreating erased data or claiming success.

- Roster exports and health reveals resolve the signed-in account before loading
  personal rows and audit the surviving account ID after a merge. Missing accounts
  receive 401; cancellation during account lookup stops before roster work.

- The section’s things-to-do contribution forwards caller cancellation through all data reads. Aborted reads propagate instead of being logged or converted into missing prompts. The shared collector materializes each contributor's entries before appending, so an enumeration failure drops that contributor's whole batch while retaining healthy contributors; request cancellation still propagates.

- **Dietary info is opt-in and never blocks a shift signup** (nobodies-collective/Humans#2104). No signup path — the `/Shifts` day toggle, range signup, onboarding widget, Voluntell — consults Cantina. The roster tolerates humans with empty dietary fields (declined members count as unanswered).
- **Cantina reports facts; callers decide whether to ask.** `ICantinaService` exposes only the profile (`HasPreference`, `DeclinedToAnswer`); it has no "should prompt" read. Each prompt (Cantina's dashboard nudge, Users' medical prompt, Cantina's `/Shifts` banner) composes its own gate from those facts plus what it owns: today each hides on a preference or a decline. See [`dietary-nudge`](features/dietary-nudge.md).
- **`MedicalConditions` is never surfaced via this section, regardless of viewer role.** The Cantina plans around food, not medical history (GDPR Article 9 boundary). `MedicalConditions` stays on Users' `Profile` and is not on the cached `UserInfo`/`ProfileInfo` the roster reads, and the output DTOs (`RosterPersonDto`, `DailyPersonRowDto`) have no `MedicalConditions` property. Medical data is shown only through Users' audited reveal on the profile, gated to Admin and Board, not through Cantina.
- "On site" is strictly defined as a Confirmed `ShiftSignup` on a Shift with matching `DayOffset`, **plus the arrival day** (`arrivalDay = firstConfirmedShiftDay − 1`). Refused, Bailed, Cancelled, NoShow, and Pending signups do not count. All-day shifts are single-day (one row per signup per day per shift, per Shifts §all-day-window).
- Weekly aggregates (dietary preference roll-up, allergy / intolerance counters, total head count) are computed over **unique humans** for the week, not summed day-by-day. A human on site Mon + Wed counts once. Empty weeks use the same aggregation path, retaining every dietary/allergy/intolerance bucket with a zero count.
- The roster stays read-only: no membership, schedule or dietary writes, and no notifications. Weekly and daily CSV downloads append `CantinaRosterExported` through Audit with the authenticated actor, event/date scope and emitted person-row count, including empty/repeated downloads. No dietary values are logged; HTML reads do not add export audits.
- Allergy and intolerance details (health data) are hidden on the roster pages until an audited reveal: the reveal POST records `CantinaHealthDetailsRevealed` through the same roster service path (one row on the event naming the actor, the week or day and the person-row count; never one row per member shown, because the roster is the kitchen's working list across a few hundred people, not a lookup of one person's health data), hands a token for that one week or day through TempData, and the following render shows the details once. Preference roll-ups and allergy / intolerance **counts** always show. Pinned by `CantinaRosterServiceTests.HealthReveal_Posted_UnlocksOnlyThatPage` and `HealthReveal_WritesOneRow_HoweverManyMembersItShows`.
- The roster is rendered live on every request — no cached aggregates. CSV exports the same in-memory aggregate produced for the HTML view. Daily HTML and CSV column totals share the matrix’s per-preference, allergy and intolerance counts; health totals stay behind the existing audited disclosure gates.
- Every `RosterPersonDto` in the cohort has a confirmed shift no later than the day after the week, so its arrival day always exists and `ArrivesOn` is non-nullable.
- Weekly roster calculation uses on-site dates as a set; its fallback arrival is the minimum date without reordering the source list.
- A dietary save is the member's own: the form takes the user from the principal, refuses "Other" without its text, filters chips against `DietaryOptions`, and keeps no medical field. A save clears `DeclinedToAnswer`; a decline clears every food field. After normalization, saves refuse preferences over 200 Unicode characters and retained Other texts over 500, matching the existing columns. Refusals preserve all stored answers and the opt-out; unknown preferences within the bound and discarded text remain supported. Member self-saves and declines are not audited.
- Merge (`IUserMerge`): the survivor's answers win. When the survivor has no row, the source's row moves. Saved empty answers and declines are preserved. The source's row is removed; retries preserve the result. Reads under an archived id resolve to the survivor.
- GDPR: export slice `DietaryProfile` (row, including `DeclinedToAnswer`; null when none); erasure deletes the row.
- The roster reads cached `UserInfo.BurnerName` for culture-aware sorting and CSV snapshots, with `"(unknown)"` when the cohort read did not return a usable name. Daily HTML renders `UserId` through the shared Human component with its default profile link and popup, using its localized missing-member label. This does not unlock allergy or intolerance columns: their audited reveal gate remains separate.

## Negative Access Rules

- Pre-volunteer humans (Guest dashboard, profile not yet active) **cannot** see the Cantina admin sidebar entry — it lives under the `Cantina` group in `AdminNavTree` and is gated by the same `CantinaPolicies.Read` policy used by the controller. The entry is reachable only via the Admin shell (`/Admin/*`); there is no member-shell top-nav link.
- Any human (including Cantina-team members and Cantina coordinators) **cannot** see another human's `MedicalConditions` through this section — the field is not in the DTO and not in the view. The only surface for medical data is Users' audited reveal on the profile (Admin and Board only).
- Authenticated humans who fail the access gate **cannot** read the roster or download the CSV — every route answers `302 → /Account/AccessDenied` (cookie authentication's `AccessDeniedPath`, set app-wide in `Program.cs`). Pinned by `CantinaPageRenderTests.Roster_Volunteer_IsDenied`.
- Team coordinators and Cantina-team members **cannot** see the roster on that basis alone — access requires the `Admin`, `CantinaAdmin` or `Board` role. Team membership grants nothing here.
- No actor **can** change membership or schedule data from this section, and no one **can** edit another member's dietary answers — the roster's only POSTs are the two reveals, which write nothing but their audit entry. Export and reveal audit entries are the roster's only writes.

## Triggers

- View renders on each request; no cache, no background job, no scheduled invalidation. Data is live as of the request.
- CSV export sorts the weekly aggregate’s people at the controller boundary and streams the aggregate as `text/csv; charset=utf-8` with filename `cantina-roster-week-of-<yyyy-MM-dd>.csv`.
- The dietary things-to-do (`ISectionThingsToDo`, key `dietary`) shows while the member has neither a preference nor `DeclinedToAnswer`; its copy switches on `IShiftService.HasQualifyingCantinaSignupAsync`. Its title, descriptions and action use the shared `Todo_DietaryMedical_*` resources translated into all supported cultures. Saving a preference or choosing "I don't want to answer" clears it, Users' medical prompt and the `/Shifts` banner.
- Weekly/daily CSV callers and the health reveals pass a `RosterDisclosure` (actor + audit action) to the roster service, which audits after the personal rows are built. No notifications or outbox events.

## Cross-Section Dependencies

- **Audit actions:** declared on `CantinaAuditActions` (`src/Sections/Humans.Cantina/CantinaAuditActions.cs`), one `AuditActionDefinition` each, written through `IAuditLogService`: `CantinaRosterExported`, `CantinaHealthDetailsRevealed`.
- **Audit:** `IAuditLogService` records the weekly/daily CSV disclosures and the allergy / intolerance reveals.

- **Shifts:** `IShiftService.GetOnSiteUserIdsAsync` (on-site cohort). Service-layer reads only; the cantina never touches the Shifts repository.
- **Shifts pages:** Cantina fills Shifts' `IShiftsPageBanner` slot with `DietaryMissingBannerViewComponent`, shown on `/Shifts` and `/Shifts/Mine`.
- **Settings:** `ISettingsService.GetActiveEventSettings` (active event/burn).
- **Users/Identity:** `IUserService.GetUserInfosAsync` / `GetUserInfoAsync` — cached `UserInfo` for burner names and the merge chain. No entity reads.
- **Gdpr / Users:** implements `IUserDataContributor` and `IUserMerge` (both Base) in `DietaryProfileService`.
- **Inbound:** Users (medical prompt) reads `ICantinaService`; Shifts renders Cantina's banner through its `IShiftsPageBanner` slot and calls nothing in Cantina.

## Architecture

**Project:** `src/Sections/Humans.Cantina` (nobodies-collective/Humans#866)
**Owning services:** `CantinaRosterService`, `DietaryProfileService`
**Owned tables:** `cantina_dietary_profiles` (nobodies-collective/Humans#1113).
**Status:** (A) Migrated — new section in feature [#36](features/daily-roster.md); built on the caching pattern (`design-rules.md`, *Section caching pattern*).
**Health target:** [`health.md`](health.md) — the shape this section is converging on, its seams and its deliberately-not-done list.

- Everything but `Section`, `CantinaResource` and `Contracts/` is `internal` (HUM0034). `Contracts/ICantinaService` (+ `DietaryProfileInfo`) is the public read surface; a folder, not a `.Contracts` project, because no consumer closes a cycle (Cantina references the Shifts project, which Shifts never reverses, and reaches Users only through its `.Contracts` leaf). There is no `ICantinaWrite`: only the section's own form writes. `IDietaryProfileManagement` (internal) adds the save and the decline. `ICantinaRosterService` stays in `Services/`, `internal`.
- **`CantinaDbContext`** registered via `AddSectionDbContext` (sentinel `cantina_dietary_profiles`); `DietaryProfileRepository` is its only reader/writer and only `DietaryProfileService` calls it.
- **Roster calculations stay section-internal.** `CantinaRosterCalculation` owns day membership, day totals, weekly people rows and dietary rollups. `CantinaRosterService` retains source-data loading, arrival-day orchestration, clock access and export audits; no service contract or DI registration changes.

- **The roster reads no repository.** `CantinaRosterService` calls **only section services** (`IShiftService`, `ISettingsService`, `IUserService`, `ICantinaService`). This keeps the reads cacheable via the owning sections' decorators and avoids cross-section repository coupling.
- **Access is a policy, not a service.** `CantinaPolicies.Read` (Admin or the grantable `CantinaAdmin` role) gates the controller and the nav link; there is no `ICantinaAccessService`. The section registers it itself, in `Section.cs` via `ISectionPolicies` (not in the Shell's `AuthorizationPolicyExtensions`). `CantinaRoles.CantinaAdmin`, `CantinaPolicies.Read` and `CantinaPolicies.Manage` (CSV downloads: Admin or `CantinaAdmin`, never Board) are `string` constants in `Contracts/`.
- **Display sort is presentation.** `CantinaRosterAssembler`, `CantinaRosterCsvWriter` and `CantinaDailyMatrixCsvWriter` live in the section's `Models/` (`memory/architecture/display-sort-in-controllers.md`).
- **Decorator decision — no caching decorators.** Roster aggregation is live per request; dietary reads are one keyed row (or one batched query) on a handful of pages — a `TrackedCache` decorator buys nothing at this scale.
- **Cross-domain navs** — none declared; `DietaryProfile` keys on `UserId` only. All cross-section linkage is via service interfaces, by id.
- **Cross-section calls** — `IShiftService` (on-site cohort), `ISettingsService` (active event/burn), `IUserService` (burner names and merge chain), `ICantinaService` (dietary).
- **Tests** — `tests/Humans.Cantina.Tests/Services/CantinaRosterServiceTests.cs` and `CantinaDailyRosterServiceTests.cs` pin the aggregation rules; `Models/CantinaRosterAssemblerTests.cs` and `Models/CantinaCsvWritersTests.cs` pin the display sort and the export layout; `CantinaArchitectureTests.cs` checks that no roster DTO grows a `Medical*` property; `DietaryProfileTests.cs` pins reads, save rules, merge, export/erase and the nudge; `Controllers/CantinaProfileControllerTests.cs` exercises prefill, the save and decline redirects, and validation (including Other without text). `tests/Humans.Integration.Tests/Controllers/CantinaPageRenderTests.cs` (a PR check) renders the roster, day and dietary pages, both CSV exports and the volunteer deny path, in English and Spanish.
