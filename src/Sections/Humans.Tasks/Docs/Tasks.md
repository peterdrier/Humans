<!-- freshness:triggers
  src/Sections/Humans.Tasks/**
-->
<!-- freshness:flag-on-change
  Who sees hidden tasks, who manages (Tasks.Manage on the team, inherited down; TasksAdmin/Admin everywhere; Board read-only), who may set status, and that the service checks every write against the caller.
-->

# Tasks — Section Invariants

Pieces of work with an end, hanging on a team. A task is to a role (standing responsibility) and a shift (being somewhere at a time) what work-that-gets-done is. Feature spec: [`features/Tasks-feature.md`](features/Tasks-feature.md). Vocabulary: [`CONTEXT.md`](../../../../CONTEXT.md#tasks).

## Concepts

- A **task** has a team (the owner), title, Markdown description, optional event, optional start and due dates, status, priority, slot count, needs-approval flag with reason, and a hidden flag.
- A **date** is fixed (a calendar date) or relative: days from the event's gate opening day, day 0 being opening, negatives before. A relative date needs an event.
- **Status**: to do, in progress, blocked (needs a note), done, cancelled.
- A **slot** is a place for one person. People on a task are **confirmed**, or **requested** (asked to join, no slot taken). Overfilling is allowed.
- **Waiting on**: a link from a task to another it depends on. Shown, never enforced.
- **Effectively hidden**: the task's own flag, or its team being hidden.
- The **listed** tasks are the active event's plus event-less ones, minus done and cancelled. The list filters (any event, one event, include finished) are a `TaskListScope` on `ITaskService.Listed`, so the rule lives only in the service.

## Pages

The component gallery localizes task-row guidance, parameter help, variant captions and synthetic task, team and approval text in every supported culture. Sample identifiers, team slug, dates, status, priority and slot counts retain their demo values; the shared task rows already localize their controls and badges.

| Route | What | Who |
|---|---|---|
| `GET /Tasks` | All tasks the viewer may see as rows, filters (event, team, priority, status, include finished); listed tasks by default. Links a manager to each team they manage. In the main nav. | Signed-in members |
| `GET /Tasks/Team/{slug}` | A team's tasks as rows, with status, priority and finished filters; add form for managers, starting on the active event | Signed-in members |
| `GET /Tasks/{id}` | One task: description, dates, people, waiting-on, the viewer's claim state; managers edit, assign, link, delete and see the requests card | Anyone who can see it; 404 otherwise |
| `GET /Tasks/Open` | The open-tasks board: every listed task the viewer can see with a free slot, most needed first (see Task rows); team, priority and status filters; open-slot and critical tiles (of the whole board, not the filtered rows); each row shows the viewer's place (claim button, waiting, or on it). Linked from `/Tasks` and team pages | Signed-in members |
| `POST /Tasks/{id}/Claim`, `/Release`, `/Withdraw` | The caller's own claim (or request), release, withdrawal. The controller checks only that the task is visible (404 otherwise); the service refuses every state case in words | Anyone who can see the task |
| `POST /Tasks/{id}/Approve`, `/Decline` (`userId`, decline `reason`) | Answer a request | `Tasks.Manage` on the task's team; 403 otherwise, 404 first when hidden |
| `GET /Tasks/Timeline` | Dated tasks over time and the dependency graph (see Timeline below). Same visibility, default set and filters as `/Tasks`; a team's view is the `Team` filter. Linked from `/Tasks` and every team's tasks page; the page links back to `/Tasks` | Signed-in members |
| `GET /Tasks/Admin` | Read-only per-team counts and every blocked task with its note. The admin sidebar's Tasks group. English only (admin page). | TasksAdmin, Board, Admin (`TasksPolicies.Read`) |

`POST /api/backdoor/tasks/bulk` (Backdoor's key-authed API) loads a whole set of tasks; see Bulk load below. Every claiming POST takes an optional `returnUrl`, followed only when `Url.IsLocalUrl` accepts it (else back to the task page).

The team page (`/Teams/{slug}`, Teams) carries a **Tasks card** through Teams' `ITeamTasksPart` slot: the team's listed tasks the viewer may see as the same rows, five at most with a "see all" link to `/Tasks/Team/{slug}`, an empty state, for a manager the count of waiting requests (linking to `#requests`) and an Add link. It renders nothing in a hidden team the viewer cannot see, and nothing when the viewer sees no tasks on the team and cannot add one (not a manager, or the team is system or inactive). A non-manager sees the card only for tasks they can see; a manager of an active team always has it, with the empty state. Teams' page does not gate on membership, so a viewer whose account is walled (suspended, say) sees the rows but never a claim button: `TasksAccess.CanClaim` needs an active account.

### Task rows

Every list (`/Tasks`, a team's page, the board, the team-page card) shows one row per task (`_TaskRows`), ordered by priority (critical first, none last), then due date (undated last), then title (`TaskRowOrder`). A row has the title (link), tags (priority, status, understaffed for a critical task with open slots, blocked-by-wait "Waiting on <title>" or "a hidden task" when the viewer cannot see the blocker, needs approval with its reason, hidden), a line of slot dots with "n of m · needs k", the due date and, on lists spanning teams, the team, and on the right the claim control. The status shows always on `/Tasks` and team pages, and on the board and the card only when it is not to do. The row's left edge is coloured by priority. Badge colours come from `EnumBadgeMap` rows (`TaskItemStatus`, `TaskTag`), never from the view. Lists are card rows, not `_Table` tables, so there are no sortable columns: the order is fixed and the filters are query parameters (`Event`, `Team`, `Priority`, `Status`, `Finished`, `Undated`) of a GET form, applied server-side. A filter value the form has no option for (a team not among the choices, no priority) is dropped, and a done or cancelled status brings finished tasks into the list. The rows have a widget-gallery card. a claim's `returnUrl` carries the whole query string back.

## Timeline

`GET /Tasks/Timeline` reads the tasks the viewer may see once and applies the lists' own rules: the listed set (`ITaskService.Listed`) and the `TaskListFilter` (event, team, priority, status, finished). The team filter is kept for any team the viewer can see (`CanSeeTeam`), even one with nothing listed, so a team's link lands on its own empty timeline. `Models/TaskTimeline.cs` lays the result out; it is pure and holds no access checks.

- **Bars.** Each task with a resolved start or due date is a bar from start to due (relative dates already resolved from the event, as on the other pages). A task with one date is a **marker** on that day. Bars are grouped by team, ordered by start, then due, then title; positions are integers in hundredths of a percent of the axis, so the markup carries no decimals. A month row labels the axis.
- **Undated.** A task with no resolved start and no due date (`TaskInfo.IsUndated`) is left off and counted: "N tasks have no dates" links to `/Tasks` with the same filters plus `Undated=true`, the "no dates" filter on `TaskRowFilter` (a checkbox on every list except the timeline, which ignores it).
- **Phone.** Below the `md` breakpoint the bars give way to a list grouped by week (the Monday on or before the start date, or the due date when there is no start), each task with its status, dates, team and "Waiting on" the linked tasks still holding it up (`TaskInfo.HeldUpBy`: none for a finished task, and a done or cancelled link holds nothing up). Nothing scrolls sideways.
- **Dependency graph.** A server-drawn inline SVG below the timeline, no script. Only tasks with a link appear. Column = depth: 0 waits on nothing in the graph; every other task sits one column right of the deepest task it waits on. An arrow runs from each task to the task waiting on it; an arrow that skips a column runs along the gap between two rows (`GraphEdge.Lane`), never behind a node it does not link. Each node links to `/Tasks/{id}` and shows its status, with "waiting" added when the task is waiting, its text clipped to the node; stored Blocked has its own border. The layout assumes the service has refused every circle but never trusts it: depth passes are capped at the node count, so a circle that got in anyway still lays out. The graph scrolls sideways inside its own box on a phone.
- **What the graph draws.** Every link with a shown task at one end. A linked task the viewer can see but the filters left out (another team, finished, another event) is drawn faded as context, so a team's graph keeps its cross-team links. A task the viewer cannot see is "a hidden task": a dashed node with no link, no status and no id in the markup, one node per link, so the graph never shows that two links lead to the same hidden task.
- Colours are `--h-*` tokens, so a dark theme only has to redefine tokens.

## MCP tools

Agents reach Tasks through the Humans MCP server (`Mcp/`, internal, no new public surface). Each person's tool list holds only the tools they may use. A tool does exactly what the page does: the same `ITaskService` reads and writes as the signed-in caller, so it sees what the page sees and the audit row names the caller. A task the caller cannot see is "No such task."; one they see but may not change is "You may not do that."; the service's own refusal is passed on as the tool error. Results are typed records (burner names, ids, ISO dates, enum names), never emails.

Three tools, one per audience; each takes an `action` and answers only for what that action needs (`Missing: ...` names what it lacks).

| Tool | Audience | Does |
|---|---|---|
| `tasks` (read) | Every member (`[Authorize]`) | The lists' filters (team slug or id, status, event name or id or `any`, include finished, open slots only, mine, capped rows) as a table; with `id`, that one task as its page shows it. Requests show only to managers; a task waited on that the caller cannot see is "hidden task" |
| `task_mine` (write) | Every member | `claim`, `release`, `withdraw`, `status`: the page's claim, release, withdraw and status forms; `TasksAccess.CanSetStatus` decides, Blocked needs a note |
| `task_manage` (write, destructive) | Holders of `Tasks.Manage` on some team (`TasksManagerPolicy`, internal) | `add`, `edit`, `delete`, `assign`, `unassign`, `wait_add`, `wait_remove`, `approve`, `decline`: the page's manager forms; each action still needs `Tasks.Manage` on the task's team (both teams to move one), and a task it waits on must be visible to the caller |

- Dates are `yyyy-MM-dd`, or `~yyyy-MM-dd` for one that counts from the event's gate opening (`TaskDateInput.IsRelative`); results show them the same way, so an agent can hand one back unchanged. `edit` is partial: what is not given keeps the task's current value; empty text clears a text, date or approval reason, `none` clears the event.
- `assign`, `unassign`, `approve` and `decline` take `person`: a user id or a burner name, found through `IUserService.SearchUsersAsync` with `PersonSearchFields.Name` as the page's person search does; an ambiguous name is refused with its candidates. `reason` is the approval reason on `add` and `edit`, the note sent on `decline`.
- Results are flat: a list is a table, one task `key: value` lines with tables for its people and what it waits on. Team is its slug; no emails.
- Token cost is part of the contract: each tool's `describe_tool` text stays within `McpToolBudgetTests`. `task_manage` sits at the budget, so its parameters carry few notes; add a parameter only by dropping bytes elsewhere.
- Reads carry `ReadOnly`; the writes are annotated destructive or not, and idempotent or not.

## Bulk load

`ITaskWrite.BulkLoadAsync` (`Services/TaskService.cs`) is the one public write. It takes a `BulkLoadRequest`: a list of tasks and a dry-run flag.

- A task carries a payload-local **key**, its **team id**, title, description, optional **event id**, optional start and due, priority, slot count, needs-approval and reason, hidden, and **depends-on** keys. No people, no status: every task starts as to do with nobody on it.
- A date is exactly one of `fixed` (a calendar date), `day` (days from the event's gate opening day) or `relativeDate` (a calendar date Tasks turns into a day number from the task's event). Both relative kinds need an event, and a `day` must land on a date the form can show (years 1 to 9999).
- Each task is checked against the same rules as a task made on the form (team, field lengths, slots, event, dates, due not before start). Dependencies name keys in the payload only: an unknown key, a task waiting on itself and a circle are problems. A key repeated within one task's list counts once.
- All or nothing. The whole payload is planned first and every problem is returned (`BulkLoadProblem`: position, key, field, message), in plain English whatever the request culture. The dependency check walks with an explicit stack, so a long chain cannot overflow the call stack. Only when there are none are the tasks and links saved, in one repository transaction (`ITaskRepository.AddManyAsync`). A dry run stops before saving and answers without ids.
- Loading the same payload twice creates the tasks twice: there is no identity beyond the key, and the key means nothing outside one payload.
- Audited like normal creates: a `TaskCreated` row per task (its text ends "by bulk load") and a `TaskDependencyAdded` row per link. A refused payload is logged at Warning once and writes no audit rows.
- Acts as the caller and checks `Tasks.Manage` on every team in the payload itself (`AccessDeniedException` otherwise). The only caller is Backdoor's `BackdoorTasksController`, which turns each team reference (slug, custom slug, else id) into a team id through `ITeamService` and checks `Tasks.Manage` on it first too, so it can answer with the teams it refuses. A team reference that matches nothing gets the same 403 as a team the caller does not manage, so a key never learns whether a team exists; Tasks still refuses a team id that is unknown, retired or a system team.

## Claiming and requests

`ITaskService` (all internal). Every write acts as the current caller (`ICurrentUserContext`) and needs a signed-in person; the service checks `Tasks.Manage` itself and throws `AccessDeniedException` (403) when the caller lacks it. Reads return only what the caller may see (`TasksAccess.CanSee`, built by `GetAccessAsync` from the caller's id, Auth's role cache for TasksAdmin/Board/Admin, `Tasks.Manage` owners and the stored account state): a system caller sees every task, nobody signed in only those not hidden. Claim and adding a wait refuse a task the caller cannot see as "no such task". Pages and tools use `TasksAccess` only for their buttons. The demo story writes through `ITaskSeeding` (`[InternalContract]`), which takes the actor and checks nothing:

- `ClaimAsync(taskId)`: the caller takes a free slot. On a task that does not need approval they are **confirmed** at once; on one that does, a **request** is made. A request takes no slot, and many people may request the same last slot. Refused on a done or cancelled task, when the caller is already on it or already requested it, and when every slot is taken (confirmed people only; a needs-approval task that is full refuses requests too). Two claims at the same moment may both land (no locking), which shows as 5 of 4.
- `ReleaseAsync`: the caller gives back their own **confirmed** place. A request is not released; it is withdrawn.
- `WithdrawRequestAsync`: the caller takes back their own request. Never touches a confirmed place.
- `ApproveRequestAsync(taskId, userId)`: needs `Tasks.Manage`; confirms the request. A task that has since filled up is **overfilled**, not refused. Emails the person.
- `DeclineRequestAsync(taskId, userId, reason?)`: needs `Tasks.Manage`; deletes the request; the person may ask again. The optional reason (200 characters at most, trimmed, blank counts as none) is carried only into the email and the audit entry; no column holds it. Emails the person.
- Approve and decline need a request row (state Requested) and never remove or change a confirmed place. A manager who assigns someone who already asked is told they are already on the task; approving is the way.
- Claiming, assigning or approving never makes anyone a team member: Tasks calls no write on Teams.
- Needs-approval takes effect only here, at claim time. Turning it off later does not confirm existing requests.
- A manager's unassign removes only a confirmed place; a request is answered with approve or decline, so its email is never skipped.

### Claim states on the pages

`TasksAccess.PlaceOn(task)` gives the viewer's state (`MyPlace`): **CanClaim** shows "I'll do this", or "Ask to join" when the task needs approval (on list rows the approval reason is in the row's tags, not on the button); **Requested** shows "waiting for approval" and Withdraw; **Confirmed** shows "you're on this task" and Leave. No state (full, finished, or not visible) shows nothing: no disabled button. The task page has the card; every task row carries the same control on its right. Leaving a hidden task goes back to `/Tasks`, since the task may drop out of sight.

### The requests card

The waiting requests (state Requested, `TaskInfo.WaitingRequests`), oldest first, done and cancelled tasks included since they still owe an answer, each with `<vc:human>`, Approve and Decline (optional reason, 200 characters). On the task page and on the team page (`#requests`, with the task named on each row), and only for viewers who manage the task's team: TasksAdmin and Admin through `Tasks.Manage` everywhere. Home's entry counts the same set and links to the team page. The People list and every slot count show confirmed people only.

### The two emails

`TasksEmails` (`Services/TasksEmails.cs`) builds the approved and the declined email, category `VolunteerUpdates`, templates `task_request_approved` and `task_request_declined`, in the recipient's preferred language (English when unsupported), with HTML-encoded substitutions and a link to `/Tasks/{id}`. Copy lives in `TasksResource` under `Tasks_Email_*` in all seven cultures. `TasksEmailPreviews` puts the samples in the gallery at `/Email/EmailPreview`. Email only sends: `TaskService` calls `IEmailService.SendAsync` after the change is saved and audited. A failed send is logged and never undoes the answer. Nothing else in Tasks sends email: claim, release, request and withdraw send none.

### Home

`Section` implements `ISectionThingsToDo`: one entry per team with waiting requests (`TaskInfo.WaitingRequests`), for people who hold `Tasks.Manage` on that team (`IPermissionService.GetOwnersAsync`; that already includes every team for TasksAdmin and Admin, and a team's coordinators). Key `tasks-requests-{teamId}`, linking to `/Tasks/Team/{slug}`. Requests on done, cancelled and hidden tasks are counted: they still owe an answer, and the viewer manages them.

## Data Model

| Table | Columns |
|---|---|
| `task_items` (`TaskItem`) | id, owner kind, owner id, title, description, event id, start date, start day offset, due date, due day offset, status (string), blocked note, priority (string), slot count, needs approval, approval reason, hidden, created, updated |
| `task_assignments` (`TaskAssignment`) | id, task id, user id, state (Requested/Confirmed), created |
| `task_dependencies` (`TaskDependency`) | id, task id (the waiting one), depends-on task id |

- `(task, user)` is unique on assignments; `(task, depends-on)` unique on dependencies. Assignments and dependencies cascade with the task.
- `event id` is a Settings event record id and `owner id` a team id: no cross-section FK, resolved through `ISettingsService` and `ITeamService`.
- There is no "created by": the audit log is the history.

## Actors & Roles

| Actor | Capabilities |
|-------|--------------|
| Signed-in human | See tasks that are not effectively hidden; claim a free slot (or ask to join), leave their own place, withdraw their own request |
| Confirmed on a task | Set its status to anything but cancelled; sees it even when hidden |
| Manager: `Tasks.Manage` on the team (inherited down sub-teams; team coordinators hold it) | Create, edit, assign, unassign, answer requests, link, hide, cancel and delete tasks of that team. Moving a task needs `Tasks.Manage` on both teams |
| TasksAdmin, Admin | The manager's rights on every team |
| Board | Sees every task, hidden ones included, and the admin page; changes nothing |

## Invariants

- Every task belongs to an active, non-system team.
- Title is required, at most 200 characters; description 4000; blocked note 500; approval reason 200. Slots are at least 1.
- Blocked needs a note; leaving blocked clears it. The approval reason is dropped when needs-approval is off.
- A due date never precedes the start date (resolved dates).
- A task cannot wait on itself, and a dependency circle is refused.
- A person is on a task at most once (confirmed or requested). Assignment rejects missing or tombstoned accounts and resolves archived ids to the surviving account before checking duplicates, storing the assignment and linking its audit entry.
- Only confirmed people fill slots. Open slots are slots minus confirmed, never below zero; overfilling by claiming races, approving or assigning is allowed and shows as 5 of 4.
- An event is picked only if it exists and is not withdrawn; a task keeps an event withdrawn later.
- Hidden tasks, and every task of a hidden team, show only to managers of the team, people confirmed on them or asking to join them, TasksAdmin, Board and Admin. A hidden task a viewer cannot see is "a hidden task" in waiting-on lists, without its status.
- A done or cancelled task is never shown as waiting.
- A hidden team's tasks page (`/Tasks/Team/{slug}`) is found only by TasksAdmin, Board, Admin, the team's managers and people confirmed on one of its tasks; 404 for everyone else.
- The service checks every write against the caller: `Tasks.Manage` on the task's team (both teams to move one), or, for status, a confirmed place and any status but cancelled; claim, release and withdraw need only a signed-in person. Anonymous and system callers write nothing. The service also filters reads for the caller through `TasksAccess` (`Authorization/TasksAccess.cs`), which it builds from `IPermissionService`, Auth's role cache (`TasksAccess.SeesAllRoles`, the same list `TasksPolicies.Read` requires) and the stored account state; pages and tools ask it for `TasksAccess` only to pick buttons, and a task the viewer cannot see is not found. Tests: `TaskCallerTests.cs`, `TasksAccessTests.cs`.
- Every create (bulk or form), update, status change, delete, assign, unassign, claim, release, request, withdrawn request, approval, decline and dependency change is audited (`TasksAuditActions`, subject type `TaskItem`; claim, release, request, withdraw, approve and decline carry the person as the audit target; a decline's reason is in the description). Every refusal is logged at Warning.
- Add/edit forms require explicit priority, slot count, date modes, approval and visibility flags; status changes require an explicit status. Missing required values and malformed fields refuse the write, log a Warning and show the form again with what was typed. Explicit false flags and the None priority remain valid. A refused status change preserves the existing status and blocked note.
- GDPR: export lists the person's tasks with state (Confirmed or Requested) and date; erasure removes their places and requests; a decline reason is stored nowhere but the email and the audit entry; a merge moves them to the survivor, keeping one row, confirmed winning. Task text is not tied to a person and stays.
- Demo story: `Services/Demo/TasksDemoStory.cs`, after Teams. It has dated tasks with a three-step dependency chain, one task waiting on two, tasks with one date and one task with none, so the timeline and the graph have something to show.

## Negative Access Rules

- A member **cannot** see a hidden task, or any task of a hidden team, unless they manage its team, are on it or asking to join it, or are TasksAdmin, Board or Admin. `/Tasks/{id}` answers 404.
- A member **cannot** create, edit, assign, unassign, link, hide, cancel or delete tasks without `Tasks.Manage` on the task's team.
- A key holder **cannot** bulk-load a payload that names a team where they lack `Tasks.Manage`, or a team that does not exist: the same 403 for both, and nothing is checked or created, even for the other teams.
- A bulk load **cannot** put people or a status on a task, or link to a task outside the payload.
- A manager **cannot** touch tasks of a parent or sibling team, and **cannot** move a task to a team they do not manage.
- A person confirmed on a task **cannot** cancel it, edit it, or change who is on it.
- A person only requested on a task **cannot** set its status; they still see it when hidden, so they can withdraw.
- A member **cannot** claim a task they cannot see, a done or cancelled task, a full one, or one they are already on or have asked to join (`TasksAccess.CanClaim` for the button, the service for visibility and the state rules).
- A member **cannot** approve or decline requests, release someone else's place, or withdraw someone else's request: approve and decline need `Tasks.Manage` on the task's team; release and withdraw act only on the caller's own row.
- A manager **cannot** approve or decline a request that does not exist, and approving or declining never touches a confirmed place.
- The waiting-requests entries on Home appear only for holders of `Tasks.Manage` on the team; nobody else, and not a person for their own request.
- Board, plain members, people confirmed on a task and requesters themselves **cannot** see who has asked to join: the requests card is for the team's managers only, and lists and the board show counts of confirmed people.
- A member **cannot** see a hidden task, or any task of a hidden team, on the timeline or in the graph: bars never carry them, and a link to one is "a hidden task" with no title, status or link.
- Board **cannot** change any task.
- A member **cannot** see, list or call the manager MCP tool (`task_manage`) without `Tasks.Manage` on some team, and a manager **cannot** use them on a team they do not manage: each call re-checks the task's team and answers "You may not do that."; a hidden task the caller cannot see answers "No such task." to every MCP action, as the page answers 404.
- Only TasksAdmin, Board and Admin **can** open `/Tasks/Admin`; managers cannot. It is read-only.

## Triggers

- A write to a task, its people or its links writes an audit row.
- A claim, release, request, withdrawal, approval or decline writes one audit row; an approval or decline also queues one email to the requester.
- A merge writes a `TaskAssigned` audit row on the survivor when places moved.
- Erasure of a user removes their places and requests; it writes no audit row.

## Cross-Section Dependencies

- **Users**: `IUserService.GetUserInfoAsync`, to check a person exists before assigning, and for the address and language of an answer email.
- **Email**: `IEmailService.SendAsync` and `EmailMessage`/`MessageCategory` from `Humans.Email.Contracts`; `IEmailPreviewContributor` for the gallery.
- **Home**: `ISectionThingsToDo`, the waiting-requests entries.
- **Teams** (through a slot): Tasks implements `ITeamTasksPart` (declared in `Teams.Contracts`) with a view component, the tasks card on the team page. Teams calls no Tasks code.
- **Permissions**: declares `Tasks.Manage` (`ISectionPermissions`, owner kind `Team`); `GetOwnersAsync` and `RequireAsync` in `TaskService`.
- **Auth**: `ISystemRoleService.GetActiveForUserAsync` in `TaskService`, for who sees hidden tasks.
- **Teams.Contracts**: `ITeamService` for team names, slugs, hidden and active flags; `TeamOwner`, `SlotPriority`.
- **Backdoor** (consumer): calls `ITaskWrite.BulkLoadAsync` from its bulk-load controller.
- **Settings**: `ISettingsService` for event names, gate opening dates and the active event.
- **Audit**: `IAuditLogService.LogAsync`, `IAuditActionContributor`.
- **Gdpr / Users**: `IUserDataContributor` and `IUserMerge`, implemented by `TaskService`.

## Architecture

**Owning services:** `TaskService`
**Owned tables:** `task_items`, `task_assignments`, `task_dependencies`
**Status:** (A) Migrated: new section, 2026-11-22; bulk load; claiming, requests, emails, Home entries and the open-tasks board; task rows and the team-page card; the timeline and dependency graph.

### Public contract

| Public interface | Methods | Notes |
|---|---:|---|
| `TasksPolicies` | — | `Read`: the policy name for `/Tasks/Admin` |
| `TasksSystemRoles`, `TasksPermissions` | — | The `TasksAdmin` role and the `Tasks.Manage` key |
| `ITaskWrite` | 1 | `BulkLoadAsync`, with `BulkLoadRequest`, `BulkLoadTask`, `BulkLoadDate`, `BulkLoadResult`, `BulkLoadProblem`, `BulkLoadedTask`. Consumed by Backdoor only |

Nothing else is public: the MCP tools (`Mcp/`), `TasksManagerPolicy`, `ITaskService` (including claim, release, withdraw, approve and decline), `TasksEmails`, its DTOs and the entities are internal. Claiming adds no public surface; the team-page card is Tasks implementing Teams' `ITeamTasksPart`, which adds none here.

- No caching decorator: low traffic; the dataset loads whole per request.
- `TaskService` is the only repository caller (`ITaskRepository`, `Data/`) and never imports `Microsoft.EntityFrameworkCore`.
- Display stitching: team and event names resolve through `ITeamService` and `ISettingsService`.
- `TaskService` contributes live work through `INotificationMeterContributor`: pending requests for active callers who currently manage the owning team. Each row links to the task, including finished tasks still awaiting an answer. Decisions or lost permission remove the work. These requests never generate bell prompts.
- Tests: `tests/Humans.Tasks.Tests/`.
