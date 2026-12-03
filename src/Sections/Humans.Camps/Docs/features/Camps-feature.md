<!-- freshness:triggers
  src/Sections/Humans.Camps/Contracts/HumansCampControllerBase.cs
  src/Sections/Humans.Camps/Services/**
  src/Sections/Humans.Camps/Controllers/CampController.cs
  src/Sections/Humans.Camps/Controllers/CampAdminController.cs
  src/Sections/Humans.Camps/Controllers/CampApiController.cs
  src/Sections/Humans.Camps/Controllers/CampComplianceController.cs
  src/Sections/Humans.Camps/Views/Camp/**
  src/Sections/Humans.Camps/Views/CampAdmin/**
  src/Sections/Humans.Camps/Views/CampCompliance/**
  src/Sections/Humans.Camps/ViewComponents/**
  src/Sections/Humans.Camps/Domain/Camp.cs
  src/Sections/Humans.Camps/Domain/CampSeason.cs
  src/Sections/Humans.Camps/Domain/CampMember.cs
  src/Sections/Humans.Camps/Domain/CampImage.cs
  src/Sections/Humans.Camps/Domain/CampHistoricalName.cs
  src/Sections/Humans.Camps/Domain/CampSettings.cs
  src/Sections/Humans.Camps/Domain/CampRoleDefinition.cs
  src/Sections/Humans.Camps/Domain/CampRoleAssignment.cs
  src/Sections/Humans.Camps/Data/Configurations/**
-->
<!-- freshness:flag-on-change
  Camp registration/season approval workflow, CampMember per-season affiliation, lead management, and route table — review when Camp services, controllers, or entities change.
-->

# Camps

## Business Context

Nobodies Collective organizes camping areas ("barrios") at Nowhere and related events. Each camp is a self-organizing community that registers annually, receives admin approval, and is listed publicly. Camps have leads who manage their profile, season data, and membership status. The system tracks camp history across years through seasonal opt-ins.

## User Stories

### US-20.1: Browse Camps
**As a** visitor or member
**I want to** see all camps for the current public year
**So that** I can discover communities I might want to join

**Acceptance Criteria:**
- Public page showing all active camps as cards
- Filter by vibe, sound zone, kids-friendly, accepting members, and a free-text search box that matches camp name (server-side, composes with the other filters and persists across submissions)
- Live client-side name filter on the rendered cards mirrors the server search for instant feedback as the visitor types
- Each card shows name, short description, image, vibes, and status badges
- Optional **"Show lead positions"** toggle (server-side, composes with the other filters), shown to and honored for CampsAdmin, Board and Admin only (`CampsPolicies.Read`; the controller drops the flag for anyone else). When on, each card gains a row of role-coverage pills — one per **active** role definition — labelled `{role name}: {filled}/{slots}` (or just `{filled}` when the role has no slot cap). The pill colour reflects coverage (empty / partial / full). These are aggregate **counts only** (sourced from `CampRoleService.GetDirectoryRoleSummariesAsync`, denominator = `SlotCount`), never assignee identities.
- Sorted alphabetically by name; **camps the signed-in user currently leads are pinned to the top of the list** (alphabetical within the pinned group, alphabetical for everyone else). Anonymous and non-lead users see the strict alphabetical order.
- Clicking a card navigates to the camp detail page
- A header button links the external **Barrio Guide 2026** (Google Drive doc, opens in a new tab)

### US-20.2: View Camp Details
**As a** visitor or member
**I want to** see detailed information about a camp
**So that** I can learn about its community and decide whether to join

**Acceptance Criteria:**
- Shows camp name, links (with platform icons), description, images
- Contact email is hidden — replaced with facilitated "Contact this camp" button (login required)
- Displays current season data (vibes, kids policy, performance space, etc.)
- Shows leads with display names (authenticated users only)
- Signed-in users see an **Events** card (between the roster and the description) listing the camp's approved events for the edition — title, category, time/duration, venue, host, description — with a per-row favourite heart that toggles in place via the JSON favourites API (`POST /api/events/favourites/{eventId}`, no page reload). Hidden for anonymous visitors, when the camp has no approved events, or when the Events feature is off.
- Shows historical names if any (hidden when camp has `HideHistoricalNames` enabled)
- Leads and admins see edit link

### US-20.3: Register a New Camp
**As an** authenticated member
**I want to** register a new camp
**So that** my community can participate in the event

**Acceptance Criteria:**
- Only available when a season is open for registration
- Captures camp details: name, contact info, Swiss camp flag, times at Nowhere
- Registration and editing enforce required text, email syntax and persisted text-length bounds server-side, with localized validation errors before writes
- Captures season-specific data: description, vibes, kids policy, sound zone, etc.
- Optional historical names (comma-separated)
- Creates camp with Pending status
- Generated slugs remain non-empty and fit their stored length bound, including non-ASCII names and duplicate maximum-length names; the display name is preserved
- Registering user becomes a Camp Lead (a `CampRoleAssignment` against the `SpecialRole = Lead` role definition, not a separate entity)
- Redirects to detail page with success message

### US-20.4: Edit Camp
**As a** camp lead or CampsAdmin
**I want to** update my camp's information
**So that** the listing stays current

**Acceptance Criteria:**
- Leads can edit their own camp; CampsAdmin/Admin can edit any
- Can update contact info, season data, and camp-level fields
- Validation errors and save refusals reload edit-form metadata only for the authorized camp and an owned season; posted camp/event identifiers cannot select another camp's images.
- Can toggle "Hide historical names" to suppress the "Also known as" section on the public detail page
- Manual historical names must contain 1–256 characters after trimming, both during registration and when added later. Invalid entries are refused before saving.
- Audited browser edits, season changes, images, reactivation and deletion carry the signed-in actor through Camps’ service and decorator. Automated dev-persona season opt-in retains job attribution.
- Can manually add or remove historical names from the Edit page, independent of the rename auto-log (`/Camps/{slug}/HistoricalNames/Add`, `/Camps/{slug}/HistoricalNames/Remove/{nameId}`)
- Name change blocked after name lock date
- Can upload, delete, and reorder images
- Can manage co-leads by assigning/unassigning the Camp Lead role on the Members page's Roles panel — the same mechanism as any other per-camp role (see US-20.12); there is no separate "primary lead" concept
- Detail-to-edit and edit/members navigation retains the displayed event. Saving an edit, changing a season status, or completing a membership, Early Entry or role-removal action returns to the affected event's page; return URLs use the owned record's event identity.

### US-20.5: Opt-In to New Season
**As a** camp lead
**I want to** opt my camp into a new open season
**So that** we can participate again this year

**Acceptance Criteria:**
- Only available when target season is open
- Creates a new CampSeason: Active if the camp has an earlier approved season (Active/Full/Withdrawn), else Pending
- Copies camp identity but requires fresh season data review
- Redirects to edit page

### US-20.6: Approve/Reject Season Registration
**As a** CampsAdmin or Admin
**I want to** review and approve or reject pending camp registrations
**So that** only legitimate camps appear in the public listing

**Acceptance Criteria:**
- Admin dashboard shows all pending seasons
- Approve transitions season to Active status
- Reject requires notes explaining the reason
- Records reviewer ID and timestamp
- Missing or already-reviewed seasons return an admin refusal without a transition or audit; dependency failures remain errors. Reactivation refuses a missing or ineligible season, and deletion refuses a missing camp; these expected outcomes likewise preserve state and do not disguise dependency failures.

### US-20.7: Manage Seasons
**As a** CampsAdmin or Admin
**I want to** open/close registration seasons and configure name lock dates
**So that** the camp registration lifecycle is controlled

**Acceptance Criteria:**
- Season registration toggles and name-lock changes record the acting admin and target event after saving, with no audit for unchanged values.
- Open camp registration per Settings event (a `CampEventSettings` row), from the Barrios tab on `/Settings`
- Close camp registration per Settings event, from the same tab
- Set each event's registration info (Markdown shown at the top of the Register page), from the same tab
- Set name lock date per year (prevents name changes after date)
- The publicly-shown year is not set here — it resolves from Settings' active event

### US-20.8: Delete Camp
**As an** Admin
**I want to** permanently delete a camp
**So that** invalid or test entries can be removed

**Acceptance Criteria:**
- Admin-only action (not CampsAdmin)
- Deletes camp and all related data (seasons, leads, images, historical names)
- Requires confirmation

### US-20.9: View Season Details by Event
**As a** visitor or member
**I want to** view a camp's details for the season at a specific event
**So that** I can see historical or non-current season information

**Acceptance Criteria:**
- Accessible at `/Camps/{slug}/Season/{eventSettingsId}`
- Returns 404 if camp or season not found
- Reuses the detail view with the specified season's data

### US-20.10: API Access
**As a** website developer
**I want to** access camp data via JSON API
**So that** I can integrate camp listings into the main website

**Acceptance Criteria:**
- `GET /api/camps/{year}` returns all camps with season data for a year
- `GET /api/camps/{year}/placement` returns placement-relevant data (space, sound zone, containers, electrical)
- Both endpoints are public (no authentication required)

### US-20.11: Export Camps CSV
**As a** CampsAdmin or Admin
**I want to** export camp data as CSV
**So that** I can analyze camp registrations in a spreadsheet

**Acceptance Criteria:**
- Export button on Barrios Admin page
- Exports all camps for the current public year
- Includes: name, slug, status, contact info, leads, season data (languages, member count, placement, vibes)
- CSV file named `barrios-{year}.csv`

### US-20.12: Per-camp roles
**As a** camp lead, CampsAdmin, or Admin
**I want to** assign humans in my camp to per-camp roles defined by CampsAdmin
**So that** the org knows who is responsible for the role each season and can flag camps that are missing required leads

**As a** CampsAdmin
**I want to** manage the catalogue of role definitions (name, description, slot count, minimum required for compliance, sort order, required-for-compliance flag)
**So that** the role list can evolve year over year without code changes

**Acceptance Criteria:**
- CampsAdmin can create, edit, deactivate, and reactivate role definitions at `/Camps/Admin/Roles`. Deactivated definitions are hidden from new-assignment UI but historical assignments stay intact. Create/edit validation refusals redisplay the submitted form with their reason; create/edit operational failures show a generic error and are logged with the exception. Deactivate and reactivate failures reach the error page.
- Membership decisions, season closures and role assignments finish their notifications after saving even if the browser disconnects. Notification preparation and delivery failures are logged without failing the committed mutation.
- Per-camp role assignments live on the Camp Members page (`/Camps/{slug}/Edit/Members`), one block per active role definition, ordered by `SortOrder`. The role heading carries a `{filled}/{SlotCount} filled` count, a `required` badge when applicable, and (for managers) an info-icon button that collapses/expands the role description so it no longer crowds the panel. Filled slots render as a wrap of avatar pills (one `<vc:human>` avatar+name per assignee, each with an inline unassign button for managers). When the role has empty slots, a `+` button reveals a single collapsed `<vc:human-search>` typeahead form (search-as-you-type, burner-name match via `scope="Name"`); the per-empty-slot repeated picker is gone.
- The picker excludes humans already filling the same role from its suggestions (`exclude-user-ids`), so leads can't accidentally re-assign the same human.
- Add-member and role-picker posts retain the displayed season's event id, including on redirect. They require that event's Active/Full season; callers without an event id use the active event. A legacy assignment by member ID uses that member's season within the camp. Other open events are never substituted.
- Assigning a role: the picker posts to `/Camps/{slug}/Roles/AssignByUser` which adds the picked human as a CampMember (Active) if they're not already one and assigns the role in one step (`ICampManagement.AddMemberWithRoleAsync`). Audited as `CampMemberAddedByLead` for the membership add. The legacy `/Roles/Assign` endpoint (taking a `campMemberId`) remains available for callers that already have a member id.
- Service still rejects with `MemberNotActive` / `MemberSeasonMismatch` if a stale member id is submitted to the legacy endpoint, and with `AlreadyHoldsRole` if the same human is re-submitted before the page refreshes.
- Soft-cap: the service rejects an assignment that would exceed `SlotCount`. If a CampsAdmin reduces `SlotCount` below current usage, the card renders an "over capacity" indicator and a lead must unassign one to drop back into capacity.
- A human cannot hold the same role twice in the same season (DB unique index + `AlreadyHoldsRole` outcome).
- Lead-add-active-member shortcut: leads can also add members without assigning a role at `/Camps/{slug}/Members/Add` (creates `CampMember(Active)` without going through the request/approve flow). Audited as `CampMemberAddedByLead`.
- Adding a human through role assignment commits membership creation/activation and the role together. Refused or failed assignments do not add or activate the human; both audits follow the save.
- Role-staffing compliance matrix at `/Camps/Admin/Compliance` (`CampComplianceController`) shows a grid of all active barrios (Active/Full) for the chosen event (defaults to the active event): rows are barrios with a member-count column, columns are the active role definitions, and each cell renders the assignees' avatars plus a dashed placeholder for every unfilled required slot. A barrio is flagged when any role's holder count is below its `MinimumRequired`. Access is gated by the `CampsPolicies.Compliance` policy — CampsAdmin/Board/Admin or any team/sub-team coordinator — broader than the CampsAdmin-only camp-management surface.
- All role visibility is **auth-gated**. The public Camp Details page does not render role assignments — only authenticated users see the roles section.
- Removing a CampMember (Leave / Withdraw / Remove) clears any role assignments held by that member in the same repository save as the membership status change; audits follow the save.
- Role email lists (the derived Google Groups `barrios-{year}-{slug}`) fall back to the camp's barrio lead(s): for a **non-Lead** role, any camp that has a Lead for that year but no direct assignee for the role contributes its Lead(s) as stand-in recipients, so messages to an unfilled role still reach the camp's lead instead of nobody (`CampRoleService.GetExpectedAsync`).

### US-20.13: Tell Humans I'm in a camp this season
**As an** authenticated human
**I want to** tell Humans which camp I've joined this season
**So that** I can receive per-camp notifications, be assigned to per-camp roles (e.g. LNT lead), and claim Early Entry allocations — without the app claiming to manage the camp's real membership.

**Acceptance Criteria:**
- On a camp's detail page, an authenticated human with no existing membership sees a "Request to join for {year}" button (only when the camp has an Active or Full season for the public year).
- Authenticated humans who are already a **lead** of the camp see a "You are a lead for {year}" info alert instead of the request button — leads are part of the camp by definition and shouldn't be prompted to request membership.
- The Actions card on a camp lead's detail view localizes its labels and season withdrawal/full confirmations in every supported culture. Its edit link reads "Edit Barrio / Assign roles" in English so leads understand role management is one click away (the link goes to `/Edit`, which links through to `/Edit/Members` for role assignments and pending-request review); non-leads still see the plain "Edit Barrio" label.
- Copy on the request card explicitly states that this does NOT join you to the camp — do that through the camp's own process first.
- A pending request can be withdrawn by the requester; an active membership can be left by the member. Missing-membership and invalid-status failures are localized in all supported cultures.
- Membership state (Pending / Active) is never rendered on anonymous views.
- Grant buttons use the service-supplied remaining capacity, counting consumed grants retained on removed members. The badge counts grants on active members only. A full allocation disables new grants while keeping existing grants available for revocation; every mutation rechecks its eligibility.
- Leads and CampsAdmin see pending requests on the camp Members page (`/Camps/{slug}/Edit/Members`) with Approve / Reject buttons, and active members with a Remove button. The active-members header carries an `EE: {granted}/{slots}` badge (issue nobodies-collective/Humans#858) showing Early Entry slots granted vs. the camp's `EeSlotCount` allocation for the season. Each active member row also shows a shift-signup count badge (sourced from `IShiftView.GetUsersAsync`) — the number of active (pending or confirmed) shift signups for the current event — colour-coded by count. Counts 2/3/4/5+ use 25%/50%/75%/solid green fills, with explicit foreground colors for readability.
- Approve / Reject mutations are scoped to the authorizing camp — a lead of camp A cannot mutate camp B's memberships by submitting a crafted member id.
- Concurrent duplicate "request" submissions resolve idempotently — the second one returns the winning row instead of a 500.
- When a season is rejected or withdrawn, pending requesters receive a notification. Pending rows are left as-is (so if the season is later reactivated, the request is still live).
- A human's profile page shows a "My Barrios" panel grouping their memberships by year.

## Data Model

### Camp
```
Camp
├── Id: Guid
├── Slug: string [unique, URL-friendly]
├── ContactEmail: string
├── ContactPhone: string
├── WebOrSocialUrl: string? (legacy, read-only fallback — cleared when Links is populated)
├── Links: List<CampLink>? (jsonb — multiple URLs with auto-detected platform)
├── IsSwissCamp: bool
├── HideHistoricalNames: bool (default false — when true, "Also known as" is hidden on detail page)
├── TimesAtNowhere: int
├── CreatedByUserId: Guid (FK → User)
├── CreatedAt: Instant
├── UpdatedAt: Instant
└── Navigation: Seasons, HistoricalNames, Images
```

### CampSeason
```
CampSeason
├── Id: Guid
├── CampId: Guid (FK → Camp)
├── Year: int
├── EventSettingsId: Guid? [bare id of Settings' settings_event row; unique with CampId]
├── Name: string
├── NameLockDate: LocalDate?
├── NameLockedAt: Instant?
├── Status: CampSeasonStatus [enum]
├── BlurbLong / BlurbShort: string
├── Languages: string
├── AcceptingMembers: YesNoMaybe
├── KidsWelcome: YesNoMaybe
├── KidsVisiting: KidsVisitingPolicy
├── KidsAreaDescription: string?
├── HasPerformanceSpace: PerformanceSpaceStatus
├── PerformanceTypes: string?
├── Vibes: List<CampVibe> [JSON]
├── AdultPlayspace: AdultPlayspacePolicy
├── MemberCount: int
├── SpaceRequirement: SpaceSize?
├── SoundZone: SoundZone?
├── ElectricalGrid: ElectricalGrid?
├── EeSlotCount: int
├── ReviewedByUserId: Guid?
├── ReviewNotes: string?
├── ResolvedAt: Instant?
├── CreatedAt: Instant
└── UpdatedAt: Instant
```

### CampSettings (singleton)
```
CampSettings
└── Id: Guid
```

### CampEventSettings
```
CampEventSettings
├── EventSettingsId: Guid [PK; bare id of Settings' settings_event row]
└── RegistrationOpen: bool
```

### Supporting Entities
- **CampHistoricalName**: Id, CampId, Name, Year (int?), Source (CampNameSource), CreatedAt
- **CampImage**: Id, CampId, FileName, StoragePath, ContentType, SortOrder, UploadedAt

### CampMember (per-season affiliation, issue nobodies-collective#488)

Post-hoc record that a human is in a camp for a given season. The app does not
admit humans to a camp — each camp runs its own process (website, spreadsheet,
WhatsApp). This row exists so the app can attach per-camp roles (LNT lead, etc.),
Early Entry allocations, and notifications to the right humans.

```
CampMember
├── Id: Guid
├── CampSeasonId: Guid (FK → CampSeason, ON DELETE CASCADE)
├── UserId: Guid
├── Status: CampMemberStatus (Pending | Active | Removed)
├── RequestedAt: Instant
├── ConfirmedAt: Instant?
├── ConfirmedByUserId: Guid?
├── RemovedAt: Instant?
├── RemovedByUserId: Guid?
└── HasEarlyEntry: bool [survives removal when the holder already entered the event — consumed grants keep counting]
```

- Partial unique index `IX_camp_members_active_unique` on
  `(CampSeasonId, UserId) WHERE Status <> 'Removed'` — at most one live row per
  (season, user). Removed rows are tombstones kept for audit and allow
  re-requesting.
- The request flow is idempotent: a concurrent duplicate insert that races past
  the pre-check is caught (`23505`) and resolved to the winning row.
- Mutations by leads / CampsAdmin (approve, reject, remove) are scoped by the
  authorizing camp id: a member id belonging to a different camp resolves to
  "not found" rather than being mutated cross-camp.
- When a season is rejected or withdrawn, pending requesters receive a
  `CampMembershipSeasonClosed` notification in their saved supported language
  (English fallback), grouped by culture with delivery failures isolated per
  group. Membership rows are not auto-mutated — if the season is reactivated the pending request is still live.

### CampRoleDefinition (catalogue of per-camp roles, issue nobodies-collective#489)

CampsAdmin-managed catalogue. Each row defines a per-camp role (name, slot count,
compliance threshold). Soft-deleted definitions preserve historical assignments
but are hidden from new-assignment UI.

```
CampRoleDefinition
├── Id: Guid
├── Name: string [unique]
├── Slug: string [unique, kebab-case; used in /Camps/Admin/Roles/{slug} and as the per-role component of the derived Google Group key]
├── Description: string? [Markdown]
├── SlotCount: int (default 1) — how many slot rows render per camp-season; soft cap enforced in service
├── MinimumRequired: int (default 1) — slots required for compliance; 0 ≤ MinimumRequired ≤ SlotCount; 0 = role not tracked in the compliance report
├── SortOrder: int — display order on the Camp Edit roles panel
├── DeactivatedAt: Instant? (null = active)
├── SpecialRole: CampSpecialRole (default None) — marks system-managed rows (Lead, Workshop); non-None rows are immutable except SlotCount/Description
├── CreatedAt: Instant
└── UpdatedAt: Instant
```

### CampRoleAssignment (per-season role assignment, issue nobodies-collective#489)

Assigns a `CampMember` to a `CampRoleDefinition` for a specific `CampSeason`.

```
CampRoleAssignment
├── Id: Guid
├── CampSeasonId: Guid (FK → CampSeason, ON DELETE CASCADE)
├── CampRoleDefinitionId: Guid (FK → CampRoleDefinition, ON DELETE RESTRICT)
├── CampMemberId: Guid (FK → CampMember, ON DELETE CASCADE)
├── AssignedAt: Instant
└── AssignedByUserId: Guid (scalar; no nav per design-rules.md, *No cross-domain joins*)
```

- Unique index on `(CampSeasonId, CampRoleDefinitionId, CampMemberId)` — same human cannot hold the same role twice in the same season.
- Service precondition: the linked `CampMember` must have `Status = Active` for the same `CampSeasonId`.
- Cascades: removing a `CampMember` (Leave / Withdraw / Remove paths) clears assignments atomically with the soft-delete, then records role-removal and membership audits.
- The catalogue ships empty. There are no default role definitions — CampsAdmin creates every row via the management UI.

### Enums
```
CampSeasonStatus: Pending(0), Active(1), Full(2), Rejected(4), Withdrawn(5)
CampMemberStatus: Pending(0), Active(1), Removed(2)
CampVibe: Adult(0), ChillOut(1), ElectronicMusic(2), Games(3), Queer(4), Sober(5), Lecture(6), LiveMusic(7), Wellness(8), Workshop(9)
CampNameSource: Manual(0), NameChange(1)
YesNoMaybe: Yes(0), No(1), Maybe(2)
SoundZone: Blue(0), Green(1), Yellow(2), Orange(3), Red(4), Surprise(5)
SpaceSize: Sqm150(0), Sqm300(1), Sqm450(2), Sqm600(3), Sqm800(4), Sqm1000(5), Sqm1200(6), Sqm1500(7), Sqm1800(8), Sqm2200(9), Sqm2800(10)
KidsVisitingPolicy: Yes(0), DaytimeOnly(1), No(2)
PerformanceSpaceStatus: Yes(0), No(1), WorkingOnIt(2)
AdultPlayspacePolicy: Yes(0), No(1), NightOnly(2)
ElectricalGrid: Yellow(0), Red(1), Norg(2), OwnSupply(3), Unknown(4)
```

## Registration Workflow

```
Authenticated User
        │
        ▼
┌───────────────────┐     Season
│ Check open season │──── closed ──→ Redirect with error
└─────────┬─────────┘
          │ open
          ▼
┌───────────────────┐
│ Fill registration │
│ form              │
└─────────┬─────────┘
          │
          ▼
┌───────────────────┐
│ Create Camp       │
│ + CampSeason      │
│ (Status=Pending)  │
│ + CampMember      │
│ (Status=Active)   │
│ + CampRoleAssign. │
│ (Camp Lead role)  │
└─────────┬─────────┘
          │
          ▼
┌───────────────────┐
│ Redirect to       │
│ Detail page       │
└───────────────────┘
```

## Season Approval Workflow

```
                ┌─────────┐
                │ Pending │
                └────┬────┘
                     │
       ┌─────────────┼──────────────┐
       │             │              │
  ┌────▼────┐  ┌─────▼─────┐  ┌────▼─────┐
  │ Active  │  │ Rejected  │  │Withdrawn │
  └────┬────┘  └───────────┘  └────┬─────┘
       │                           │
  ┌────┼─────┐                Reactivate
  │          │                (CampsAdmin only)
┌─▼──┐ ┌────▼─────┐               │
│Full│ │Withdrawn │               │
└─┬──┘ └──────────┘               │
  │                                │
Reactivate                    ┌────▼────┐
(CampsAdmin only)               │ Pending │
  │                            └─────────┘
┌─▼───────┐
│ Active  │
└─────────┘
```

Transitions:
- Pending → Active (admin approves)
- Pending → Rejected (admin rejects)
- Pending → Withdrawn (lead withdraws)
- Active → Withdrawn (lead withdraws)
- Active → Full (lead or CampsAdmin marks full via `MarkFull`)
- Full → Active (CampsAdmin reactivates)
- Withdrawn → Pending (CampsAdmin reactivates; requires re-approval)

Note: `Full` is informational only — it does not gate join requests. A camp lead or CampsAdmin marks an Active season Full via `POST /Camps/{slug}/MarkFull/{seasonId}` (`CampService.MarkSeasonFullAsync` → `CampSeason.MarkFull`, both guarded to accept only Active seasons).

## Authorization

| Action | Required Role |
|--------|---------------|
| Browse camps | Public (AllowAnonymous) |
| View camp details | Public (AllowAnonymous) |
| Register camp | Authenticated |
| Edit camp | Camp Lead, CampsAdmin, or Admin |
| Opt-in to season | Camp Lead, CampsAdmin, or Admin |
| Upload/delete images | Camp Lead, CampsAdmin, or Admin |
| Approve/reject season | CampsAdmin or Admin |
| Open/close season | CampsAdmin or Admin |
| Set name lock date | CampsAdmin or Admin |
| Delete camp | Admin only |
| Manage role definitions (create/edit/deactivate/reactivate) | CampsAdmin or Admin |
| Assign / unassign per-camp role | Camp Lead, CampsAdmin, or Admin |
| Add active member to camp (lead-driven shortcut) | Camp Lead, CampsAdmin, or Admin |
| View role assignments | Authenticated users only (no anonymous render) |
| Role-staffing compliance matrix | CampsAdmin, Board, Admin, or any team/sub-team coordinator (`CampsPolicies.Compliance`) |
| View the Barrios admin pages (read-only) | Board (`CampsPolicies.Read`), CampsAdmin, or Admin |
| JSON API | Public (AllowAnonymous) |

## URL Structure

| Route | Description |
|-------|-------------|
| `GET /Camps` | Public camp listing |
| `GET /Camps/{slug}` | Camp detail page |
| `GET /Camps/{slug}/Season/{eventSettingsId}` | Camp detail for the season at a specific event |
| `GET /Camps/Register` | Registration form |
| `POST /Camps/Register` | Submit registration |
| `GET /Camps/{slug}/Contact` | Facilitated contact form for camp leads |
| `POST /Camps/{slug}/Contact` | Send facilitated message to camp leads |
| `GET /Camps/{slug}/Edit` | Edit form (camp metadata only — links to Members for role/membership management) |
| `POST /Camps/{slug}/Edit` | Submit edits |
| `GET /Camps/{slug}/Edit/Members` | Members + roles management (pending requests, active members, role assignments) |
| `POST /Camps/{slug}/OptIn/{eventSettingsId}` | Opt-in to the season for an event |
| `POST /Camps/{slug}/Withdraw/{seasonId}` | Lead withdraws a season |
| `POST /Camps/{slug}/MarkFull/{seasonId}` | Lead or CampsAdmin marks an Active season Full |
| `POST /Camps/{slug}/HistoricalNames/Add` | Manually add a historical name |
| `POST /Camps/{slug}/HistoricalNames/Remove/{nameId}` | Remove a historical name |
| `POST /Camps/{slug}/Images/Upload` | Upload image |
| `POST /Camps/{slug}/Images/Delete/{imageId}` | Delete image |
| `POST /Camps/{slug}/Images/Reorder` | Reorder images |
| `POST /Camps/{slug}/Members/Request` | Request membership for the current season |
| `POST /Camps/{slug}/Members/Withdraw/{campMemberId}` | Withdraw a pending membership request |
| `POST /Camps/{slug}/Members/Leave/{campMemberId}` | Leave an active membership |
| `POST /Camps/{slug}/Members/Approve/{campMemberId}` | Lead/CampsAdmin approves a pending request |
| `POST /Camps/{slug}/Members/Reject/{campMemberId}` | Lead/CampsAdmin rejects a pending request |
| `POST /Camps/{slug}/Members/Remove/{campMemberId}` | Lead/CampsAdmin removes an active member |
| `POST /Camps/{slug}/Members/{campMemberId}/EarlyEntry` | Grant / revoke Early Entry on a member |
| `GET /Camps/Admin` | Admin dashboard |
| `POST /Camps/Admin/Approve/{seasonId}` | Approve season |
| `POST /Camps/Admin/Reject/{seasonId}` | Reject season |
| `POST /Camps/Admin/OpenSeason/{eventSettingsId}` | Open registration for an event |
| `POST /Camps/Admin/RegistrationInfo/{eventSettingsId}` | Save an event's Register page info |
| `POST /Camps/Admin/CloseSeason/{eventSettingsId}` | Close registration for an event |
| `POST /Camps/Admin/SetNameLockDate` | Set name lock date |
| `GET /Camps/Admin/Export` | Export camps CSV |
| `POST /Camps/Admin/Delete` | Delete camp (Admin only; campId as form field) |
| `POST /Camps/Admin/Reactivate/{seasonId}` | CampsAdmin reactivates a season (Full→Active, Withdrawn→Pending) |
| `POST /Camps/Admin/SetCampSeasonEeSlotCount/{seasonId}` | Set a season's Early Entry slot cap |
| `GET /Camps/Admin/Roles` | List role definitions |
| `GET /Camps/Admin/Roles/{slug}` | Cross-camp roster for one role definition (assignees + mailto to the derived group email) |
| `GET/POST /Camps/Admin/Roles/Create` | Create role definition |
| `GET/POST /Camps/Admin/Roles/{id}/Edit` | Edit role definition |
| `POST /Camps/Admin/Roles/{id}/Deactivate` | Soft-delete role definition |
| `POST /Camps/Admin/Roles/{id}/Reactivate` | Reactivate a soft-deleted role definition |
| `POST /Camps/Admin/SeedSystemRoles` | Idempotent seeding of missing `CampSpecialRole` definitions (button renders only while one is missing) |
| `GET /Camps/Admin/Compliance` | Role-staffing compliance matrix (`CampComplianceController`): barrios × role definitions grid, defaults to the active event |
| `POST /Camps/{slug}/Members/Add` | Lead-adds-active-member shortcut |
| `POST /Camps/{slug}/Roles/AssignByUser` | Picker-driven assign: adds the human as a member (if needed) and assigns the role in one step |
| `POST /Camps/{slug}/Roles/Assign` | Legacy assign by existing `campMemberId` |
| `POST /Camps/{slug}/Roles/{assignmentId}/Unassign` | Unassign role (controller verifies cross-camp ownership) |
| `GET /api/camps/{year}` | JSON API: camps for year |
| `GET /api/camps/{year}/placement` | JSON API: placement data |

## Related Features

- [Authentication](../../../Humans.Auth/Docs/features/authentication.md) - User identity for camp registration and lead management
- [Teams](../../../Humans.Teams/Docs/features/Teams-feature.md) - Similar self-organizing group concept; camps are event-specific
- [Administration](../../../../../docs/features/global/administration.md) - Admin role provides full camp management access
