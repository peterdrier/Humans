<!-- freshness:triggers
  src/Sections/Humans.Teams/**
  src/Sections/Humans.Teams.Contracts/**
  src/Humans.Base/Constants/SystemTeamIds.cs
-->
<!-- freshness:flag-on-change
  Department/sub-team hierarchy rules, system-team automation, coordinator-vs-manager scope, hidden/promoted team visibility, and SystemTeamIds constants — review when Teams services/entities/controllers/auth handlers change.
-->

# Teams — Section Invariants

Departments and sub-teams, their members, join requests, named role slots, team pages, early-entry grants, and the system teams computed from other sections' facts.

Internal membership results report success or a refusal key; join requests and memberships remain repository-owned. Page summaries carry the display name and slug consumed by their controllers.

## Purpose

- **Purpose.** Teams is how the collective organises people around shared work. It holds who belongs to which department or project, who coordinates it, which named roles exist and who fills them, and it keeps the computed system teams (Volunteers, Coordinators, Barrio Leads) in step with the facts other sections hold.
- **What good looks like.** Any section can ask "which teams exist, who is in them, who coordinates them" from one cached read, without knowing how Teams stores it. Every membership change a person or the sync makes is audited and reaches Google. A coordinator runs their own team without an admin; an admin never has to fix a system team by hand.
- **Deliberate choices.** One level of nesting only. System teams are computed, never edited. Hidden teams exist for privacy-sensitive groups and are invisible to everyone but Admin, Board and TeamsAdmin, in search too. Google resources belong to Google; Teams only says who should have access.
- **Out of scope.** Shift rotas (Shifts), Google resource administration (Google), the early-entry roster itself (EarlyEntry), tier applications and the governance bodies (Governance).

## Concepts

- A **Department** is a team with no parent. A **Sub-Team** sits under exactly one department; only one level of nesting is allowed.
- **System teams** (Volunteers, Coordinators, Barrio Leads) are computed by the system-team sync; nobody adds or removes their members by hand. The Board, Asociados and Colaboradors teams now belong to Governance's bodies: Teams no longer syncs them or claims their Google group and files (`TeamService.GovernanceBodyTeamIds`), and the retired `teams.retire-governance-bodies` handover, which start-up runs where it has not run, deactivates them, ending their memberships with an audit entry per member. The `teams.remove-governance-body-roles` handover, retired the same way, deletes any role slots left on them, with an audit entry per holder, because a filled slot blocks deleting the team row. Both are in `Data/GovernanceBodyHandovers.cs`.
- **Moving the old roles to Roles** (`teams.move-roles` on `/Debug/Backfills`): every active, non-system team's old roles go to Roles through `IRoleWrite.ImportAsync`, one role at a time, keeping the role's id, slots and holders' assigned times; `IsManagement` becomes the coordinator role. Once a role has landed, its old rows are deleted (audited), so a second Apply never undoes edits made on the new pages. A role whose id is already in Roles only has its old rows deleted (crash retry). A role of the same name made by hand in Roles gets only its missing holders. The review screen lists one row per person, or `(vacant)` for an empty role. A role waits, listed with the reason, when its name gives no link or the same link as another old role on the team, when its link is taken by a different role in Roles, when a same-name role in Roles differs on coordinator or public or has too few free slots, or when it is the management role and the team already has a differently named coordinator role in Roles. Former members (`LeftAt` set) and deleted accounts are not seated; merged accounts are seated once, as the survivor. System and inactive teams' roles stay until the drop PR.
- A **Coordinator** holds the management role on a department: full authority over the department and its sub-teams, including Google resources. Coordinators are members of the Coordinators system team.
- A **Sub-team Manager** holds the management role on a sub-team: members, join requests, roles, shifts and the page of that sub-team only. Managers have no authority over Google resources, the parent department or sibling sub-teams, and are not added to the Coordinators system team.
- A **Team Page** is the Markdown page of a department, public or member-facing, with up to three calls to action.
- A **hidden team** (`IsHidden`) is excluded from ordinary team discovery; the precise visibility and self-profile exception are defined under Invariants. A **sensitive team** (`IsSensitive`) is an admin-only flag that adds a confirmation step before adding or approving a member.
- **Send as team** relays a one-off message from a coordinator to another member on behalf of a team, with replies going to the team's Google Group.

## Data Model

### Team

**Table:** `teams`

Name, slug and optional custom slug, description, approval mode, parent, system-team type, Google Group prefix, and the flags `IsActive`, `IsHidden`, `IsSensitive`, `IsPromotedToDirectory`, `HasBudget`, `EarlyEntryEnabled`, `IsPublicPage`, `ShowCoordinatorsOnPublicPage`. Page content lives on the row (`PageContent`, `PageContentUpdatedAt`, `PageContentUpdatedByUserId`, `CallsToAction` as JSONB). Aggregate-local navs: `ParentTeam`, `ChildTeams`, `Members`, `EarlyEntryGrants`, `JoinRequests`, `RoleDefinitions`.

### TeamMember

**Table:** `team_members`

One membership of a human in a team, with `TeamMemberRole` and `JoinedAt`/`LeftAt`. Ended memberships are kept as history.

### TeamJoinRequest / TeamJoinRequestStateHistory

**Tables:** `team_join_requests`, `team_join_request_state_history`

A request to join an approval-required team (`Pending → Approved / Rejected / Withdrawn`), with the requester's message and the reviewer's notes, both at most 2,000 characters. The state history is append-only per design-rules.md, *Append-only entities*. `TeamJoinRequestStatus` is internal in `Domain/`; only Teams uses it in production. Requests and history store the unchanged names `Pending`, `Approved`, `Rejected` and `Withdrawn` as required strings of at most 50 characters; their enum values remain 0–3. `TeamService` owns review and withdrawal workflows; repository writes persist their transitions, and approval saves the request, new membership and any Google outbox event together.

### TeamRoleDefinition / TeamRoleAssignment

**Tables:** `team_role_definitions`, `team_role_assignments`

Named role slots on a team: name, description, slot count, a `SlotPriority` per slot, sort order, `IsManagement`, `IsPublic`, `RolePeriod`, and nullable `EstimatedHours` (non-negative whole hours a year; informational, gates nothing). Role names are unique per team. An assignment puts a team member in one slot of one definition.

### TeamEarlyEntryGrant

**Table:** `team_early_entry_grants`

One event-scoped early-entry grant: a human may enter on a date for a named project, on a team with `EarlyEntryEnabled`. `EventSettingsId` identifies the Settings event and is nullable only for legacy grants awaiting review. Only grants for the active event contribute to the EarlyEntry roster as `"{TeamName}: {ProjectName}"`; dates and years never infer an event.

### Enums

- `SystemTeamType`: `None`, `Volunteers`, `Coordinators`, `Board`, `Asociados`, `Colaboradors`, `BarrioLeads`.
- `RolePeriod` (stored as string): `YearRound`, `Build`, `Event`, `Strike`; filters the roster.
- `SlotPriority`: `None`, `Critical`, `Important`, `NiceToHave`. Badge colours for both are registered in `Section.Register` through `EnumBadgeMap`.

### SystemTeamIds (constants)

| Constant | Value |
|----------|-------|
| Volunteers | `00000000-0000-0000-0001-000000000001` |
| Coordinators | `00000000-0000-0000-0001-000000000002` |
| Board | `00000000-0000-0000-0001-000000000003` |
| Asociados | `00000000-0000-0000-0001-000000000004` |
| Colaboradors | `00000000-0000-0000-0001-000000000005` |
| BarrioLeads | `00000000-0000-0000-0001-000000000006` |

## MCP

`teams` reads the browser directory or a team page by slug/id. The page service owns hidden-team and profile visibility. The managed filter also includes accessible, non-promoted sub-teams. Member exports contain only ids, burner names and team roles.

`team_manage` is discovered by TeamsAdmin, Admin and people holding `Teams.Manage` somewhere. Each page edit checks that permission on the target team. `page` updates Markdown and calls to action. Omitted values preserve existing content, links and public-page settings, and explicit empty values clear content or links. `add` and `edit` require the same TeamsAdmin/Admin policy as browser team settings. Add creates an approval-required department or sub-team without a Google Group. Edit changes only name/description. These actions neither assign people nor change permissions, visibility or hierarchy of existing teams. Successful writes record the real actor. See [department planning MCP](features/department-planning-mcp.md).
## Routing

`TeamController` (`[Route("Teams")]`) serves the member-facing and TeamsAdmin pages. `TeamAdminController` (`[Route("Teams/{slug}")]`) serves per-team management through `HumansTeamControllerBase`. `TeamMessageController` serves send as team. A team's Google resources page is Google's (`/Google/Teams/{slug}/Resources`); the team page and the Members page link to it.

| Route | Method | Controller | Auth |
|-------|--------|------------|------|
| `GET /Teams` | `Index` | `TeamController` | `[AllowAnonymous]` — anonymous sees public teams only |
| `GET /Teams/{slug}` | `Details` | `TeamController` | `[AllowAnonymous]` — anonymous sees public pages; hidden teams 404 for non-admins |
| `GET /Teams/Tree` | `Tree` | `TeamController` | `[AllowAnonymous]` |
| `GET /Teams/Roster` | `Roster` | `TeamController` | `[Authorize]` |
| `GET /Teams/My` | `MyTeams` | `TeamController` | `[Authorize]` |
| `GET /Teams/{slug}/Join` | `Join` (GET) | `TeamController` | `[Authorize]` — hidden teams 404 for non-admins |
| `POST /Teams/{slug}/Join` | `Join` (POST) | `TeamController` | `[Authorize]` — hidden teams 404 for non-admins |
| `POST /Teams/{slug}/Leave` | `Leave` | `TeamController` | `[Authorize]` |
| `POST /Teams/Requests/{id}/Withdraw` | `WithdrawRequest` | `TeamController` | `[Authorize]` |
| `GET /Teams/Summary` | `Summary` | `TeamController` | `TeamsPolicies.Read`. The heading counts the teams across the listed groups. |
| `GET /Teams/Create` | `CreateTeam` (GET) | `TeamController` | `TeamsPolicies.Manage` |
| `POST /Teams/Create` | `CreateTeam` (POST) | `TeamController` | `TeamsPolicies.Manage` |
| `GET /Teams/{id:guid}/Edit` | `EditTeam` (GET) | `TeamController` | `TeamsPolicies.Read` |
| `POST /Teams/{id:guid}/Edit` | `EditTeam` (POST) | `TeamController` | `TeamsPolicies.Manage` |
| `POST /Teams/{id:guid}/Delete` | `DeleteTeam` | `TeamController` | `PolicyNames.AdminOnly` |
| `POST /Teams/{id:guid}/EraseMembers` | `EraseMembers` | `TeamController` | `PolicyNames.AdminOnly` — retired teams only |
| `GET /Teams/{teamId:guid}/GoogleResources` | `GetTeamGoogleResources` | `TeamController` | `TeamsPolicies.Read` — JSON for the parent-resource warning |
| `GET /Teams/{teamId:guid}/SendMessage/{id:guid}` | `SendMessage` (GET) | `TeamMessageController` | `[Authorize]` + `ITeamMessageOptionsProvider` |
| `POST /Teams/{teamId:guid}/SendMessage/{id:guid}` | `SendMessage` (POST) | `TeamMessageController` | `[Authorize]` + the same check |
| `GET /Teams/{slug}/Members` | `Members` | `TeamAdminController` | `ResolveTeamViewAsync` |
| `POST /Teams/{slug}/Members/Add` | `AddMember` | `TeamAdminController` | `ResolveTeamManagementAsync` |
| `POST /Teams/{slug}/Members/{userId}/Remove` | `RemoveMember` | `TeamAdminController` | `ResolveTeamManagementAsync` |
| `POST /Teams/{slug}/Members/{userId}/ProvisionEmail` | `ProvisionEmail` | `TeamAdminController` | `ResolveTeamManagementAsync` |
| `GET /Teams/{slug}/Members/Search` | `SearchUsers` | `TeamAdminController` | `ResolveTeamManagementAsync` |
| `GET /Teams/{slug}/Roster` | `Roster` | `TeamAdminController` | `BoardOrAdmin` + `ResolveTeamViewAsync` |
| `POST /Teams/{slug}/Requests/{requestId}/Approve` | `ApproveRequest` | `TeamAdminController` | `ResolveTeamManagementAsync` |
| `POST /Teams/{slug}/Requests/{requestId}/Reject` | `RejectRequest` | `TeamAdminController` | `ResolveTeamManagementAsync` |
| `GET /Teams/{slug}/Roles` | `Roles` | `TeamAdminController` | `ResolveTeamManagementAsync` |
| `POST /Teams/{slug}/Roles/Create` | `CreateRole` | `TeamAdminController` | `ResolveTeamManagementAsync` |
| `POST /Teams/{slug}/Roles/{roleId}/Edit` | `EditRole` | `TeamAdminController` | `ResolveTeamManagementAsync` |
| `POST /Teams/{slug}/Roles/{roleId}/Delete` | `DeleteRole` | `TeamAdminController` | `ResolveTeamManagementAsync` |
| `POST /Teams/{slug}/Roles/{roleId}/ToggleManagement` | `ToggleManagement` | `TeamAdminController` | `ResolveTeamManagementAsync` + `TeamsPolicies.Manage` |
| `POST /Teams/{slug}/Roles/{roleId}/Assign` | `AssignRole` | `TeamAdminController` | `ResolveTeamManagementAsync` |
| `POST /Teams/{slug}/Roles/{roleId}/Unassign/{memberId}` | `UnassignRole` | `TeamAdminController` | `ResolveTeamManagementAsync` |
| `GET /Teams/{slug}/Roles/SearchMembers` | `SearchMembersForRole` | `TeamAdminController` | `ResolveTeamManagementAsync` |
| `GET /Teams/{slug}/EditPage` | `EditPage` (GET) | `TeamAdminController` | `ResolveTeamManagementAsync` |
| `POST /Teams/{slug}/EditPage` | `EditPage` (POST) | `TeamAdminController` | `ResolveTeamManagementAsync` |
| `GET /Teams/{slug}/EarlyEntry` | `EarlyEntry` | `TeamAdminController` | `ResolveEarlyEntryManagementAsync` — only when `EarlyEntryEnabled` |
| `POST /Teams/{slug}/EarlyEntry/Add` | `AddEarlyEntry` | `TeamAdminController` | `ResolveEarlyEntryManagementAsync` |
| `POST /Teams/{slug}/EarlyEntry/Edit` | `EditEarlyEntry` | `TeamAdminController` | `ResolveEarlyEntryManagementAsync` |
| `POST /Teams/{slug}/EarlyEntry/Remove` | `RemoveEarlyEntry` | `TeamAdminController` | `ResolveEarlyEntryManagementAsync` |
| `GET /Teams/{slug}/EarlyEntry/LookupTicket` | `LookupTicket` | `TeamAdminController` | `ResolveEarlyEntryManagementAsync` |

`ResolveTeamManagementAsync` checks the `Teams.Manage` permission on the team; `ResolveTeamViewAsync` admits the same, or a `TeamsPolicies.Read` holder (Board) with every form hidden; `ResolveEarlyEntryManagementAsync` checks `EarlyEntry.Manage`. Both are declared in `Section.cs` and reach sub-teams; Teams Admin holds both everywhere, Early Entry Admin holds only `EarlyEntry.Manage`. Join-request approval, member and role changes, and the team page's manage flag ask the same `Teams.Manage` check. The controller checks are the route gate; `TeamService` enforces the same rules itself: it reads the caller from `ICurrentUserContext`, never from a parameter, and asks Permissions for `Teams.Manage` or `EarlyEntry.Manage` on the team. A caller without the right, an anonymous caller and a system job get `AccessDeniedException`, because every Teams write records the person who made it. The demo story writes through the internal `ITeamDemoWrites`, which takes the actor and checks nothing; the Roles and account-merge cascades use the same unchecked core. The directory, team page, search and My Teams read the caller in `TeamPageService`; a signed-in caller without a profile sees the anonymous view. `tree` and the other route words in `TeamService.ReservedTeamSlugs` can never be team slugs.

## Actors & Roles

| Actor | Capabilities |
|-------|--------------|
| Anyone (including anonymous) | Browse the directory and the tree, view public team pages |
| Any active human | View team pages, join or request to join, leave, withdraw a pending request, view own teams and the roster |
| Coordinator | Manage members, join requests, roles, the team page and (when `EarlyEntryEnabled`) early entry for their department and its sub-teams; send as their team |
| Sub-team Manager | The same, for their sub-team only |
| EarlyEntryAdmin | Early entry on any team with `EarlyEntryEnabled`, and nothing else in Teams |
| TeamsAdmin | Every coordinator capability on every team; create teams, edit team settings, toggle the management role |
| Board | Read the summary, team settings, every team's Members page and the Board roster; change nothing |
| Admin | Every TeamsAdmin capability; deactivate teams; erase a retired team's members; set the sensitive flag |

## Invariants

- The member-accessible component gallery localizes its descriptions, role captions, color captions, parameter help and sample department name in every supported culture. Role enum identifiers and the sample URL slug remain stable.

- Teams pages have a level-one title. Directory sections are level two and their cards level three; public directory cards are level two. Detail/role sections sit directly below the page title, and resource groups nest under their Resource Access heading. Heading levels preserve existing visual sizes; dialog titles and authored Markdown retain their own structure.

- Role create/edit forms require explicit public visibility and period. Team edits require explicit active and early-entry flags (a system team's form posts its stored active flag hidden, which the service ignores); page edits require both publication flags. Missing required values or malformed fields refuse the mutation and log a Warning. Explicit false flags and YearRound remain valid. Conditional settings and unchecked management checkboxes retain their omission semantics.

- A team has at most one role flagged `IsManagement`. Only TeamsAdmin or Admin set or clear the flag; the edit controller omits the field for other editors, and the service throws `AccessDeniedException` when anyone else changes it. A null management value preserves the stored flag. Toggling management on refuses a role that has assignees.
- Editing a role into or out of management promotes or demotes its assignees' `TeamMemberRole` in the same save, audits the definition change, then reconciles each affected human's Coordinators system-team membership.
- A role's slot count cannot shrink past an occupied slot; empty trailing slots may go. Undefined slot priorities, priorities whose comma-separated representation exceeds the existing 500-character column, and negative estimated hours are refused before anything is written. Role names use the database's 100-Unicode-character limit. Refused creates and edits leave roles and audit history untouched.
- Role definitions may exist on any team, system teams included; assigning a role on a system team never adds a non-member.
- Once a team has any role in Roles, its old roles take no new roles, assignments or `IsManagement` changes (refused in `TeamService`, so direct POSTs too); renames, edits and deletes still work so a waiting role can be unblocked. `GET /Teams/{slug}/Roles` redirects to `/Roles/Team/{slug}` once the team has no old roles left, and the sidebar's Manage Roles link points there; `/Teams/Roster` redirects to `/Roles` once no active team has old roles.
- Members of a sub-team count as members of its department for the roster, legal requirements and Google access.
- System-team membership is written only by the system-team sync and its bulk-apply members; manual add, remove, join and leave on a system team are refused.
- A human joins an approval-required team only through an approved request; an open team adds them at once. A coordinator may add someone directly, which approves any pending request they hold. One pending request per human per team; concurrent submissions resolve to one Pending row.
- Inactive teams accept no joins or new requests and offer no Join action; their pages stay readable under the usual visibility rules.
- Removing a member removes all their role assignments on that team.
- Team-scoped Workspace email provisioning passes the team ID to Google, which requires a current Teams membership before provisioning. Google checks `Teams.Manage` on that team for the caller itself; the controller does not decide membership eligibility from its page snapshot.
- Every membership add or remove made one at a time is audited (`TeamsAuditActions`) and its Google outbox event commits in the same transaction as the membership. Deactivating a team closes its live memberships, audits each closure against the acting admin, and reconciles its former coordinators' Coordinators system-team membership.
- Hidden teams are invisible to non-admins everywhere Teams lists or links a team: directory, tree, detail, join, My Teams, roster, parent and child links, pending-request links, and other people's profile cards. A human still sees their own hidden memberships on their own profile.
- Sub-team rollups take a coordinator's role title from the child team's public coordinator role in Roles, else from the same cached team snapshot as their members. The service and detail view share one internal row shape containing user ID, child-team name and role title. Only public coordinator roles and public management definitions qualify; among old definitions the lowest sort order wins, with the current culture's name comparison as the tie-breaker. Members shared across child teams retain their first name-ordered affiliation; ordinary members have no coordinator title.
- The tree groups active, non-hidden, non-system teams under their departments and orders names ignoring case at every level. Anonymous visitors see public-page departments and their included subteams; only public departments and promoted subteams link to detail. A hidden/inactive/system ancestor removes its branch. Promoted subteams may have anonymous detail access without their own `IsPublicPage` flag; they cannot publish a department-style public page.
- The Board/Admin team roster uses the team's member snapshot, renders each human card beside legal name and join date, defaults to legal-name order ignoring case ordinally, and supports client-side column sorting. It does not grant management rights. Early-entry grant display orders project names ignoring case ordinally, then entry date.
- The directory lists active departments and the sub-teams with `IsPromotedToDirectory`; every sub-team stays reachable from its department's page. Anonymous visitors see public-page departments and promoted sub-teams only, coordinators only if `ShowCoordinatorsOnPublicPage`, and never emails.
- Only departments can have a public page. Calls to action accept relative URLs and absolute `http`, `https` and `mailto` links; anything else is refused on save and left out of the rendered page. Page Markdown renders through the shared sanitizer.
- `IsSensitive` is written only by a global Admin, checked in `TeamService.UpdateTeamAsync` on a change to the flag; non-Admin editors never see the checkbox.
- A private role (`IsPublic = false`) shows only to Admin, Board, TeamsAdmin and the team's direct or inherited coordinators; coordinating one team never reveals another team's private roles.
- Slugs are unique across `Slug` and `CustomSlug` and both resolve. A rename regenerates the slug unless the new one is reserved or taken, in which case the old URL stays.
- Early-entry grants can be added, edited or revoked only while their team has `EarlyEntryEnabled`; the service refuses mutations for disabled or missing teams before writes. Turning the flag off, or deactivating the team, keeps the grants but drops them from the roster. Every grant mutation is audited (`EarlyEntryGranted`, `EarlyEntryUpdated`, `EarlyEntryRevoked`); removing an absent grant is a no-op.
- Early-entry add/edit requires an explicit event: empty, unknown or Deleted events are refused before writes; Inactive events remain valid for planning. Add defaults to the active event, while edit uses the stored event. Legacy grants stay visible with a review warning until an operator selects an event and saves; the nullable-column migration performs no backfill. Add/edit audit text names the event, and the `TeamService` GDPR slice includes `EventSettingsId`; erasure and merge cover all events. Reactivated teams contribute kept grants only when their selected event is active.
- Creating or editing a team with a new Google Group prefix that something else in Humans already claims (a role, workgroup, governance body, shift or camp list; `IGoogleGroupSync.IsClaimedAsync`) saves with a warning: Google stops syncing that group until only one thing uses it. Another team's prefix stays a refusal.
- Editing a prefix that matches a previously unlinked Google group redisplays an unchecked reactivation confirmation. Confirmation is tied to that archived resource ID; a changed target requires fresh confirmation. Confirming restores the resource through Manage; leaving it unchecked keeps the link pending. Google reuses the archived row and retires only its selected previous group link in one save, preserving other manually linked groups.
- Send-as-team eligibility refuses missing or tombstoned senders and recipients before preferences or team-option reads. GET and POST return not found for unavailable participants; direct dispatch also refuses tombstoned context participants before queueing or audit. Live merge survivors retain the existing self-message, opt-out and team-selection rules.
- Team-message forms require an explicit contact-sharing choice, including false. Missing or malformed choices redisplay a localized field error before queueing or auditing, rather than falling back to the checked default and disclosing the sender’s address.
- Teams owns its access rule for send as team (`TeamMessageOptionsProvider`): an active team the viewer coordinates, whose Google Group is linked, active, synced at least once and error-free. The composer GET/POST and profile buttons share the provider's canonical recipient resolution, self-message refusal and facilitated-message opt-out rule. The controller authorizes the selected team against the offered options; the provider owns email queueing and the `FacilitatedMessageSent` audit. Queueing and audit finish independently of browser cancellation; an audit failure after queueing is logged at Critical and does not invite a duplicate send. The audit names the team and never its address.
- Expected refusals (missing record, no permission, validation) return a result before anything is written or audited, and log at Warning without a stack. Unexpected failures propagate.
- Mutations of the cached team graph invalidate the whole cache, even when the inner call throws after writing. Pending join-request reads bypass the cache.
- Resource keys use the `Teams_` prefix; shared vocabulary stays in `SharedResource`.
- `TeamsDemoStory` (outside Production only) makes the demo departments and subteams listed in `TeamsDemo`, named "… (demo)", staffs each from the demo cast and gives it two coordinators, seated in its coordinator role in Roles through `IRoleSeeding` so a demo leaves nothing for `teams.move-roles`. Retire deactivates them, subteams first; teams are never hard-deleted.

## Negative Access Rules

- Regular humans **cannot** manage any team's members, roles or settings.
- Coordinators and sub-team managers **cannot** create or delete teams or edit team settings (name, approval mode, parent, Google prefix, flags).
- Sub-team managers **cannot** manage Google resources, the parent department or sibling sub-teams.
- Board **cannot** change anything in Teams; the per-team management checks deny Board.
- TeamsAdmin **cannot** delete teams or set the sensitive flag.
- EarlyEntryAdmin **cannot** do anything on a team beyond early entry.
- Nobody **can** add or remove members of a system team by hand.
- Nobody **can** send as a team they do not coordinate, or as a team whose group is unlinked, unsynced or failing, not even Admin or TeamsAdmin. Nobody **can** send to an opted-out recipient or to themselves.

## Triggers

- Rejecting a join request requires a nonblank reason in `TeamService`, including direct service calls. A missing, empty or whitespace reason returns the existing localized refusal key before reading or changing the request; no review metadata, rejection audit or notification is emitted. The controller only formats the result. Approval notes remain optional.
- When a join request is approved, or a coordinator adds a member, the membership is created and the human gets a welcome email and an inbox notice. Coordinators receive a keyed personal prompt for each pending join request; routine direct joins do not alert coordinators. Notices and emails go in the recipient's saved language, falling back to English, and finish after the membership commits; a notice failure never undoes the membership. The welcome email and inbox notice skip a missing or tombstoned recipient; live merge survivors retain their canonical identity and language.
- When a member is added, the Google outbox event grants their Drive and Group access, including the parent's resources for a sub-team add. Removals wait for Google's daily reconciliation.
- When a department's management-role assignment changes, or a team moves into or out of being an active department, the affected humans' Coordinators system-team membership is recalculated. Sub-team manager changes do not touch the Coordinators system team.
- The system-team sync runs hourly (Cron `teams-system-sync`) and on demand from the sections whose facts it reads. It recomputes Volunteers (approved, unsuspended, consents signed, not rejected by the Consent Admin), Coordinators and Barrio Leads (active camp leads), reconciles `TeamMember.Role` against old management assignments and the team's coordinator role in Roles (read through `IRoleService`), audits every committed change before Google provisioning, and ends with a Google Group reconciliation pass when Workspace credentials are configured. It sends no "added to team" email for hidden teams or missing/tombstoned recipients. Skipping an unavailable recipient does not undo committed membership changes or audits and does not skip later live recipients.
- When an account merge is accepted, Teams ends the source's non-system memberships, adds the survivor where needed, moves role assignments, join requests and early-entry grants to the survivor (a source Pending request colliding with a survivor Pending request for the same team is dropped), and reconciles both humans' Coordinators membership.
- Before a person leaves or is removed from a team, when account deletion revokes all their memberships, and for each member when a team is deactivated, Teams calls Roles' `IRoleWrite.RemoveAsync` so they hold no role there. A merge doesn't: Roles moves its own slots.
- **Retire** (the Summary page's Deactivate) sets the team inactive and ends its memberships; retired teams leave the directory, profiles and pickers. A retired team keeps claiming its Google group with nobody in it, so Google's sync empties the group and keeps it empty; the group stays in Google.
- **Erase members** (Admin, retired teams only) deletes the team's membership rows, role slots, join requests and early-entry grants; the team row stays so ids held by other sections still resolve. One audit entry records the count, never the names. Earlier permanent audit entries naming members stay (append-only).
- On erasure, Teams ends live memberships, hard-deletes the human's join requests and early-entry grants, and keeps ended membership rows. The GDPR export carries the `TeamMemberships`, `TeamJoinRequests` (own requests, notes and status history) and `TeamEarlyEntry` slices, following the merge chain.

## Cross-Section Dependencies

**Outbound** — every `ProjectReference` of `Humans.Teams.csproj` beyond Base and its own leaf:

- **Audit:** `IAuditLogService` for every audited action in `TeamsAuditActions`, and `<vc:audit-log>` on the Members page.
- **Notifications:** `INotificationEmitter` for the sources in `TeamsNotificationSources`; `TeamsNotificationMeters` supplies live pending requests for eligible coordinators, including inherited management. Admin sees fallback work only when a team has no eligible coordinator. Prompt keys use request IDs; approval, rejection, withdrawal and team closure resolve the occurrence. Closed teams supply no work.
- **Users.Contracts:** `IUserService` for member display data, account resolution and the sync's person reads.
- **Auth:** `ISystemRoleService` for role holders and the caller's own role checks.
- **Google:** `IGoogleSyncOutboxService` and `IGoogleSyncWrite` for membership grants, `ITeamResourceService` for a team's linked resources, `IGoogleGroupSync` for the sync's reconciliation pass; Teams implements its `IGoogleGroupMembershipSource` and `IGoogleDriveAccessSource`.
- **Shifts (through a slot):** Teams declares `ITeamShiftsParts` in `Teams.Contracts`; Shifts fills its `Box` (the team page's shifts card, shown to signed-in members with a profile on non-system teams) and `AdminRowCell` (the admin team list's pending-signups cell). Teams calls no Shifts code.
- **Roles (roles card):** the team page invokes Roles' `RolesCard.Component` with `RolesCardArgs(TeamOwner.Of(id))` on non-system teams, shown to signed-in members beside the old card until the old roles retire. Teams reads `IRoleService` for the move, the sync, the sub-team lead title, `/Teams/Summary` slot counts and the moved-team refusals, and seeds demo coordinators through `IRoleSeeding`.
- **Tasks (through a slot):** Teams declares `ITeamTasksPart` in `Teams.Contracts`; Tasks fills its `Card` (the team's open tasks on the team page, shown to signed-in members who see a task there or manage the team). Teams calls no Tasks code.
- **Email.Contracts:** `IEmailService`, `IEmailMessageFactory` and `ICommunicationPreferenceService` for send as team and the welcome email; Teams owns its templates (`TeamsEmails`, previewed through `TeamsEmailPreviews`).
- **EarlyEntry:** Teams implements `IEarlyEntryProvider` for the roster and reads `EarlyEntryRoles`.
- **Tickets.Contracts:** `ITicketService.FindCurrentEventAttendeeByBarcodeAsync` for the early-entry ticket lookup.
- **Camps.Contracts:** `ICampLeadDirectory` for Barrio Leads.
- **Consent:** `IConsentService` for the system teams' required-consents check and the consent-review gate.
- **Settings:** `ISettingsService` for the active event on the team page, the early-entry event picker, event validation and the active-event roster filter. Grants store an event ID without a cross-section EF relationship.
- **Issues:** Teams implements `IIssueQueueOwner` for its `Teams` issue queue.
- **Base (`Humans.Base.Gdpr`):** `IUserDataContributor` (export and erasure).
- **Roles:** Teams registers the `Team` owner kind (`IRoleOwner`, which adds a member before an assign and refuses system and inactive teams) and calls `IRoleWrite.RemoveAsync` when a membership ends.
- **Permissions:** Teams registers the team tree (`IOwnerKind`) and, until departments have moved to Roles, a temporary permission source (`IPermissionSource`): an old management role holder holds everything on their team, reason "{team} coordinator (old team roles)". The `TeamMember.Role` column grants nothing here: moved coordinators hold through Roles, so removing one there takes the rights at once. It goes when the old roles retire.

**Inbound** — sections that reference Teams:

- **Search (contributor):** Teams' `Section` is an `ISearchContributor` — the `Team` category (`Teams_Search_Category`, weight 10) maps `ITeamPageService.SearchAsync(viewer, query)` to `SearchHit`s, each rendered by `<vc:teams-search-result key>`. Name matches never include hidden teams; a pasted team id resolves a hidden team only for Admin, Board and TeamsAdmin.
- **Budget, Expenses:** coordinator scoping (`GetEffectiveBudgetCoordinatorTeamIdsAsync`, `IsUserCoordinatorOfTeamAsync`); Budget's dev seeder uses `ITeamSeeding`.
- **Onboarding, Governance, Auth, Camps, Google, Development:** call `ISystemTeamSync` after the facts they own change.
- **Users:** account deletion calls `RevokeAllMembershipsAsync`; account merge reaches `IUserMerge.ReassignAsync`; profiles read team memberships.
- **Shifts:** `ShiftAdminController` derives from `HumansTeamControllerBase`; shift authorization reads `GetUserCoordinatedTeamIdsAsync`.
- **Agent, Calendar, Campaigns, CityPlanning, Consent, Debug, Guide, Notifications, Store, Surveys, Tickets, the Shell:** read `ITeamService` / `TeamInfo`.

## Architecture

**Owning services:** `TeamService` behind `CachingTeamService`, and `TeamPageService`.
**Owned tables:** `teams`, `team_members`, `team_join_requests`, `team_join_request_state_history`, `team_role_definitions`, `team_role_assignments`, `team_early_entry_grants`.
**Status:** (A) Migrated.

### Public contract

`Humans.Teams.Contracts` carries `ITeamService` (cross-section reads, `TeamInfo` / `TeamSearchHit` / `UserTeamMembershipInfo` projections only), `ITeamWrite` (the writes other sections make: Google Group prefix, member role, Google resync, permanent delete, the account-deletion hook and the system-team bulk apply), `ISystemTeamSync`, and `ITeamSeeding` for the dev fixture seeders. The internal `ITeamManagementService` carries the rest of the section's surface. `HumansTeamControllerBase` is public in the section project, not the leaf, because it derives from Base's `HumansControllerBase`.

`GetUserTeamMembershipsAsync` returns active memberships, including those on inactive teams. Each `UserTeamMembershipInfo` carries the owning team's active/hidden flags and system-team type in both direct and cached reads. Its `IsProfileMembership` predicate selects active teams other than Volunteers for profile and Agent summaries; hidden memberships remain in that projection for the caller's existing rendering rules.


### Migrated (A)

- **Repository:** `ITeamRepository` / `TeamRepository` owns every Teams table; only `TeamService` calls it.
- **Inner service:** `TeamService` holds every Teams workflow: lifecycle, joining, membership administration, role definitions, page content, early entry, GDPR export and Google group membership, plus the team, permission and account reads and the atomic membership-plus-outbox write.
- **Decorator decision:** caching decorator. `CachingTeamService` is a singleton `TrackedCache` over `ITeamManagementService` holding the Teams-owned graph and a user-to-team index; member display data resolves live through `IUserService` on each read. Every write to the graph clears the cache and the next read re-warms it whole; early-entry grants are read live. Team search is served only from the cache.
- **Page composer:** `TeamPageService` builds the directory, team detail, My Teams and roster pages from the cached graph and role checks; it owns no tables and calls no repository. Directory views reuse its internal summary record without a copied view model; the controller owns display ordering. Directory role checks and visibility projection live directly in this service; `TeamDirectoryBuilder` only builds the dependency-free navigation tree. Anonymous, hidden-team, parent-metadata and create-team visibility rules are unchanged. Detail reads and page composition reuse one internal result record, enriched with filtered members, resources and subteam rollups. The service projects detail summaries directly from `TeamInfo`, retaining filtered parent metadata and safe call-to-action URLs. Detail-page member projections share one internal shape with ID, role and display name for ordering; names and avatars render through `<vc:human>`. They do not copy unused email, photo URL or join date into the page pipeline. Admin membership projections and My Teams join dates retain their separate live uses.
- **Display stitching:** `IUserService.GetUserInfosAsync`.
- **Architecture enforcement:** `tests/Humans.Teams.Tests/Architecture/TeamsArchitectureTests.cs` (one singleton behind every face), `TeamPageArchitectureTests.cs`.
- **System-team sync:** `SystemTeamSyncJob` (internal, registered and scheduled in `Section.cs`) behind `ISystemTeamSync`. Cron keys the job's runs on its id.
- **Cross-domain navs** to `User` are `[Obsolete]` and never populated; display data comes from `IUserService`.
