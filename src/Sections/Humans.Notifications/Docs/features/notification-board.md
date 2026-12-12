<!-- freshness:triggers
  src/Sections/Humans.Notifications/**
  src/Sections/Humans.Notifications.Contracts/**
  src/Sections/Humans.*/**/*Notification*.cs
  src/Sections/Humans.*/**/*Notification*.cshtml
  src/Humans.Web/wwwroot/js/site.js
-->
<!-- freshness:flag-on-change
  Check personal acknowledgement, work eligibility, source routing, retention,
  and parity between the bell, inbox, dashboard and machine reads.
-->

# Notification Board

**Proposed revision for Peter's review. Implementation has not started.**
The [running inbox](../Notifications.md) and its [browser journeys](notification-inbox.md) still apply.

## What zero means

**Zero means I have seen every current alert addressed to me.** I can reach zero while
someone still needs to approve a request. Opening the work list tomorrow must still show that request.

A coordinator receives a team request. It appears once in **My work** for each eligible
coordinator. An Admin who also coordinates the team sees it once. Other Admins can inspect
the team summary. When a coordinator decides the request, it leaves everyone's work list
and the applicant gets a personal outcome. Acknowledging the outcome affects only the applicant.

| Surface | Question | What clears it |
| --- | --- | --- |
| **For me** · bell and Unread | What do I need to see? | My acknowledgement or opening the alert. A prompt also leaves when its work ends. |
| **My work** | What can I act on now? | The owning section stops offering the action to me. Reading has no effect. |
| **History** | What personal news have I seen? | Retention. Read outcomes remain available here. |
| **Oversight** · existing section dashboards | What can I monitor? | The section updates its own figures. Routine totals never light the bell. |

A role grants access. The owning section decides who has a job to do. The bell gives
no special weight to being an Admin.

## Reading and acting

- The badge counts distinct unread personal alerts of both classes. Hide it at zero.
  Use the same set for the popup, unfiltered Unread tab and machine reads. A display cap
  such as `9+` still opens the full set. Sort urgent alerts first, then newest first.
  A filtered result count is labelled separately.
- Opening the popup or listing alerts leaves them unread. Every alert has **Mark read**,
  even without a link. Following its local link also marks it read. Work links go directly
  to the owning section. Show the next action and why the viewer is included.
- The popup has an inbox link and a separate **My work** link, without queue totals in
  the unread list. **See all** opens the full inbox with Unread, My work and History
  always reachable. When Unread is empty, say “No unread notifications” and keep My work visible.
- **Mark all read** applies to the personal unread set shown when the control was rendered.
  Send those alert IDs, validate ownership server-side and leave later arrivals unread.
  In a filtered view label the action **Mark results read** and restrict it to those results.
  No read action changes a shared parent, resolves work or affects another recipient.
  Remove browser Resolve and Dismiss, including bulk writes and direct POSTs.
- After success refresh the badge, open popup, list, totals and empty states from the
  same server result. A normal reload preserving tab and query is sufficient. On failure
  keep the selection and badge, announce the error and offer retry. Search applies to
  the active view. Distinguish no matches, no unread alerts and unavailable data.
- Keep Close, Retry on failure and the inbox link usable while the phone overlay is
  loading or offline. Support keyboard navigation, distinct accessible control names,
  Escape and focus return. Use section resources in every supported culture.
- Link to [communication preferences](../../../Humans.Email/Docs/features/communication-preferences.md).
  Label which optional alerts the toggles change. Preserve email settings, existing
  mandatory delivery and consent gates. No new email channel or digest in this revision.

## How the data fits

Keep the board as a live view of work. Build it for the current caller from the section
contributors already used for [work queues](../../Services/NotificationMeterProvider.cs).
Each owner computes the same eligibility, count, current destination and localized explanation
as its decision page. Return one actionable row or a grouped queue with a link to those
pending items. Union overlapping roles before counting. A person losing a role loses the
work on the next read. A new coordinator inherits the queue without a burst of old alerts.

Keep `Notification`, `NotificationRecipient.ReadAt`, `INotificationEmitter` and the existing
source registry for personal delivery. Acknowledgement survives restart, devices and
repeated reminders. Notifications owns that fact. Each source section owns completion.
There is no second copy of the world's work to rebuild, reconcile or administer.

### Two kinds of personal alert

1. **Outcome** (`Informational`). A fact the recipient may retain, such as a declined
   request. Send one personal delivery per recipient, subject to `InboxEnabled` in its
   category. Marking it read moves it to History. Store only copy safe for that person
   to retain. Omit sensitive details and links that depend on temporary privileges.
2. **Prompt** (`Actionable`). A direct personal action such as signing a particular
   document version. Always deliver to the eligible individual. Require the owner's
   source name and a stable `SourceKey` for that occurrence. Show it only while that same
   action is in their live work. Acknowledging it leaves the action in My work.
   Ended prompts disappear from all interactive views. Work remains available even
   if sending the prompt failed.

**Proposed contract change, subject to Peter's approval.** Add an optional collection
of `(Source, SourceKey)` pairs to `NotificationMeter` for the prompts represented by
that work row. Default empty for queues. `INotificationMeterContributor.GetMetersAsync`
already supplies the viewer, audience, count, priority and destination. Counts alone
cannot say which ballot was cast. `ISectionThingsToDo` serves Home and has no prompt
identity. A single optional property allows owner filtering without a new publisher,
write API, all-user index, scheduled rebuild or admin view of other people's inboxes.

The notification read orchestrator combines the viewer's deliveries and live work.
Contributors read only their own services and public contracts. Keep repositories in
their owners. Never send prompt keys to the browser or external clients.

- Apply recipient scope, source policy and retention first. For prompts keep the newest
  delivery per viewer, source and occurrence **before** filtering on read state.
  Intersect with that viewer's live keys. Use the live destination. A read prompt
  cannot uncover an older unread copy. The same key on a grouped row still refers to
  one underlying action.
- Repeating the same occurrence preserves its delivery ID and `ReadAt`. The emitter
  currently appends on every send. Reuse an existing open recipient delivery for a
  repeated prompt, updating copy and urgency in place. A fresh request, document version,
  ballot or assignment gets a distinct occurrence. Use an owner-stable identity,
  never a render time, count or translated title. A new assignment to the same person
  after a transfer must alert again.
- Owners use `INotificationAutoResolve` after committed transitions when possible.
  Use recipient-scoped resolution for one voter's ballot and keyed resolution for
  closing the vote. The live check also covers clock changes and missed cleanup.
  A reminder never silently reverses acknowledgement. Keep genuine deadline changes
  distinct from scheduled reminders.
- Skip work reads for the badge if there are no candidate unread prompts. Otherwise
  share one viewer-scoped snapshot within a request. Use the owners' existing caches.
  Measure the common header path with and without prompts before release.
- If an owner fails, omit unverifiable prompts and work from that owner, log the
  failure and indicate a partial result. Keep healthy sections usable. Never acknowledge
  omitted items or claim everything is clear. A failed read cannot retire a delivery.
  The next successful read restores still-eligible items with their read state intact.

## Routing by owner

**Work** means a live queue or action. Only rows marked **prompt** also create a
personal unread alert. A **notice** is a personal outcome. Preserve existing independent
email and audit paths. Recheck the section's decision rules when wiring these routes.

| Owner and trigger | Who sees what | Ends or changes when |
| --- | --- | --- |
| Teams · join request | Work for current coordinators. Admin fallback for teams without an eligible coordinator. All-team totals stay on Summary. | Decided, withdrawn or team closed. The applicant gets a decision notice. |
| Shifts · staffing | One work item per upcoming shift below minimum for its coordinators. Show the current shortfall. Routine signup and bail activity stays in the section. | Filled, cancelled or started. A further cancellation updates the shortfall. |
| Issues · unassigned | Work for the routed handlers. Preserve Admin fallback for queues without an owning role. Never copy every routed issue to Admin. | Assignment, transfer or terminal status. Reopening restores the appropriate work. |
| Issues · assigned | Work and a prompt for the eligible assignee. Reporter replies go to that handler. Without an assignee the owning queue handles them. | Reassignment, transfer, lost eligibility or closure. Re-evaluate the destination queue immediately. |
| Consent · required document | Work and prompt per outstanding required version for the affected human. Use the same pending predicate as Home. | Signed, superseded or no longer required. |
| Consent · review | Work for Consent Admins. Board and general Admin visibility stays on the review dashboard. | Reviewed or no longer eligible. Admission remains independent. |
| Users · access and deletion | Personal recovery action and prompt where self-service is possible. Otherwise show account status. Pending deletion stays on Users Admin during automatic processing. | Restored or no longer applicable. Operational failures stay visible to operators. |
| Governance · voting | Board application votes are work for each outstanding voter. Open assembly ballots are work and prompts only for eligible voters yet to vote. | Individual vote, decision, cancellation or close. Preserve the frozen electorate and tally embargo. |
| Governance · terms | Work and prompt for the expiring term in the renewal window. | Renewal submitted, renewed or expired. |
| Camps · request | Work for current leads of eligible seasons, grouped by season. | Decision, withdrawal, season closure or loss of lead role. |
| Rideshare · interest | Work and prompt for the person who can decide. Personal acceptance or decline notice to the other party. | Decision, withdrawal or loss of an actionable trip or request. |
| Preapprovals · grants | Manager work for undecided applications. Beneficiary work and prompt for a fileable grant. Group reminders by grant and deadline. | Decision, claim, revocation or expiry in the organisation's time zone. A release or changed deadline re-evaluates eligibility. |
| Workgroups · decisions | Board work for pending registrations, referrals and delivered documents awaiting a decision. Coordinator work for membership requests and updates due. | Decided, withdrawn, updated or no longer due. Overdue changes urgency. |
| Home · other contributions | Keep profile, dietary, medical, shift information and survey suggestions on Home. Task managers retain actionable requests in My work. | Use the owner's existing completion rules. No badge for suggestions. |

Keep direct personal outcomes for team and camp membership or role changes, shift
assignments and reviews, governance and workgroup decisions, grant changes, profile
decisions, access or connection changes, Workspace readiness and facilitated messages.
Keep opted-in campaigns subject to their own delivery policy. Leave routine team
joins, shift churn, document activity and issue status chatter in the owning section.
Keep the reporter's existing reply email and give the reporter a terminal decision notice.
Preserve current retired sources, including sync failures already routed to logs.

### Issue confidentiality comes first

Use [Issues' handler policy](../../../Humans.Issues/Docs/authorization.md) for the picker
and every assignment write, including machine writes. An active account alone is
insufficient. A reporter may see their issue without being eligible to handle it.
Recheck every recipient on assignment, comments and transfers. If an assignee loses
eligibility, show the work to the current eligible queue and stop further delivery to
the former handler. Keep descriptions, comments, titles and screenshots inside Issues.
Use neutral alert copy. Opening the destination always checks current rights.

## Cutover and verification

1. **Protect recipients and fix the controls.** Align Issues eligibility. Use existing
   read endpoints with antiforgery and recipient checks. Remove shared inbox actions.
   Verify the last-row refresh and mobile recovery before moving sources.
2. **Move work to its owners.** Wire the live predicates and prompt keys. Compare
   against the actual queues with representative humans. Cover every existing source,
   including Workgroups and Preapprovals, before switching reads together. Keep the
   dashboard's `ISectionThingsToDo` contributions and reuse owner predicates there.
3. **Switch every reader together.** Bell, popup, inbox, [Backdoor and MCP](notification-api.md)
   use the same caller and eligibility rules. Keep machine reads read-only, scoped to
   the authenticated principal and existing access rules. Preserve unread rows and
   live counters as separate projections. MCP source filters and result limits apply
   after authorization. Never expose a second person's inbox, even to an Admin.
4. **Handle existing deliveries.** Keep eligible personal outcomes and their read state.
   Hide legacy work broadcasts and unverifiable prompts from counts, lists and direct
   links. Never infer ownership from message text. Existing work comes from the live
   queues without replaying alerts. Keep stable stored source names. Use section-owned
   retirement and the normal reviewed cleanup path. No manual resets or table drops.

Keep the existing seven-day retention for resolved rows. Apply a 30-day delivery
window to personal news and prompts, including acknowledged ones. Open work stays
discoverable for as long as it is actionable. Preserve merge, GDPR export and erasure
for stored personal data. Do not retain withdrawn issue content in a new projection.
The source audit records business actions. Personal reads have no business side effects.

### Acceptance checks

- An Admin with routine pending deletions and team backlogs can reach zero. A coordinator
  can still find every pending request after reading all alerts and restarting the app.
- Two recipients acknowledge independently. A later arrival survives an older bulk
  submission. A non-recipient cannot read, follow or mutate an alert.
- The last acknowledgement clears the badge and list without a manual refresh.
  A failed POST keeps the row. A failed contributor shows incomplete results and recovers.
- An assignment to an ineligible human is refused. Reassignment removes old work,
  including from API and MCP. No issue details leak via notices or old links.
- A signed consent, withdrawn ride request, cast ballot, filled shift and expired grant
  each leave the work list without inbox maintenance. An unrelated item stays open.
- Exercise phone and desktop, keyboard access, every supported culture, account merge,
  deletion, existing preferences, pre-active access and the dashboard's links back to work.
