<!-- freshness:triggers
  src/Sections/Humans.Notifications/**
  src/Sections/Humans.Notifications.Contracts/**
  src/Sections/Humans.*/*NotificationSources.cs
  src/Sections/Humans.*/Services/*NotificationMeters.cs
  src/Sections/Humans.Workgroups/Services/WorkgroupService.cs
  src/Humans.Web/Views/Admin/Index.cshtml
  src/Humans.Web/ViewComponents/AdminNavItems.cs
  src/Humans.Base/Interfaces/ISectionChrome.cs
  src/Humans.Web/wwwroot/js/site.js
-->
<!-- freshness:flag-on-change
  Check personal acknowledgement, routing, live work, the Problems panel and parity
  between browser and machine reads. The broader Admin dashboard layout is a separate design.
-->

# Notification Board

**Approved design.** See the [invariants](../Notifications.md) and [browser journeys](notification-inbox.md). The broader dashboard layout remains a separate decision.


## What zero means

**Zero means there are no new personal alerts left to read.** I can read everything,
close the app and come back tomorrow to find the same unfinished work.

| Surface | Question | What clears it |
| --- | --- | --- |
| **Unread** · personal bell | What do I need to see? | I open or acknowledge the alert. A prompt also leaves when its work ends. |
| **My work** | What can I act on now? | The owner stops offering the action to me. Reading has no effect. |
| **History** | What personal news have I seen? | Read outcomes stay until they expire. |
| **Problems** · Admin dashboard | What needs operational intervention? | The condition disappears at its source. |

A human asks to join a team. Each eligible coordinator receives one prompt. An Admin
who also coordinates the team receives it once. Reading it clears only that person's
alert. The request stays in each coordinator's work list until someone decides it or
the applicant withdraws. The applicant gets a personal decision notice if enabled.

When an active workgroup loses its last coordinator, the gap appears in **Problems**.
It generates no bell alert, Board task, machine inbox item or email.

## Reading and acting

- Count distinct unread personal alerts of both classes. Hide the badge at zero.
  The popup, unfiltered Unread tab and machine reads use the same set. A cap such
  as `9+` only changes the display. Sort urgent alerts first, then newest first.
- Listing alerts leaves them unread. Give every alert **Mark read**, including those
  without links. Opening one uses an antiforgery-protected POST before a local redirect.
  A GET, including link prefetch, never acknowledges anything.
- Keep a separate **My work** link in the popup with a quiet count of current actions.
  Its count never contributes to the bell. One action reached through several roles
  counts once. Show the next action and why the viewer is included. Work links go
  directly to the owning section.
- **Open inbox** opens `/Notifications` with Unread, My work and History always
  reachable. Keep My work visible when Unread is empty. Search the active view and
  distinguish no matches, no unread alerts and unavailable data.
- **Mark all read** applies to the personal unread IDs shown when the control was
  rendered. In filtered views label it **Mark results read** and restrict it to those
  results. Later arrivals survive. Remove the single and bulk Resolve and Dismiss
  routes. Acknowledgement changes only the signed-in recipient's `ReadAt`.
- Recheck ownership and live eligibility on every write and follow, including stale
  forms. Reject malformed or foreign selections before any write. Ignore completed
  prompts and make repeats harmless. Accept no caller-supplied viewer or destination.
  The destination still authorizes the operation.
- On success refresh the list, badge, popup and empty states from the server. A reload
  preserving tab and query suffices. On failure retain the selection and badge, announce
  the error and offer Retry. Keep Close and the inbox link outside the fetched popup
  content so a stalled request leaves a touch user a way out.
- Support keyboard access, distinct control names, Escape and focus return. Use section
  resources in every supported culture. Link to [communication preferences](../../../Humans.Email/Docs/features/communication-preferences.md)
  and label which optional alerts the toggles change. Preserve consent gates and email
  preferences. No new email channel or digest is proposed.

## A replacement for the Admin dashboard

The Problems panel is part of this change. The rest of this layout is a reference for the separate dashboard redesign.

Keep the [Admin Shell](../../../../../docs/sections/admin-shell.md), sidebar and `/Admin`
entry point. Redesign the landing page around decisions. On a phone use the same order
in a single column.

1. **Problems** leads with exceptions the current operator can investigate. Each row
   says what is wrong, which section owns it and where to fix it. Urgent conditions
   come first. Hide the panel when every eligible check succeeds and returns nothing.
2. **Queues and tools** uses the authorized `ISectionAdminNav` links and positive
   counts already collected by [AdminNavItems.ForRequestAsync](../../../../Humans.Web/ViewComponents/AdminNavItems.cs).
   Keep the full set of tools in the sidebar. Routine totals such as all-team requests
   and pending automatic deletions stay in the owning sections. My work remains
   accessible through the bell.
3. **Overview** puts useful context such as staffing, tickets and activity below the
   work. Keep presence and general statistics secondary. Move diagnostic detail to
   the existing operator tools. Preserve access to current tools through the sidebar.

### A section-owned Problems panel

Start with one check. Workgroups reads its register and returns a row for each active
group with no current coordinator, regardless of how it happened. The row names the
group and links to its [existing controls](../../../Humans.Workgroups/Views/Workgroups/Details.cshtml)
on `/Workgroups/{slug}`. Offer “Set coordinators” when the group has current members.
If no one can be appointed, offer “Review group” so an Admin can review membership
or close it. The panel never performs the action itself.

**Visibility is `AdminOnly`.** This keeps the coordinator gap off the
Board's dashboard. A Board member who also holds Admin sees it in that capacity.
The existing `BoardOrAdmin` policy still governs appointments on the workgroup page.
Never expose a departed person's identity or the reason they left. Appointment or
closure removes the row on the next read.

**Contract.** A tableless Problems section owns the following types in its
`Contracts/`. Every participating section can reference that contract without referencing
the Shell. Problems depends only on Base. It has no dependency on Notifications.

| Proposed type | Responsibility |
| --- | --- |
| `IProblemsFanout : IFanout` | One read, `Task<IReadOnlyList<Problem>> GetProblemsAsync(CancellationToken ct)`, for the current caller. Empty means no visible problems. |
| `Problem` | A section-qualified stable key, owning section label, `TileSeverity`, concise description, action label and local destination. No entities, user IDs, raw exceptions or HTML. |

- Sections opt in through their own `Section.Register` and declare their keys locally.
  Use the service that supplies the read. The contributor checks the current caller
  before loading sensitive data. It returns an empty list for an ineligible viewer,
  nobody or a system caller. Ordinary denial never throws or causes a partial result.
  The destination independently enforces access.
- Workgroups checks `ICurrentUserContext` and Auth's `IsUserAdminAsync` before
  reading `IWorkgroupService.GetRegisterAsync`. Keep viewer checks scoped and the
  shared register independent of the viewer. No user ID is accepted from the client.
- A scoped `IOrchestrator` reads `IEnumerable<IProblemsFanout>` sequentially and
  merges results by key. Log duplicate keys and render one row. Propagate caller
  cancellation. Isolate other failures and show a generic incomplete status without
  revealing restricted details. Never report all clear on error.
- Add a dedicated `ChromeSlots.AdminProblems` constant in Base. Problems
  contributes its panel through `ISectionChrome`. The Shell renders this slot first,
  then the authorized queue links, then `AdminSummary` and the existing
  `ChromeSlots.AdminDashboard` cards. Moving the existing slot would move every card.
  Keep `AnyAdminRole` on the page and the existing policies on each card.
- The Shell holds no list of contributors and calls no individual section. Adding a
  check changes only its owner. Validate local links and encode text. Use a section
  prefix and an entity key such as `workgroups/no-coordinator/{workgroupId}`.
- Admin tiles supply aggregate values and lack per-condition links. Notification
  meters represent someone's work. A Problem exists only while its owner returns it.
  Re-evaluate on dashboard reads only. No polling, persistence, alert delivery,
  acknowledgement, dismissal or extra routes.

## Personal alerts and live work

Keep `Notification`, `NotificationRecipient.ReadAt`, `INotificationEmitter` and the
section-owned source registry. Personal read state survives restarts and device changes.
Keep the work list as a live view of what each section currently offers the signed-in
human. This avoids an all-user index and a reconciliation job.

**Outcome** (`Informational`). A fact the recipient may retain, such as a declined
request. Send individually, subject to `InboxEnabled` in its category. Reading moves it
to History. Store only copy safe to retain and avoid destinations requiring temporary privileges.

**Prompt** (`Actionable`). A specific action for a person or named owner. Send individually
when the action arises. Reading it leaves the work visible. Ended prompts disappear from
all interactive views. A failed delivery never hides live work. A newly appointed coordinator
inherits the current queue without a burst of old alerts.

### Matching a prompt to work

Extend `NotificationMeter` with an optional collection of `(Source, SourceKey)` pairs
for prompts represented by the row. Empty for work without prompts. Existing
`INotificationMeterContributor` supplies viewer, audience, positive count, priority
and local destination. A count alone cannot identify which ballot was cast.
`ISectionThingsToDo` serves Home and has no prompt identity. Keep its useful suggestions.

Expand the existing Camps, Consent, Governance, Teams and Users contributions where
needed. Shifts, Issues, Rideshare, Preapprovals, Expenses, Workgroups and Tasks need
work contributions of their own. Reuse each owner's service predicates and public
contracts. A queue can group several actions with a link to the matching pending set.

- Each owner builds its key in one place for sending, matching and resolution. Use
  existing stored source names for compatible copy. Require a nonempty key on every
  actionable send. Reject and log a missing or invalid key at dispatch without rolling
  back a committed business action. Keep prompt keys internal.
- A key identifies the target. An open delivery for the same recipient, source and key
  keeps its ID, creation time and `ReadAt` through retries. To start a new occurrence,
  the owner resolves the previous one before sending a fresh delivery. A → B → A
  assignment alerts A again. Reapplying after withdrawal creates a new request ID.
  Rewording, another cancellation during one gap or a scheduled reminder cannot renew it.
- Owners use `INotificationAutoResolve` after committed transitions. Resolve one voter's
  prompt on casting and all matching prompts on close. Include every completion path,
  including withdrawal, reassignment, cancellation and restoring adequate shift coverage.
  Coalesce duplicate open copies before testing unread state. If either account read
  the same open occurrence before a merge, keep it read.
- The [meter provider](../../Services/NotificationMeterProvider.cs) collects work for the
  current viewer. Intersect open prompts with the viewer's live keys and use the live
  destination. This catches time-based expiry, revoked access and missed resolution.
  Share one result per request. Skip contributor reads on header-only requests without
  candidate unread prompts. Measure the header with and without prompts.
- If an owner fails, omit its unverified prompts and work. Show a distinct unavailable
  badge state and an incomplete-results warning with Retry. Keep healthy results usable.
  Never acknowledge omitted items, retire a delivery or show a false zero. Where Backdoor
  or MCP cannot represent partial results, return a retryable error. A successful retry
  restores still-eligible items with their existing read state.

## Routing by owner

The table marks which actions also generate a personal **prompt** on arrival.
Admin fallback queues are work-only. General oversight stays on the dashboard.
A **notice** is a personal outcome. Preserve independent email and audit paths.

| Owner | Live work and personal alerts | Prompt key | Leaves work when |
| --- | --- | --- | --- |
| Teams | Join request and prompt for its coordinators. Admin fallback when none are eligible. Applicant gets a decision notice. | Request ID | Decided, withdrawn or team closed |
| Shifts | Upcoming shift below minimum for coordinators. High-priority prompt when a cancellation opens a gap. Further losses update the shortfall. Copied rotas send coordinators a one-time informational notice with the review link. | Shift ID | Filled, cancelled or started |
| Issues | Unassigned work goes to its routed queue with Admin fallback only for queues without an owning role. Assigned work follows the eligible assignee. Prompt on assignment by someone else. A reporter reply raises the item's priority for that handler or the unassigned queue. | Issue ID | Reassigned, transferred, access lost or closed. Reopening restores eligible work |
| Consent | Required signature and prompt for the affected human. Review work for Consent Admins. Other authorized reviewers retain dashboard access. | Document version ID | Signed, superseded or no longer required. Reviews leave on decision |
| Users | Show account status. Offer recovery through the outstanding consent when that is the remedy. Avoid a second prompt for the same signature. | Via Consent | Restored or no longer applicable |
| Governance | Board application votes stay work-only. Prompt eligible voters with outstanding ballots. Respect the frozen roster and tally embargo. | Vote ID | Voted, decided, cancelled or closed |
| Governance | Prompt the term holder in the renewal window. | Term application ID | Renewal submitted, renewed or expired |
| Camps | Work for current leads on pending requests, grouped by eligible season. | None | Decided, withdrawn, season closed or lead role lost |
| Rideshare | Prompt the person who can decide. Send the other party an acceptance or decline notice. | Interest ID | Decided, withdrawn or no longer actionable |
| Preapprovals | Prompt the program managers for applications. Prompt the beneficiary while a grant can be claimed. | Existing request and file-by keys per grant | Decision, claim, revocation or day after the local deadline. Resolve before reissuing on release or deadline change |
| Expenses | Preserve the prompt when a revoked grant is held by a report. Expenses uses its existing grant read to show matching work to a submitter able to correct or withdraw it. | Grant and report IDs | Report no longer needs correction |
| Workgroups | Board decisions on registrations, referrals and delivered documents. Coordinators see membership requests and updates due. Overdue changes urgency. | None | Decided, withdrawn, updated or no longer due |
| Tasks | Pending requests for existing team managers. | None | Decided or permission lost |

Keep direct personal notices for membership and role changes, shift assignments and
reviews, governance and workgroup decisions, grant changes, profile decisions, connections,
Workspace readiness and facilitated messages. Preserve campaign eligibility and channel
preferences. Keep routine team joins, shift activity, document chatter and intermediate
issue updates in the owning section. Keep the reporter's reply email and terminal decision
notice. Retired sync failures stay in the logs.

Preserve the Workgroups rhythm job's audited personal update nudge under Governance
preferences and its overdue-registration audit. An overdue registration changes the
Board queue's urgency. Never audit dispatch of a removed notice. Keep profile, dietary,
medical, shift information and survey suggestions on Home.

### Issue confidentiality

Use [Issues' handler policy](../../../Humans.Issues/Docs/authorization.md) for the picker
and every assignment write, including machine writes. Being active or the reporter
does not confer handling rights. Recheck recipients on assignment, comments and transfer.
When an assignee loses eligibility, give the current queue the work. Use neutral in-app
copy without titles, descriptions, comments or screenshots.

## Cutover and verification

The public changes include `IProblemsFanout` and its `Problem`
result, the `AdminProblems` slot and the optional prompt keys on `NotificationMeter`. The machine snapshot reports incomplete results. Grant data carries the holding report and prompt identity for corrections.
Keep the dependent changes on this branch. Verify the following in order before
switching the readers and removing their old paths.

1. **Protect recipients.** Align Issues eligibility. Introduce neutral replacement
   sources and retire `IssueSubmitted`, `IssueAssigned`, `IssueComment` and
   `IssueStatusChanged` under their original names. Exclude old content immediately
   from lists, counts, direct links, machine reads and GDPR export. Retain the
   recipient's own delivery metadata in the export while those rows exist.
2. **Fix acknowledgement.** Extend `MarkAllRead` to accept the rendered selection.
   Treat a missing selection as an error. Verify last-row refresh and mobile recovery.
3. **Introduce the Admin Problems panel.** Verify the Problems panel, Workgroups check
   and repair links before disabling the old Board send in `WorkgroupService.EraseForUserAsync`.
   Switch both in the same deployment. Preserve erasure and appointment audit behavior.
4. **Move work to its owners.** Verify every prompt source and the Board's registration
   and document queues before removing `SendToRoleAsync` and shared delivery.
   Preserve `IUserMerge`, source-driven resolution and the existing schema, including
   resolver attribution. Retire `WorkgroupRegistrationPending`, including the former
   coordinator-loss broadcast, and other abandoned source names. For sources with
   mixed uses, preserve safe individual outcomes and exclude old role broadcasts.
5. **Switch readers together.** Bell, inbox, [Backdoor and MCP](notification-api.md)
   share recipient scope and eligibility. Machine reads remain read-only. Preserve
   separate unread and work projections. Apply MCP filters and limits after authorization.
   Keep safe existing outcomes and read state. A legacy prompt requires an exact live
   match. Never guess from copy or replay old alerts. Existing work comes from its owner.

Retired unresolved rows follow the existing cleanup job. Resolved rows expire after
seven days. Apply the 30-day news window to prompts too, on reads and in cleanup.
After expiry, only a new business event can create a fresh prompt. Ordinary reminders
never recreate one, even after purge. Work remains visible until it ends. Keep merge,
export and erasure for stored personal data. No manual resets, backfills or schema drops.

### Acceptance checks

- A busy Admin can reach zero. Two coordinators acknowledge independently. New arrivals
  survive an older bulk submission. A filtered read leaves nonmatches unread. After a
  restart, the bell stays clear and the unfinished request is still in My work.
- The last acknowledgement clears the list and badge immediately. A failed POST keeps
  the row. Contributor failure cannot look like success in the browser, API or MCP.
- For every prompt source, exercise real dispatch, visibility, acknowledgement, continued
  work and removal. Cover expired grants, a refilled then understaffed shift, assignment
  back to a prior owner, omitted keys, repeat reminders beyond retention and role loss.
- An ineligible assignee is refused. No issue detail escapes through old notices,
  stale links or an export. A non-recipient cannot read, follow or mutate an alert.
- Losing the last coordinator produces one Admin problem and no alert. Test erasure
  and an already empty group. Appointment or closure clears it. A Board-only viewer
  and an unrelated operator see neither the row nor an incomplete warning for it.
- A failing check leaves unrelated rows usable. A second test contributor requires
  no Shell or Notifications edit. Check Problems → Queues → Overview with existing
  cards present and the empty state with no eligible problems.
- Exercise phone and desktop, keyboard access, every supported culture, account merge,
  deletion, existing preferences, pre-active access and dashboard links.
