# section-doctor — Permissions — 2026-12-10

- Invocation: unattended (coordinator relay in Claude project thread: follow README as unattended run)
- Anchor commit: `f84736759` (origin/main at branch point); branch `section-doctor/2026-12-10T061315Z`.
- Budget: 2.5h.
- PR: peterdrier/Humans#3024

## Assessment summary

Mode light: the main thread read the whole section, with Freshness and Tests dispatched. The section does what its docs say: one engine answers "may this person do this here?" from the sources' caches and Auth's roles, and a read-only admin page shows who holds what. No behaviour defect was found. The admin overview restated the engine's holding rule instead of sharing it, so the page could drift from the real check. The docs and one contract summary had not caught up with Workgroups becoming an owner kind and a source. Several engine rules (admin on an inactive owner, unknown owners, unlisted kinds) were pinned by no test.

Detectors on main: clean. Cache bypass: no cache.

Independence check: pass. Finding 1 came from the target's structure (one holding rule), not from a tool.

- 2026-12-10 session: cloud run with the SDK; no live render (UI untouched).
- 2026-12-10 session: the harness names a `claude/` branch for this thread; the run used `section-doctor/<TS>` as this skill requires, as earlier runs from project threads did.

## Findings

Numbered as in the ranked list.

1. The admin overview restated the engine's holding rule (active, not system, top-level-only, coordinator or listed key) instead of sharing it. Fixed: `PermissionService.HoldingGrants`, called by the engine and `PermissionOverviewService.BuildScopedGrants`; reviewer approved.
2. Doc drift: Permissions.md named only `Team` as an owner and claimed every kind key is a const in its section's contracts (Workgroup's is internal, Surveys keeps a copy); the `IPermissionSource` summary named only Roles and Tasks as sources; data-access.md called `PermissionHandler` the in-section caller and left out its `IUserService` read. Fixed.
3. Engine rules pinned by no test: admin on an inactive owner, a parent holding on an inactive child, a listed top-level-only key on a child owner, an owner missing from its tree (admin included), an owner of a kind the permission does not list. Fixed: rows in `PermissionServiceTests.HasAsync_FollowsTheRules` and `PermissionServiceTests.HasAsync_UnlistedOwnerKind_ReturnsFalse`.
4. Chaff SLOP0005 on the throw assertions in `PermissionServiceTests`. Fixed: they check the parameter name and the message.
5. The `/Permissions/Admin` role set and its deny path are pinned by no test; the policy lives in the Shell and only the policy name is checked here. Not ledgered: `BoardReadsEverythingTests` covers read/manage policy pairs, and a single-policy role test would restate the one `RequireRole` line.
6. `PermissionsController.Admin` works out the selected person's keys and the stat-tile figures from the overview's grants. Borderline presentation on an admin-only read; left.
7. `IPermissionService.Permissions` has no caller outside the section. Raised in the section review; Peter said yes on 2026-12-10, so it left the interface and the overview builds the list from the declarations.

## Debt verified

No open rows in Docs/debt.yml (preflight skipped 3f).

## Worked

- Finding 1: holding rule shared (reviewer `doctor-reviewer`, opus high, APPROVE; it checked equivalence of the engine and overview paths, the shape against code-review-rules.md, the blast of removed names, and that no SLOP warning was added).
- Finding 2: doc drift fixed by a sonnet executor; no additions beyond the listed findings. The prose gate then flagged the owner key bullet's typed count, removed.
- Findings 3 and 4: tests added and assertions tightened.
- Issues: none commented (no open Permissions issues on peterdrier/Humans).

## Skipped

- Findings 5, 6 and 7, as above.
- Optional: the `IOwnerKind` summary's example names only Teams; not false.

## Retro

The selector picked well: a new section with no run, small enough for light mode.

Wasted motion: the session title and the thread title are one field here, so renaming the thread already set it; the separate session-title step was skipped.

Striking revealed nothing the assessment missed. The trace gate resolved `PermissionService.Grants` before that method existed, because every segment matched somewhere else in the tree (a section is named Grants); the method was named `HoldingGrants` partly to avoid that collision.

Target diff: first target, nothing to diff against.

## Needs Peter

None.

## File coverage

| Path | Disposition |
|---|---|
| `src/Sections/Humans.Permissions/Authorization/PermissionHandler.cs` || reviewed |
| `src/Sections/Humans.Permissions/Contracts/IOwnerKind.cs` || reviewed |
| `src/Sections/Humans.Permissions/Contracts/IPermissionService.cs` || reviewed |
| `src/Sections/Humans.Permissions/Contracts/IPermissionSource.cs` | changed |
| `src/Sections/Humans.Permissions/Contracts/ISectionPermissions.cs` || reviewed |
| `src/Sections/Humans.Permissions/Contracts/Permission.cs` || reviewed |
| `src/Sections/Humans.Permissions/Contracts/PermissionRequirement.cs` || reviewed |
| `src/Sections/Humans.Permissions/Contracts/PermissionsPolicies.cs` || reviewed |
| `src/Sections/Humans.Permissions/Controllers/PermissionsController.cs` || reviewed |
| `src/Sections/Humans.Permissions/Docs/Permissions.md` | changed |
| `src/Sections/Humans.Permissions/Docs/authorization.md` || reviewed |
| `src/Sections/Humans.Permissions/Docs/data-access.md` | changed |
| `src/Sections/Humans.Permissions/Docs/health.md` | changed |
| `src/Sections/Humans.Permissions/Humans.Permissions.csproj` || reviewed |
| `src/Sections/Humans.Permissions/Models/PermissionsAdminViewModel.cs` || reviewed |
| `src/Sections/Humans.Permissions/Section.cs` || reviewed |
| `src/Sections/Humans.Permissions/Services/IPermissionOverviewService.cs` || reviewed |
| `src/Sections/Humans.Permissions/Services/PermissionOverviewService.cs` | changed |
| `src/Sections/Humans.Permissions/Services/PermissionService.cs` | changed |
| `src/Sections/Humans.Permissions/Views/Permissions/Admin.cshtml` || reviewed |
| `src/Sections/Humans.Permissions/Views/_ViewImports.cshtml` || reviewed |
| `tests/Humans.Permissions.Tests/Humans.Permissions.Tests.csproj` || reviewed |
| `tests/Humans.Permissions.Tests/PermissionHandlerTests.cs` || reviewed |
| `tests/Humans.Permissions.Tests/PermissionServiceTests.cs` | changed |
| `tests/Humans.Permissions.Tests/PermissionsControllerTests.cs` || reviewed |

## Threads

| Thread | How it ran | Model | Findings |
|---|---|---|---|
| Shape | main |  | 2 |
| Behavior & bugs | main |  | 0 |
| Controller intent | main (light mode) |  | 1 |
| Freshness | subagent (`doctor-reader`) | opus low | 6 |
| Conformance | detectors on main; clean |  | 0 |
| Tests | subagent (`doctor-reader`) | opus low | 7 |
| Prose & surface | main (light mode) |  | 0 |
| History | main (light mode) |  | 0 |
| Comments | main (light mode) |  | 1 |
| Inbox | fetch on main; not dispatched (no open issues). peterdrier/Humans: covered. nobodies-collective/Humans: not covered: probe returned 403 |  | 0 |

