# Freshness sweep: 2026-12-02

**Mode:** diff (unattended)
**Previous anchor:** `42e6082e`
**New anchor:** `967fc7b6` (upstream/main)
**Worktree base:** `origin/main` @ `f3d450e0` (frozen at start; contains upstream/main)
**Diff window:** 669 files. Big themes: General Assembly agenda, elections and ranked ballots, announce preview and send to me; legacy Google-sync audit columns dropped; things-to-do shows pending items only; accessibility statement page.

**Result:** 21 editorial docs and 5 mechanical entries updated. `diff-mode.sh` passes 17/17; `run-all.sh` passes 9/9.

## Updated automatically

- `reforge-history`: new days appended.
- `dev-stats`: 3 days appended (reforge class counts for all 3).
- `dependency-graph`: regenerated, no change.
- `docs-readme-index`: added the General Assembly agenda feature row.
- `authorization-inventory`: Governance assembly admin actions (AnnouncePreview, AnnounceToMe, OpenVoting, StopVoting) and AboutController.Accessibility.
- `service-data-access-map`: checked, no change.
- `guid-reservations`: checked, no new seed GUIDs.
- `about-page-packages`: checked, page already matches Directory.Packages.props.

## Editorial drift fixed

- `src/Sections/Humans.Governance/Docs/features/general-assembly.md`: Announce Preview / Send to me; multi-seat counting and ranking screen no longer listed as not built.
- `src/Sections/Humans.Governance/Docs/features/assembly-votes.md`: agenda items send no per-vote opened email; board elections and the Assembly link no longer out of scope; dropped the copied GovernanceEmails message list.
- `src/Sections/Humans.Governance/Docs/Governance.md`: AssemblyVoteOpened never sent for agenda items; GeneralAssemblyVotingOpened goes once per assembly.
- `docs/guide/Governance.md`: General Assembly agenda pages, the one email, ranked ballots, seat-by-seat results, admin announce/preview/open/stop; trigger added.
- `src/Sections/Humans.Audit/Docs/Audit.md`, `features/audit-log.md`: legacy Google-sync columns are dropped (DropLegacyGoogleSyncColumns).
- `docs/guide/Issues.md`, `docs/features/global/administration.md`: Onboarding queue is Consent Admin and Users Admin; ShiftsAdmin no longer claims it.
- `docs/guide/Onboarding.md`: things-to-do screenshot caption, finished steps drop off.
- `src/Sections/Humans.Calendar/Docs/features/community-calendar.md`, `docs/guide/Calendar.md`: announced General Assemblies in feeds; new-event time zone defaults to the picked zone.
- `src/Sections/Humans.Cantina/Docs/Cantina.md`, `features/daily-roster.md`, `features/dietary-nudge.md`: dropped references to removed legacy food columns; gate opening date is Settings' `EventSettingsInfo`.
- `src/Sections/Humans.Shifts/Docs/features/47-volunteer-tracking.md`: page gated by ShiftsPolicies.Read, writes by ManageVolunteers.
- `src/Sections/Humans.Teams/Docs/Teams.md`, `src/Sections/Humans.Workgroups/Docs/Workgroups.md`: removed Teams/Governance contract references the csproj files dropped.
- `docs/sections/admin-shell.md`: Board's Governance sidebar gains General Assemblies.
- `src/Humans.Web/Docs/Shell.md`: /Accessibility statement frame.
- `docs/features/global/gdpr-export.md`: AssemblyVoteCandidacies slice and its erasure rule.
- `docs/architecture/conventions.md`: dropped removed TeamJoinRequest example; voting count cache example points at CachingGovernanceManagement; the navbar hash is the only version string in the UI.

## Dead trigger globs

None (`verify-triggers.sh`: repaired 0, unresolved 0).

## Pruned

Nothing. `docs/plans/2026-08-07-fk-cut-inventory.md` is still cited by the NoDestructiveMigrationOps baseline; `users-decomposition-plan.md` and `tasks-section-design.md` are under 60 days old.

## Unmarked editorial (add `freshness:triggers`)

Unchanged from the last report: the Tickets checkout docs, Stripe mirror, Surveys feature docs, Tasks feature, Backdoor finance API and MCP, SEPA payout, notification API, and the section CONTEXT.md glossaries.

## Questions (Needs Peter, in the PR body)

1. `authentication.md` role tables hand-copy the RoleCatalog and "ShiftsAdmin: Assists new humans" looks stale (pre-existing). Delete the tables or fix the row?
2. `conventions.md` View Components caching still says aggregate counts use an inline 1-2 minute TTL in the owning service; the only live example is now a decorator. Keep, or reword as "decorator, or an allowlisted short TTL"?
3. `notification-board.md` migration table lacks the Surveys, Workgroups and Tasks things-to-do sources. Add rows or leave the spec as is?

## Proposed for review

None. All candidates resolved this sweep.

## Skipped (errors)

None.
