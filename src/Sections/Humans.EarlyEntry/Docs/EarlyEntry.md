<!-- freshness:triggers
  src/Sections/Humans.EarlyEntry/**
  src/Sections/Humans.Camps/Section.cs
  src/Sections/Humans.Camps/Services/CachingCampService.cs
  src/Sections/Humans.Camps/Services/CampService.cs
  src/Sections/Humans.Shifts/Section.cs
  src/Sections/Humans.Shifts/Services/VolunteerTrackingExportService.cs
  src/Sections/Humans.Shifts/Services/ShiftEarlyEntryProjection.cs
  src/Sections/Humans.Teams/Section.cs
  src/Sections/Humans.Teams/Services/TeamService.cs
  src/Sections/Humans.Gate/Services/GateService.cs
  src/Sections/Humans.Scanner/Controllers/ScannerController.cs
  src/Sections/Humans.Tickets.Contracts/TicketStubInfo.cs
  src/Sections/Humans.Tickets/ViewComponents/MyTicketStubsViewComponent.cs
  src/Sections/Humans.Tickets/ViewComponents/TicketHoldingsViewComponent.cs
  src/Sections/Humans.Tickets/Controllers/TicketBuyController.cs
  src/Sections/Humans.Camps/Services/ICampManagement.cs
  tests/Humans.EarlyEntry.Tests/**
  tests/Humans.Integration.Tests/Controllers/EarlyEntryPageRenderTests.cs
-->
<!-- freshness:flag-on-change
  Re-read the provider fan-out contract: EE is derived data with no table of its own, so
  every invariant here is about who contributes grants.
-->

# Early Entry — Section Invariants

Cross-source Early Entry (EE): who may enter the site before gates open, on which day, and
because of what. The section owns no data — it fans out over every contributing section.

## Concepts

- An **EE grant** (`EarlyEntryGrant`) is one source's claim that a human may enter on a given
  `LocalDate`, with a display label `Source` (`"Camp: Flaming Lotus"`, `"Shift: Flags"`,
  `"{TeamName}: {ProjectName}"`) rendered verbatim. A projection, never a row this section stores.
- An **EE provider** (`IEarlyEntryProvider`) is a section that contributes grants; one with
  nothing to contribute returns an empty list.
- A **roster row** (`EarlyEntryRosterRow`) is one human's grants collapsed: earliest date, the
  distinct source labels, and `HasMultiple` when more than one source grants them EE — the flag
  the roster uses to surface reallocatable slots.
- **User EE** uses the same `EarlyEntryRosterRow` as the roster, including `UserId` and `HasMultiple`, or `null` when the human holds none.

## Data Model

None — no tables, no `DbContext`. Every grant is derived at read time from the contributing
sections' own data.

## Routing

`/Shifts/Admin/EarlyEntry` — the cross-source roster. The URL predates the section and is kept
verbatim; the nav entry is the section's own "Early Entry" group. The route is no ownership claim.

- `GET /Shifts/Admin/EarlyEntry?from=&to=` — the roster plus **arrivals by day**: per entry date, how many arrive
  and how many are on site by then. Both dates are optional and inclusive, and filter on each human's earliest entry date.
- `GET /Shifts/Admin/EarlyEntry/Xlsx?from=&to=` — the same range as a workbook: an "Arrivals by day" sheet and a
  "Roster" sheet (entry date, burner name, sources). Legal names stay on the page: a downloaded file travels beyond
  Humans and nobody planning arrivals needs them. Every download writes an
  `EarlyEntryRosterExported` audit row naming the actor, row count and range.

## Actors & Roles

| Actor | Capabilities |
|-------|--------------|
| Any authenticated human | Sees their own EE date on their own profile sidebar (`EarlyEntryCardViewComponent`, an `IUserPart` on `UserPartSlots.ProfileSidebar`), ticket or not, and on ticket-stub surfaces (homepage strip, holdings, my-tickets page). The stub and holdings view components answer for the user they are invoked with; an admin profile view shows the profiled user's. |
| Gate / Scanner staff | Sees the *scanned attendee's* EE on the gate card (`ScannerController`, `GateService`). |
| `EarlyEntryPolicies.Roster` (Admin, Board, EarlyEntryAdmin, TeamsAdmin, and any system role carrying `EarlyEntry.View` or `EarlyEntry.Manage`) | Reads the full cross-source roster at `/Shifts/Admin/EarlyEntry`. |
| `EarlyEntryPolicies.Manage` (Admin, EarlyEntryAdmin) | Downloads the roster spreadsheet. Board membership alone grants no export access. |
| `EarlyEntryAdmin` | The grantable role this section declares (`EarlyEntryRoles`): grants, edits and revokes early-entry grants on any team with early entry enabled. Also reads and downloads the roster from the admin shell's Early Entry group. |

## Invariants

- The section owns no tables and injects no repository; the orchestrator's only dependency is
  the provider fan-out. Its one write is the export audit row, through the Audit crosscut.
- The fan-out is sequential — a simplicity choice, not a thread-safety requirement
  (design-rules.md, *Crosscuts, orchestrators and fan-out*); each provider reads through its own section.
- **Nothing outlives the request.** The scoped service fans out over the providers once per
  request scope, so a grant written in any contributing section shows
  on the next request and no section has to tell this one about its writes
  (`EarlyEntryServiceTests.GetForUserAsync_SameScope_GathersOnce`,
  `EarlyEntryArchitectureTests.Section_RegistersOrchestratorPerRequest`).
- An arrival day's **on site** count runs over the whole roster, so a range that starts mid-way still
  counts the people who arrived before it (`EarlyEntryRosterControllerTests.Index_DateRange_OnSiteCountsEarlierArrivals`).
  It assumes nobody leaves before the gate opens.
- Per human: earliest date wins, sources are distinct and ordinal-compared in provider order,
  and `HasMultiple` is `Sources.Count > 1`.
- The roster is gated by the section's own `EarlyEntryPolicies.Roster`: the system-wide permission
  `EarlyEntry.View`, declared here through `ISectionPermissions` with `AdminRoles: [Board, EarlyEntryAdmin]`, so
  Admin, Board and Early Entry Admin hold it in code and any other system role holds it once Admin ticks it onto the
  role (Auth's `/Auth/Admin/Roles/Permissions`). `Manage` includes `View` on the same noun, so whoever holds Teams'
  `EarlyEntry.Manage` (a team's early-entry grants) on every team also holds it: Teams Admin in code, and any system
  role carrying that key. Holding `EarlyEntry.Manage` on one team, as its coordinator does, opens no roster (Peter,
  2026-12-19: accepted, no key or guard added to prevent it). The spreadsheet download stays role-gated (`EarlyEntryPolicies.Manage`).
  Early entry references no Shifts or Permissions project; the permission contracts are in Base.
- The roster is an admin page with inline English
  ([`localization-admin-exempt`](../../../../memory/code/localization-admin-exempt.md)). The member-facing
  profile card and the roster permission's title and blurb are localized through `EarlyEntryResource` in all seven
  cultures.

## Negative Access Rules

- The profile card renders only for `ProfileCardViewMode.Self`; any other viewer gets nothing, even if a
  host page puts it in front of them (`EarlyEntryCardViewComponentTests.InvokeAsync_OtherViewer_RendersNothing`).
- The stub and holdings view
  components answer for the user they are invoked with, so who may see another member's EE
  there is the invoking page's gate, not this section's. The gate card is the deliberate
  staff-facing exception.
- A human without Admin, Board, EarlyEntryAdmin, TeamsAdmin or a system role carrying `EarlyEntry.View` or `EarlyEntry.Manage` **cannot** reach
  `/Shifts/Admin/EarlyEntry`; Shifts Admin alone cannot (`RosterPolicyTests`).
- The section exposes no write path, so no write **cannot**-clause applies.

## Triggers

None. Every request derives grants live from the providers, so a camp EE flag, a build-shift
signup, a team grant, a team flag or rename, a shift edit or an event-settings save shows on
the next request with no signal to this section.

## Cross-Section Dependencies

Outbound (the `.csproj` references `Humans.Base` only):

- **Users** — `IUserService` through `HumansControllerBase.FindUserInfoByIdAsync`, for the
  roster's legal-name column.

Inbound, all through `Contracts/`:

- **Camps** — `CachingCampService` implements `IEarlyEntryProvider`.
- **Shifts** — `VolunteerTrackingExportService` implements `IEarlyEntryProvider`.
- **Teams** — `TeamService` implements `IEarlyEntryProvider`; only grants explicitly bound to the active Settings event contribute. Unassigned legacy grants require operator review in Teams before contributing.
- **Gate** — `GateService` calls `IEarlyEntryService.GetForUserAsync` for the scanned attendee.
- **Scanner** — `ScannerController` calls `GetForUserAsync` for the scanned attendee.
- **Tickets** — `MyTicketStubsViewComponent`,
  `TicketHoldingsViewComponent` and `TicketBuyController` (the my-tickets page, `Mine`) call
  `GetForUserAsync` for the viewer.

## Architecture

**Owning services:** `EarlyEntryService` (orchestrator, Scoped, no decorator)
**Owned tables:** None — orchestrator over every registered `IEarlyEntryProvider`.
**Status:** (A) Migrated.

### Cross-section read interface

The whole outward surface is read-only, so there is no read/write split to make. The
contracts live in `Contracts/`, the house shape (design-rules.md, *Layers and projects*).

| Read interface | Methods | Notes |
|---|---:|---|
| `IEarlyEntryService` | 2 | `GetRosterAsync`, `GetForUserAsync` — both live |

### For (A) Migrated sections

- **No repository, no `DbContext`.**
- **Decorator decision** — Option A, no decorator. A per-human cache here could only be kept
  true by every contributing section evicting it on its writes; a request costs one provider
  pass (a few small queries), which this scale affords on every ticket page and gate scan.
- **Cross-section calls** — `IUserService`.
- **Architecture test** — `tests/Humans.EarlyEntry.Tests/EarlyEntryArchitectureTests.cs`; the
  rendered page is pinned by `tests/Humans.Integration.Tests/Controllers/EarlyEntryPageRenderTests.cs`
  (a PR check).
