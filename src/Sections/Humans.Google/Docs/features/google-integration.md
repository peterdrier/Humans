<!-- freshness:triggers
  src/Sections/Humans.Google/**
  src/Sections/Humans.Google/Contracts/**
-->
<!-- freshness:flag-on-change
  Google account, resource-management or recipient journeys described below.
-->

# Google resource integration

Teams collaborate through linked Shared Drive resources and Google Groups. [Google.md](../Google.md) owns resource models, permissions, authorization, sync modes, retries, configuration and audit rules. [Workspace provisioning](workspace-account-provisioning.md) covers managed accounts; [group reconciliation](43-google-group-membership-sync.md) and [removal notices](google-removal-notifications.md) describe their separate journeys.

## User Stories

### US-7.1: Connect team collaboration resources

As a team, I want our existing Shared Drive folder connected to Humans so access follows our roster.

### US-7.2: Receive access after joining

As a new team member, I want approved membership reflected in Google access so I can participate in the team's work.

### US-7.3: Remove access after departure

As a team, I want former members' managed access removed so team resources follow current responsibilities. The affected address receives the applicable removal notice.

### US-7.4: Inspect and repair sync drift

As an authorized operator, I preview expected and actual Drive or Group access, inspect errors and role differences, then execute an authorized repair. The stored service mode still controls which changes run; a manual action does not override it.

### US-7.5: Link an existing folder

As a resource manager, I paste a pre-shared Drive folder link into the team's resource page. If the service account cannot reach it, the page explains how to share it before linking.

### US-7.5b: Link an existing file

As a resource manager, I use the same link form for an individual Sheet, Doc, Slides presentation or other Drive file, so the team can manage access without linking its whole parent folder.

### US-7.6: Link an existing group

As a resource manager, I link a Google Group by its email so its membership follows the team's expected roster.

### US-7.7: Unlink a resource

As a resource manager, I remove the team's link when the resource no longer belongs in its active list. Unlinking retains the record and leaves Google permissions for manual cleanup.

### US-7.8: Delegate resource management

As an Admin, I enable department resource management when coordinators should maintain their department's and sub-teams' links. Board readers can inspect those pages without changing resources.
