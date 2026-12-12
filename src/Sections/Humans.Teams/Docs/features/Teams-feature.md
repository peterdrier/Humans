<!-- freshness:triggers
  src/Sections/Humans.Teams/Services/TeamService.cs
  src/Sections/Humans.Teams/Services/TeamPageService.cs
  src/Sections/Humans.Teams/Services/TeamDirectoryBuilder.cs
  src/Sections/Humans.Teams/Controllers/TeamController.cs
  src/Sections/Humans.Teams/Controllers/TeamAdminController.cs
  src/Sections/Humans.Teams/Views/Team/**
  src/Sections/Humans.Teams/Views/TeamAdmin/**
-->
<!-- freshness:flag-on-change
  Team discovery, membership, management, public-page, roster or early-entry journeys changed.
-->

# Teams & Working Groups

Teams organize collective work, optionally grouped into departments and subteams. System teams reflect organizational facts rather than manual membership; Governance owns its Board, Asociados and Colaboradors groups.

## User Stories

### US-6.1: Browse Available Teams
Discover teams in the directory, distinguish current memberships from other teams and inspect approval/system badges. Use My Teams for membership actions and pending requests.

### US-6.2: View Team Details
Read a team's description, members, coordinators and join requirements, and see the viewer's relationship with it.

### US-6.3: Join Team (Open)
Join an active open team directly and return to its page. Membership changes feed Google resource provisioning through the documented outbox path.

### US-6.4: Request to Join Team
Send an optional message to an approval-required team, follow the pending request in My Teams, or withdraw it. Invalid or refused submissions give localized feedback.

With a pending request, the team page offers no second join. Once accepted into a manually managed team, the member can leave it. A saved link cannot expose a hidden team to a reader without visibility. They see a missing page. An inactive team offers no new join.

### US-6.5: Approve/Reject Join Requests
A coordinator, manager or team administrator reviews requesters and their messages, then approves membership or rejects the request with feedback to the requester.

### US-6.6: Leave Team
Leave a manually managed team while retaining membership history. System-team membership follows its owning facts instead of self-service leave; Google removals follow reconciliation.

### US-6.7: Manage Team Members
Authorized managers inspect members, remove membership and assign team-role slots, including the management role where permitted. System-team membership remains automatic.

### US-6.8: Create Team (Admin)
TeamsAdmin or Admin creates an initiative, chooses approval and department settings, and obtains a usable team URL.

### US-6.9: View Public Team Page (Anonymous)
A visitor reads an available department page or promoted subteam, sees permitted coordinator information and follows its calls to action without seeing the private membership list.

### US-6.10: Edit Team Page Content (Coordinator/Admin)
An authorized manager edits Markdown and calls to action, and publishes a department page where permitted. Review the rendered content through the same page members and visitors use.

### US-6.11: Browse Public Team Directory (Anonymous)
Discover publicly visible departments and promoted subteams without signing in. The signed-in directory adds membership and management context under the viewer's access rules.

### US-6.12: Manage Team Early Entry (Coordinator/EE Admin)
On an enabled team, select an event and person, record project/date grants, and edit or remove them as crew plans change. Review legacy grants that still need an event before they can contribute to the roster.

### US-6.13: Board/Admin Team Roster
Board or Admin opens the team's roster to identify members by legal name alongside their human cards and join dates, without acquiring team-management rights.

### US-6.14: View Team Tree
Explore departments and subteams as a tree, read descriptions and counts, and follow a team link when the viewer can open its page.

## Functional Contract

[Teams invariants](../Teams.md#invariants) owns membership/request transitions, visibility, role-slot management, public content, slugs and early-entry rules. [Routing](../Teams.md#routing), [actors](../Teams.md#actors--roles), [negative access rules](../Teams.md#negative-access-rules) and [triggers](../Teams.md#triggers) are the canonical authorization and automation references; this spec does not maintain parallel workflows.

## Related Features

- [Hidden Teams](hidden-teams.md)
- [Volunteer Status](../../../Humans.Onboarding/Docs/features/volunteer-status.md)
- [Google Integration](../../../Humans.Google/Docs/features/google-integration.md)
