<!-- freshness:triggers
  src/Sections/Humans.Tasks/Services/TaskService.cs
  src/Sections/Humans.Tasks/Authorization/TasksAccess.cs
  src/Sections/Humans.Tasks/Controllers/**
  src/Sections/Humans.Tasks/Views/**
  src/Sections/Humans.Tasks/Models/TaskTimeline.cs
  src/Sections/Humans.Backdoor/Controllers/BackdoorTasksController.cs
-->
<!-- freshness:flag-on-change
  Task planning, claiming, manager review, timeline or bulk-load journeys changed.
-->

# Tasks feature

Tasks are pieces of work with an end, owned by a team. They complement standing Roles and time-bound Shifts. Vocabulary: [Tasks](../../../../../CONTEXT.md#tasks).

## Member and Manager Journeys

### Plan a team's work
A team manager creates tasks with descriptions, dates, priority and places for volunteers. Link work that waits on another task and inspect those dependencies without automatically blocking status changes. Manage the same work from the team's task list or its team-page card.

### Find and claim work
Browse tasks or the open-tasks board, filter to suitable work and claim a free place. An approval-based task records a request instead; follow its waiting state, withdraw the request or leave a confirmed place from the task or list rows.

### Review requests and progress
A manager approves or declines requests and the requester receives an email. Managers see waiting requests on task/team pages and in Home's things to do. Confirmed participants update progress; managers retain cancellation, assignment and other management actions.

### Follow the timeline and dependencies
Inspect dated work as team-grouped bars or the phone's week list, open tasks from the dependency graph and follow the link to undated work. Context outside the chosen filters remains distinguishable from work the viewer cannot see.

### Load a set of tasks
An authorized Backdoor key holder bulk-loads task definitions and payload-local dependencies, or dry-runs them first. Review all returned problems before trying again; loading the same payload again creates another set.

### Review or retire work
TasksAdmin, Board and Admin inspect the read-only overview of teams and blocked tasks. A manager can cancel work to retain its record or delete it with its links.

## Functional Contract

[Tasks invariants](../Tasks.md#invariants) and [negative access rules](../Tasks.md#negative-access-rules) own visibility, management, status transitions, slot/request rules, auditing and GDPR. [Pages](../Tasks.md#pages), [Timeline](../Tasks.md#timeline) and [Bulk load](../Tasks.md#bulk-load) own routes and detailed presentation/import behavior. Tasks remain team-owned and do not grant team membership or permissions.

## Related

- [Teams](../../../Humans.Teams/Docs/Teams.md)
- [Backdoor](../../../Humans.Backdoor/Docs/Backdoor.md)
- [Shifts](../../../Humans.Shifts/Docs/features/shift-management.md)
