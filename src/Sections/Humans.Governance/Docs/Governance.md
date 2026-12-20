<!-- freshness:triggers
  src/Sections/Humans.Governance/**
-->
<!-- freshness:flag-on-change
  Application state machine, Board voting flow, term-expiry calculation, BoardVote deletion-on-finalize, and the assembly-vote lifecycle (roster snapshot at open, embargo + audited peek, recorded-ballot history, ranked-pairs counting chained along the agenda) — review when Governance service/entities/controllers change.
-->

# Governance — Section Invariants

Colaborador and Asociado tier applications, Board voting workflow, term lifecycle, and the association's binding assembly votes. **Not** volunteer onboarding — that lives under `src/Sections/Humans.Onboarding/Docs/Onboarding.md` and is explicitly a separate track.

Assembly dates and times on the overview and assembly cards use the shared date-time display formatter in the organization timezone.

## Purpose

Governance is where the association decides things about itself on the record: who becomes a Colaborador or Asociado, for how long, and what the Asociados vote on. It also answers, for the rest of the app, "is this person in good standing?"

**What good looks like.** Every decision has a recorded owner, date and reason. A member can see their own standing and history without asking anyone. A binding vote cannot be read early without leaving a trace, cannot change after it closes, and can be checked by hand from the published result.

**Deliberate choices.** Individual Board positions are destroyed at decision time; only the collective note survives. Electorates are frozen at open. Votes are never recounted. No caching where a cache could leak a tally.

**Out of scope.** Volunteer admission (Onboarding), consent records (Consent), team membership (Teams), proxy votes, quorum, PDF minutes.

## Overview

The `humans.asociados` gauge counts distinct humans with active approved Asociado terms on the current UTC date, including terms expiring today. Colaborador approvals, expired terms, and duplicate renewals do not inflate it.

The Governance page’s tier totals and Colaborador prompts use active approved terms, not cached profile tiers or historical approvals. A human with both commitments counts in each tier. The application-history page uses the same active-term rule for its Colaborador prompt.

The Governance page is the association's home for every signed-in member: tier totals and the Board head count, a card per General Assembly still to start or still voting (its agenda, and for a member on an open item's voter list a "Vote now" button into the voting flow with a voted / not voted marker per item), then a "Results are in" card per assembly whose voting closed in the last two weeks (each item's outcome, "See results", and "Your votes" for someone who was on a voter list), a "Needs a decision" card (open votes that belong to no assembly, closing soonest first, plus — for Board role holders only — the count of tier applications awaiting their vote; "nothing to decide" when it is empty, so the "All votes" link in its header is always there), the workgroups slot, a "Past General Assemblies" list (every other started assembly with no item open, newest first: its date links to the agenda, and a Results link where an item closed), the statutes, the viewer's own membership and application, and the Board role holders. A Volunteer sees the same page; only the Board-queue row and the membership card differ by viewer. The membership card leads with the viewer's status (Board outranks their tier) and "member since", the earlier of their first approved application and their first Board seat; the application block shows only while an application is pending, rejected, or the viewer holds no status.

## Concepts

- **Volunteer** is the standard membership tier. Nearly all humans are Volunteers. Becoming a Volunteer happens through the onboarding process — not through the application/voting workflow described here.
- **Colaborador** is an active contributor with project and event responsibilities. Requires an application and Board vote. 2-year term.
- **Asociado** is a voting member with governance rights (assemblies, elections). Requires an application and Board vote. 2-year term. There is no code-enforced prerequisite of being a Colaborador first — the Application/Create UI defaults the radio to Asociado when the applicant holds an active (unexpired) approved Colaborador term — the same `HasActiveApprovedTierAsync` rule the Applications index uses — but the Submit endpoint accepts either tier from any volunteer.
- **Application** is a formal request to become a Colaborador or Asociado. Never used for becoming a Volunteer.
- **Membership tier** is the member's current tier (Volunteer, Colaborador or Asociado), one `governance_membership_tiers` row per member, written by the approval and by term expiry. `MembershipTier` sits on `Humans.Governance.Contracts`; every other section reads it through `IGovernanceService.GetMembershipTierAsync` / `GetMembershipTiersAsync`.
- **Board Vote** is an individual Board member's vote on a tier application. Board votes are transient working data — they are deleted when the application is approved, rejected or withdrawn, and only the collective decision note and meeting date are retained (GDPR data minimization).
- **Term** — Colaborador and Asociado memberships have synchronized 2-year terms expiring on December 31 of odd years (2027, 2029, 2031...).
- **Assembly Vote** is a binding vote of the association (statutes Art. 8.2 / Art. 10). Distinct from a **Board Vote**, which is the Board's internal vote on one tier application, and from a Surveys **Asociado vote**. An assembly vote is a *secret ballot under embargo*: every ballot is changeable until close, the tally is invisible until close, only totals are ever shown, and the result is part of the permanent record. Ballots stay in the database linked to the voter; who voted what is only looked up there, in an emergency, never on a screen (Peter, 2026-12-10). Members asked that their votes not be kept, so earlier ballot versions are deleted at close and the Board shreds the choices 41 days after the assembly, once the legal challenge window has passed (Peter, 2026-12-20). Member journeys: [`features/assembly-votes.md`](features/assembly-votes.md); functional rules are below.
- **Roster** is the frozen list, snapshotted the instant a vote opens, of who was entitled to vote in it. It is the legal record of the electorate and the denominator for turnout, and is never recomputed.
- **Official / indicative** — official ballots (Asociados and Board role holders) are the only ones counted in the result; indicative ballots (Colaboradores and/or all Volunteers, per the vote's setting) are tallied separately and never merged in.
- **Embargo** is the rule that no read path returns per-option counts, rankings, or ballot content while a vote is Open. The one exception is the Admin **Peek**, which is itself recorded and listed on the results page.
- **Acta** is the minutes of a General Assembly. The results page renders a plain-text acta block (the numbers statutes Art. 8.6 requires) for the Secretary to paste in.

## Data Model

### Application

Tier application entity with state machine workflow. Used for Colaborador and Asociado applications (never Volunteer). Created via the Governance Applications route, linked from the Governance page; profile editing submits no application.

**Table:** `governance_applications`

| Property | Type | Purpose |
|----------|------|---------|
| Id | Guid | PK |
| UserId | Guid | FK → User — **FK only**, no nav |
| MembershipTier | MembershipTier | Tier being applied for (Colaborador or Asociado), stored as string |
| Status | ApplicationStatus | Current state (Submitted, Approved, Rejected, Withdrawn), stored as string |
| Motivation | string (4000) | Required motivation statement |
| AdditionalInfo | string? (4000) | Optional additional information |
| SignificantContribution | string? | Asociado-only: applicant's most significant contribution to Elsewhere or another Burn; maximum 2000 characters. |
| RoleUnderstanding | string? | Asociado-only: applicant's understanding of the asociado role and why they want it. No configured max length. |
| AsociadoCriteria | AsociadoCriteria? (200) | Asociado-only: the membership-policy criteria (legal repo `Policies/Membership.md` §1.4) the applicant ticked, a flags enum stored by name. Null for Colaborador and for applications submitted before it existed. Exported; kept on erasure as the grounds of the membership decision. |
| Language | string? (10) | UI language at submission (ISO 639-1 code) |
| SubmittedAt | Instant | When submitted |
| UpdatedAt | Instant | Last update |
| ResolvedAt | Instant? | When resolved (approved/rejected/withdrawn) |
| ReviewedByUserId | Guid? | Reviewer ID — **FK only**, no nav |
| TermExpiresAt | LocalDate? | Term expiry (Dec 31 of the current cycle's odd year), set on approval |
| BoardMeetingDate | LocalDate? | Date of Board meeting where decision was made. Always set on finalize: `ApproveAsync`/`RejectAsync` require an explicit `LocalDate`; the finalize form refuses missing or invalid dates. |
| DecisionNote | string? (4000) | Board's collective decision note (only record after vote deletion); set by `Approve`/`Reject` and shown on the member and admin detail pages |
| RenewalReminderSentAt | Instant? | When renewal reminder was last sent |

**Aggregate-local navs:** `Application.BoardVotes`.

### MembershipTierRecord (`governance_membership_tiers`)

One row per member; a member with no row is a Volunteer.

| Property | Type | Purpose |
|---|---|---|
| UserId | Guid | PK — **FK only**, no nav |
| Tier | MembershipTier | The member's current tier, stored as string. A `Volunteer` row records an expired term |
| GrantedAt | Instant | When this tier was written (approval, expiry downgrade, or the copy) |
| ExpiresAt | LocalDate? | The granting application's `TermExpiresAt` |
| GrantedByApplicationId | Guid? | The approved application that granted the tier; null for Volunteer or a copied tier with no matching approval |

**Read source:** tier reads, account merges and the register-of-members export use only `governance_membership_tiers`.

### GovernanceBodyLinks (`governance_body_links`) and GovernanceBodyFile (`governance_body_files`)

One row per body (`GovernanceBody`: Asociados, Colaboradores, Board) holding its Google group prefix, and one
row per Google file (Drive folder, shared drive or file) its members get. Copied once from the body's old
system team, whose id still keys the body's audit entries (`GovernanceBodyLinksService.AuditIds`), by the
retired `governance.body-links-from-teams` handover: start-up runs it where it has not run, and it never
overwrites a stored row.
Setting a body's group to an address something else in Humans already claims (`IGoogleGroupSync.IsClaimedAsync`)
saves with a warning, since Google stops syncing that group until only one thing uses it; another body's address
stays a refusal.
`GovernanceBodyGoogleSource` claims each body's group (`{prefix}@nobodies.team`) and files in Google for the
body's roster (approved tier in term for Asociados and Colaboradores, active Board role for the Board) as raw
user ids; Google hydrates and filters the accounts. A file at permission level None is still claimed, with no
one on it, so old grants are removed. The source never throws: on a failed read the bodies go unclaimed for that
pass and Google leaves them alone. Teams no longer claims or syncs the three old teams. No consent gate sits in front of a body's group or files: no legal document is scoped to these bodies (checked in prod, 2026-11-19), and body documents with their own gate are later work.

| Property | Type | Purpose |
|---|---|---|
| Body | GovernanceBody | PK of the links row, stored as string; FK on each file row |
| GoogleGroupPrefix | string? | Group address before the @; null when the body has no group |
| UpdatedAt | Instant | When the row was last written |
| File: GoogleId, ResourceType, Name, Url, PermissionLevel | | The Google file and the level members get; unique per (Body, GoogleId) |

**Copy rule:** a body is pending only while it has no stored row; applying copies the old team's prefix and
every active non-Group resource row, audited as `GovernanceBodyLinksCopied` against the body's old team id.

**Editing:** Board and Admin (`PolicyNames.BoardOrAdmin`) edit a body's links in the Manage card on its page:
set or clear the group (full address or the part before the @, lowercase letters, numbers and hyphens, not
another body's), add a Drive folder or file by pasting its link at a chosen level (Google's
`ITeamResourceService.LookUpDriveLinkAsync` checks the link and that the service account can reach it), or
remove one. Each change is audited as `GovernanceBodyLinksChanged` against the body's old team id and asks
Google to sync the body. A removed file or a replaced group is no longer claimed, so Google leaves its sharing
as it is, the same as unlinking a resource from a team.

### GovernanceBoardPosition (`governance_board_positions`)

Who holds each Board office (`BoardPosition`: President, VicePresident, Secretary, Treasurer). PK is the office,
`UserId` is unique, so each office has one holder and each person one office; an empty office has no row. An office
shows only while its holder has an active Board seat, and ending the seat drops it. Set on `/Governance/Board`,
audited as `BoardPositionSet` against the holder. GDPR: exported as `BoardPosition`, erased in full, moved on merge.

### BoardVote

Individual Board member's vote on a tier application. **Transient working data** — records are deleted when the application is approved, rejected or withdrawn (GDPR data minimization). Only the collective decision (`Application.DecisionNote`, `BoardMeetingDate`) is retained.

**Table:** `governance_board_votes`

| Property | Type | Purpose |
|----------|------|---------|
| Id | Guid | PK |
| ApplicationId | Guid | FK → Application |
| BoardMemberUserId | Guid | FK → User — **FK only**, no nav |
| Vote | VoteChoice | The vote choice |
| Note | string? (4000) | Optional note explaining the vote |
| VotedAt | Instant | When the vote was first cast |
| UpdatedAt | Instant? | When the vote was last updated |

**Constraint:** Unique `(ApplicationId, BoardMemberUserId)` — one vote per Board member per application. Notes over 4,000 characters are refused before saving, preserving any existing vote; the form shows a localized refusal and enforces the same limit.

### ApplicationStatus

| Value | Int | Description |
|-------|-----|-------------|
| Submitted | 0 | Initial state, awaiting Board vote |
| Approved | 2 | Accepted — tier granted |
| Rejected | 3 | Denied — stays at current tier |
| Withdrawn | 4 | Applicant cancelled |

### VoteChoice

| Value | Int | Description |
|-------|-----|-------------|
| Yay | 0 | In favor |
| Maybe | 1 | Leaning yes but has concerns |
| No | 2 | Against |
| Abstain | 3 | No position |

Stored as string via `HasConversion<string>()`.

### AssemblyVote

A binding vote of the association. Full design in [`features/assembly-votes.md`](features/assembly-votes.md).

**Table:** `governance_assembly_votes`

| Property | Type | Purpose |
|----------|------|---------|
| Id | Guid | PK |
| Title | jsonb culture → text | `GovernanceLocalizedText` |
| OfficialText | jsonb culture → text | Markdown, rendered through the shared sanitizer. Required, except on an agenda election (a RankedChoice item of a General Assembly), whose pages then show no text card |
| OfficialCulture | string (10) | The culture whose text is binding; the rest are translations |
| InfoUrl | string? (2000) | Optional absolute HTTP(S) information link; trimmed on save. Member detail omits unsafe legacy values without changing the stored record. |
| Kind | AssemblyVoteKind | YesNo / RankedChoice, stored as string |
| RequiredMajority | RequiredMajority | Simple / TwoThirds, stored as string |
| IndicativeAudience | IndicativeAudience | None / Colaboradores / AllMembers, stored as string |
| BallotDisclosure | BallotDisclosure | BoardOnly / RosterSeesNames, stored as string |
| Status | AssemblyVoteStatus | Draft / Open / Closed / Cancelled, stored as string |
| AssemblyDate | LocalDate? | The assembly this vote belongs to, for the acta; set from the General Assembly's start (org zone) when the vote is on an agenda |
| GeneralAssemblyId | Guid? | FK to `governance_general_assemblies` (Restrict): the agenda this vote is an item of |
| AgendaOrder | int? | Position on that agenda; unordered items follow, oldest first |
| Seats | int? | How many people a RankedChoice vote elects; null means one. Shown on the ballot. Immutable once Open, except the temporary Admin change below |
| ClosesAt | Instant | Announced closing time; fixed once Open. On an agenda item, the assembly's start plus 7 days: a backstop for a vote the Board never stopped, moved with the assembly while Draft and never shown or mailed |
| OpenedAt / OpenedByUserId | Instant? / Guid? | Who opened it and when — **FK only**, no nav |
| ClosedAt / ClosedByUserId | Instant? / Guid? | Null `ClosedByUserId` on a lapse means the job closed it |
| CancelReason | string? (4000) | Required when Cancelled |
| ResultJson | `jsonb`, CLR `string?` | The result computed once at close; the results page renders this, never a recount |
| CreatedByUserId / CreatedAt / UpdatedAt | Guid / Instant / Instant | |

**Aggregate-local nav:** `AssemblyVote.Options`.

### GeneralAssembly (`governance_general_assemblies`)

A General Assembly meeting. Its agenda items are the `AssemblyVote` rows pointing at it, so nothing is copied when voting starts. The [agenda use cases](features/general-assembly.md) describe meeting preparation; functional rules are below.

| Property | Type | Purpose |
|----------|------|---------|
| Id | Guid | PK |
| StartsAt | Instant | Shown in the org time zone |
| Location | string (500) | Place or meeting link. An absolute http(s) value (`SafeInfoUrl`) renders as the meeting link; anything else as written |
| Intro | jsonb culture → text | `GovernanceLocalizedText`, Markdown: call times, how to join |
| AnnouncedAt | Instant? | Members see the agenda only from this moment |
| CreatedAt / UpdatedAt | Instant | |

No title (the page shows "General Assembly" and the date) and no user ids: the audit log holds who created, edited and announced it.

### AssemblyVoteOption

One authored RankedChoice option: a stable `Key` (the same key in two items of one assembly is the same person, for the chain), the authored `Order`, a per-culture `Label`, an optional `UserId` linking an election candidate to the member they are, and an optional `Url` (string?, 2000), the candidate's own link, absolute http(s) like `InfoUrl`. YesNo votes author no options — Yes / No / Abstain are fixed.

A blank posted key is filled on save, before validation: a linked candidate's is the member id (`N` format), so the same member gets the same key in every election of an assembly; an unlinked one's is a slug of its official-culture label. A key already given is kept. A linked candidate with a blank official-culture label gets the member's name there; the label stays the official record.

The member link and `Url` are display only: the count goes by `Key`, never `UserId`. A candidate's `Url` shows on the Candidates list as a small link, only when `SafeInfoUrl` accepts it. Like the rest of the options it is set on the draft form (a `human-search` picker per row) and locked once the vote opens. Wherever a linked candidate is shown (results outcome, Peek, a Candidates list on the ballot and results pages, listed when any option has a member or a link), the member renders through `<vc:human>` beside the label, which stays the official text. The tap-to-rank cards and the "How this was counted" steps keep plain labels: the cards are buttons a profile link cannot sit inside. Options with no link render exactly as before.

**Table:** `governance_assembly_vote_options` — no unique index on `Key`; duplicate keys within a vote are rejected by `IsDraftValid`, per [`unique-constraints-ids-only`](../../../../memory/architecture/unique-constraints-ids-only.md). `UserId` is a bare nullable Guid with no foreign key: users belong to another section.

### AssemblyVoteRoster

The frozen electorate, written exactly once at open.

**Table:** `governance_assembly_vote_roster_entries`

| Property | Type | Purpose |
|----------|------|---------|
| Id | Guid | PK |
| VoteId | Guid | FK → AssemblyVote |
| UserId | Guid? | **FK only**, no nav. **Nullable**: Art. 17 erasure tombstones it to null, which keeps the counts and the stored result valid |
| Tier | MembershipTier | The tier as of the snapshot |
| IsBoardMember | bool | Board role holder at the snapshot |
| IsOfficial | bool | Only official rows contribute to the official result |
| NotifiedAt / ReminderSentAt | Instant? / Instant? | Stamped so the open email and the T-24h reminder never repeat. Both stamps are conditional on the deadline the message named, so a send that crossed an extension leaves no stamp and is sent again with the deadline now in force; an extension also clears `ReminderSentAt` |

**Constraint:** Unique `(VoteId, UserId)` filtered on `"UserId" IS NOT NULL` — one row per person per vote, while any number of erasure tombstones can coexist.

### AssemblyBallot

One person's standing ballot. Hangs off `RosterId`, **not** `UserId`, so erasure can unlink the voter and leave the ballot as the association's legal record with the counts intact.

**Table:** `governance_assembly_ballots`

| Property | Type | Purpose |
|----------|------|---------|
| Id | Guid | PK |
| VoteId | Guid | FK → AssemblyVote |
| RosterId | Guid | FK → AssemblyVoteRoster — one ballot per roster row (unique) |
| Choice | AssemblyBallotChoice? | Yes / No / Abstain / Ranked, stored as string; null once shredded |
| Ranking | jsonb string[]? | Ordered option keys; set only when `Choice = Ranked`; null once shredded |
| Revision | int | Bumped on every change |
| CastAt | Instant | First cast — preserved across changes |
| UpdatedAt | Instant | Last change |

**Aggregate-local nav:** `AssemblyBallot.History`.

### AssemblyBallotHistory

One row per revision, written in the same unit of work as the ballot it records. Never updated; deleted when the vote closes, since only the standing ballot is counted.

**Table:** `governance_assembly_ballot_history` — unique `(BallotId, Revision)`.

### AssemblyVotePeek

One row per Admin peek at the embargoed tally: `VoteId`, `AdminUserId` (**FK only**), `PeekedAt`. Written in the same unit of work as the read it records, and listed on the results page after close.

**Table:** `governance_assembly_vote_peeks`

### Assembly vote enums

| Enum | Values |
|---|---|
| AssemblyVoteKind | YesNo, RankedChoice |
| AssemblyVoteStatus | Draft, Open, Closed, Cancelled |
| RequiredMajority | Simple, TwoThirds |
| IndicativeAudience | None, Colaboradores, AllMembers |
| BallotDisclosure | BoardOnly, RosterSeesNames |
| AssemblyBallotChoice | Yes, No, Abstain, Ranked |

All stored as strings via `HasConversion<string>()`.

### Assembly vote lifecycle

```
Draft ──open (Admin)──▶ Open ──ClosesAt reached / Stop (Admin)──▶ Closed
  │                      │
  └─delete (Board)       └─cancel (Admin, reason)──▶ Cancelled
```

Closed and Cancelled are terminal — a vote never reopens; to redo one, create a new vote.

### Term lifecycle

Colaborador and Asociado memberships have 2-year synchronized terms expiring Dec 31 of **odd years** (2027, 2029, 2031...). `TermExpiryCalculator.ComputeTermExpiry()` computes the expiry as Dec 31 of the current cycle's odd year: approvals in 2026 or 2027 end 2027-12-31, approvals in 2028 or 2029 end 2029-12-31. Q4 of an odd year is the renewal window (reminders go out 90 days before expiry), so approvals from 1 October of an odd year belong to the next cycle: November 2027 → 2029-12-31.

- On approval: `Application.TermExpiresAt` is set and the member's `governance_membership_tiers` row takes the tier, the term and the application id.
- On expiry without renewal: the body's roster drops the human (computed from the date-filtered active approvals) and Google's next sweep removes the group and Drive access, and Governance's daily `MembershipTierExpiryJob` **downgrades the member's tier** — to another tier the human still holds an active approval for, otherwise to `Volunteer` — writing an `GovernanceAuditActions.TierDowngraded` entry per downgrade.
- The active-approval list, per-person existence check and alternative-tier lookup share one repository predicate: Approved status, with no term end or a term end on/after the supplied day.
- A fallback tier's granting application and expiry come from its latest active approval under the same date rule used to select the tier. A later expired approval cannot supply the fallback metadata; null term expiry remains active, and today's expiry is inclusive.
- Renewal: new Application entity (same tier), goes through normal Board voting.
- Reminder: `TermRenewalReminderJob` sends reminders 90 days before expiry.

## Routing

These controllers serve this section.

| Controller | Routes | Notes |
|------------|--------|-------|
| `GovernanceController` | `GET /Governance` — association home: tier and Board counts (each tile links to its body page), open votes, Board queue (Board only), workgroups slot, membership card with the viewer's Google access, Board person cards, statutes | `GET /Governance/{Asociados,Colaboradores,Board}` — the body's members as person cards (authenticated); its Google group and files for its members, Board and Admin | `POST /Governance/Board/Add`, `POST /Governance/Board/End`, `POST /Governance/Board/Position` — add or end a Board seat, or set a member's office (`SystemRoleManage` on `Board`: UsersAdmin, Admin); the Manage Board card shows only to them. `POST /Governance/{body}/Group`, `POST /Governance/{body}/Files/Add`, `POST /Governance/{body}/Files/{id}/Remove` — edit the body's group and files (`BoardOrAdmin`; anyone else is forbidden) |
| `GovernanceApplicationsController` | `GET /Governance/Applications` — user's own applications | `GET /Governance/Applications/Create`, `POST /Governance/Applications/Create` — submit | `GET /Governance/Applications/Details/{id}`, `POST /Governance/Applications/Withdraw/{id}` | `GET /Governance/Applications/Admin` — admin list (BoardOrAdmin; `?userId=` lists one person's applications in every status, the link Users' admin detail page carries) | `GET /Governance/Applications/Admin/{id}` — admin detail (BoardOrAdmin) |
| `GovernanceBoardVotingController` | `GET /Governance/BoardVoting` — voting dashboard (BoardOrAdmin) | `GET /Governance/BoardVoting/{id}` — voting detail (BoardOrAdmin) | `POST /Governance/BoardVoting/Vote` — cast vote (BoardOnly) | `POST /Governance/BoardVoting/Finalize` — approve/reject (AdminOnly) |
| `GovernanceVotesController` | `GET /Governance/Votes` — every vote, Open first (authenticated) | `GET /Governance/Votes/{id}` — text, stats, and the ballot form for roster members; for an agenda item a button into the voting flow instead | `POST /Governance/Votes/{id}/Ballot` — cast or change; with `Flow` set it answers into the voting flow | `GET /Governance/Assembly/{id}/Vote` (start), `.../Vote/{voteId}` (one item), `.../Vote/Summary` ("Your votes") — the assembly voting flow (authenticated) | `GET /Governance/Votes/{id}/Results` and `.../Results.csv` — the stored result (Closed only). The per-vote page stays until the post-16-Dec-2026 clean-up; links inside the app go to the assembly's results page |
| `GovernanceController` (agenda) | `GET /Governance/Assembly/{id}` — the assembly and its agenda, drafts included, read-only, with the "Vote now" button and per-item markers for a voter, or "See results" once no item is open and one closed (authenticated; 404 for members until announced) | `GET /Governance/Assembly/{id}/Results` — one results page per assembly: what each item decided, a card per item with its totals (closed items only), the acta text and each item's CSV, and who peeked early; nobody's ballot, the viewer's included (authenticated; 404 for members until announced) |
| `GovernanceAssemblyAdminController` | `GET /Governance/Assembly/Admin` — every assembly by start time, soonest first, with when voting opened and how many people voted (BoardOrAdmin) | `GET/POST .../Admin/Create`, `.../Admin/{id}/Edit`, `POST .../Admin/{id}/Delete` — editing, delete only with no items (BoardOrAdmin) | `POST .../Admin/{id}/Announce` — announce and email; `GET .../Admin/{id}/AnnouncePreview`, `POST .../Admin/{id}/AnnounceToMe` — the same email shown to, or mailed to, the signed-in admin only (AdminOnly) | `POST .../Admin/{id}/OpenVoting` (optionally emailing the Board only), `POST .../Admin/{id}/MailVotingOpened`, `POST .../Admin/{id}/StopVoting`: open every draft item in agenda order (announcing the assembly first if it was not), email the whole electorate of the open items, or stop every open item; `GET .../Admin/{id}/VotingOpenedPreview`, `POST .../Admin/{id}/VotingOpenedToMe` — the voting-opened email shown to, or mailed to, the signed-in admin only (AdminOnly) |
| `GovernanceVotesAdminController` | No list page of its own: every vote is an agenda item, managed from its assembly's admin page (`/Governance/Assembly/Admin/{id}/Edit`), which shows each item's ballot counts and its Delete, Peek, Stop, Cancel and Results buttons (Results opens the assembly's results page at that item; the admin list's archive links each assembly's results too). Votes outside a General Assembly are not offered | `GET/POST /Governance/Votes/Admin/Create?assemblyId=`, `.../Admin/{id}/Edit`, `POST .../Admin/{id}/Delete` — drafting (BoardOrAdmin) | `POST .../Admin/{id}/{Stop,Cancel}` and `GET .../Admin/{id}/Peek` — lifecycle (AdminOnly); items open together through the assembly's Open voting | — |

The member dashboard's Applications tile links to `/Governance/Applications` and uses the section's **My Applications** label; the generic Governance navigation label consistently links to `/Governance`.

The Board and Admin application list shows the tier application summary above the queue when no person, tier or status filter is selected. The summary counts non-withdrawn applications across all pages.

The Consent Admin review queue (`GET /Consent/ReviewQueue`, `POST /Consent/ReviewQueue/{id}/Clear`, etc.) belongs to the Consent section's `ConsentReviewQueueController`, not Governance.

`/Governance` renders the `ChromeSlots.GovernanceDashboard` chrome slot (`src/Humans.Base/Interfaces/ISectionChrome.cs`) — other sections contribute tiles by implementing `ISectionChrome` against that slot name; Governance names none of them and renders whatever components register. Workgroups is the first contributor (its "Active workgroups" tile). The alternative considered was a dedicated `ISectionDashboardTiles` seam; the existing chrome-slot mechanism already covered the need, so a new slot name was used instead of a new interface.

## Actors & Roles

| Actor | Capabilities |
|-------|--------------|
| Any authenticated human | View own governance status (tier, active applications), and every body's member list. Submit a Colaborador or Asociado application. See **every** assembly vote, its official text and its live participation stats, and the results of any closed vote — roster or not |
| Roster member (official) | Cast and change a ballot until the vote closes; see their own ballot until it is shredded, and its history until close |
| Roster member (indicative) | The same, with the ballot labelled indicative and excluded from the official result |
| Board | Create, edit and delete General Assemblies and see their agendas before announcement. Draft, edit and delete assembly-vote drafts; see every vote and its stats. **Cannot** see anyone's ballot, and **cannot** open, stop, cancel or peek. View all pending applications and role assignments. Cast individual votes on applications. View Board voting detail. Views role assignments; cannot assign or end them |
| UsersAdmin | Manage role assignments (every role except Admin). View admin profile pages. (Cannot vote, cannot finalize.) |
| Automation (`governance-assembly-vote-lapse`) | Close a lapsed vote and audit it under the job actor; send the T-24h reminder, and the reminder before a General Assembly starts. Nothing else |
| Admin | Announce a General Assembly, and open or stop voting on its whole agenda. Open, stop and cancel an assembly vote, and peek at the embargoed tally (every peek recorded and published on the results page). Reach the Finalize endpoint to approve/reject (AdminOnly policy). The Finalize UI form is rendered only for Admin (`CanFinalize = isAdmin`). Assign and revoke the Admin role. All Board capabilities. Sole finalizer for tier applications |

## Invariants

- **Every General Assembly vote gets a reminder.** Before an assembly starts, every member on the roster of one of its open items who was emailed that voting is open and has not voted on all of them is reminded once (24 hours before the start). No change may drop it, whether directly or as a side effect of how agenda items close.

- **An Asociado application names its criteria.** Submission refuses an Asociado application unless the applicant ticks at least one of the five alternative criteria in the membership policy, and accepts no other value. The applicant picks them; Board voters see what was ticked on the voting page and never pick a criterion themselves (Peter, 2026-12-08, nobodies-collective/Humans#77).

- The member-accessible component gallery localizes the tier-badge description and required-parameter hint in every supported culture. Colaborador and Asociado remain canonical tier names.

- Adding a Board seat resolves an active member, then asks Auth to grant that exact account. Auth's `UserUnavailable` refusal maps to the existing inactive-account result and HTTP 404; it never triggers a body sync.

- The internal `AssemblyVotePresentation` owns the plain-text acta and the closing-time conversion to the org time zone shared with roster emails. Result loading, embargo decisions and audits remain in `AssemblyVoteService`; the internal result reader resolves closer names.

- Assembly-vote administration (including peek) resolves its actor through Users before proceeding. Merged sessions audit the surviving account; missing accounts receive Challenge. Actor lookup cancellation propagates before service calls. Existing mutation tokens, frozen rosters and member ballot eligibility are unchanged.

- The section’s things-to-do contribution forwards caller cancellation through all data reads. Aborted reads propagate instead of being logged or converted into missing prompts.

Approval and rejection share the same ordered eligibility check (application exists, is Submitted, and has at least one Board vote) before either decision mutates it. They also share one committed-decision path: finalize the application and delete votes, clear the voting badges (and the tier cache when a tier was granted), then audit the reviewer and record processing metrics. Both service decision methods require an explicit Board meeting date rather than inferring one from the processing date. Approval alone changes the membership tier and asks Google to sync the tier's body group and files.

- Opt-outable email builders capture the recipient/template culture on `EmailMessage` before restoring their rendering scope; Email renders the shared unsubscribe footer in that culture.

- The shared Asociado contribution prompt names Elsewhere in all supported cultures, including profile editing.

- Application-admin paging computes offsets without integer overflow; extreme pages cannot wrap into earlier applications.

- The admin list bounds motivation previews to 100 UTF-16 units plus an ellipsis without splitting surrogate pairs; stored motivations remain complete.
- The overview's statutes card shows the existing localized content-unavailable message when no translations are returned, rather than an empty tab body.
- Statutes language tabs retain native language names and use the localized canonical Spanish legal marker.

- Application detail reads supply history timestamps and reviewer/actor IDs without display sorting. Application and Board-detail projections omit unused applicant names and photos; application reviewer/history and tally-peek attribution render the IDs through `<vc:human>` as plain text, without separate Users name lookups. Member and Board detail controllers order history newest first; GDPR export keeps its chronological order.
- The application index derives its new-submission flag from the loaded application statuses; it does not re-read a separate pending application.
- Application status follows: Submitted then Approved, Rejected, or Withdrawn. Member-visible history uses the same localized status captions as application details.
- Each Board member gets exactly one vote per application (DB-enforced via unique index on `(ApplicationId, BoardMemberUserId)`).
- Board dashboard rows carry applicant identity, tier, submission time and votes; motivation is projected only for detail. Neither Board page projects an unused application status.
- Board dashboard and detail share one vote projection carrying voter IDs, choices, notes and timestamps in source order. The pages render voter identities through the Human component.
- On approval, the term expiry is set to December 31 of the current cycle's odd year (the approval year if odd, otherwise the following year); from 1 October of an odd year it is the next cycle's, so a renewal approved in the reminder window is not born expired.
- On approval, the human's membership tier is updated and Google is asked to sync the Colaboradores or Asociados body's group and files (`GovernanceBodySync`).
- On finalization (approval or rejection), all individual Board vote records for that application are deleted. Only the collective decision note and Board meeting date survive. Decision notes over 4,000 characters are refused before changing the application, deleting votes, or triggering decision side effects. The form enforces the same limit and shows a localized refusal.
- Decision emails are best-effort after finalization: recipient lookup, address resolution, message preparation and enqueue failures are logged without turning the committed decision into failure or skipping the in-app notice. Caller cancellation still propagates; audit, tier update and the body sync request remain outside this email boundary.
- Admin can assign all roles. UsersAdmin can assign all roles except Admin; Board assigns none (per `SystemRoleRules` in Auth).
- Role assignments track temporal membership with valid-from and optional valid-to dates. See `Auth.md` for the role-assignment entity.
- Volunteer onboarding is never blocked by tier applications — they are separate, parallel paths.
- Member vote lists, details, ballots and results resolve the signed-in account through Users before calling the vote service. Missing accounts receive Challenge; cancelled identity reads stop before service calls. Merged sessions use the surviving ID for ballot audit and notification resolution while frozen-roster eligibility still follows all account IDs, preferring an existing ballot over an unused row.
- **Assembly votes — the roster** is written exactly once, at open, from Governance's own `governance_applications` (active Approved Asociado / Colaborador terms), the active Board role holders via `ISystemRoleService.GetActiveUserIdsInRoleAsync` (official — Board members are de facto Asociados whatever their profile tier says), and the Volunteers team for `AllMembers`. It is **never recomputed**. A person appearing in more than one source gets one row, official if any source is official.
- **Vote list display ordering** belongs to the controllers: members see Open first then latest closing; admins see latest closing first. Member task entries use latest closing first. The service supplies permitted rows without display ordering.
- Member vote reads carry authored option positions without sorting. Ranked ballot forms, result columns and peek columns order by those positions; ballot label lookups are keyed. Counting lists candidates in authored order, which never breaks a tie.
- Draft reads also carry option positions without sorting; the draft form's `FromDraft` mapping orders rows before they can be edited or posted back.
- **A Draft is hidden from the vote pages.** `GetVotesForMemberAsync` omits it and `GetVoteForMemberAsync` answers null for it. Its text reaches members only as an item on an **announced** General Assembly agenda (`GetAgendaAsync` / `GetUpcomingAgendasAsync`), read-only and never with a ballot form; an unannounced agenda answers null to anyone but Board and Admin.
- **The assembly voting flow** steps through the open items whose voter list the viewer is on, in agenda order; circles carry the agenda number. The start address opens the first such item without the viewer's ballot, else "Your votes". After a recorded ballot it opens the next such item without one after this, else the first earlier one, else "Your votes"; skipping follows the same rule. A refused ballot shows the item again with what was entered; a vote closed mid-flow lands on "Your votes" with the not-open message. A viewer on no open item's voter list, nothing open, or an item from another assembly goes back to the agenda page. The flow posts through the one `Ballot` action, and shows only the viewer's own ballot: no tally, turnout or anyone else's choice. An election ballot reads as names, never Yes or No: the ranked names in order (a lone candidate's Yes shows just their name), "Voting against" with every name when nobody is ranked, or Abstain.
- **A started General Assembly stays on `/Governance`** (`GetUpcomingAgendasAsync`) while any of its items is Open, since members vote during the meeting.
- **A closed General Assembly** (started, no item open) leaves the voting card for `GetPastAssembliesAsync`, the exact complement of `GetUpcomingAgendasAsync`, so no assembly shows twice. For two weeks after its last item closed it shows a "Results are in" card below the voting cards, then only a row in "Past General Assemblies", kept for good. An assembly whose items were all cancelled goes straight to the past list. The card's outcomes come from the same stored results as the results page: an election still waiting on, or tied by, an earlier item shows "Tied", not names.
- **The home page shows the same assembly cards** (`AssemblyVotesCardViewComponent` renders `_AssemblyCard` and `_AssemblyResultsCard`) to Asociados, Colaboradores and anyone on an open item's voter list or on a voter list of the closed assembly, for announced assemblies only, and nothing when there is none. Assembly items get no "Cast your vote" row in Things to do; that list keeps a row only for an open vote with no assembly.
- **A ranked draft may be saved with no options** (an election before candidates are known); `OpenAsync` refuses a RankedChoice vote with fewer than two.
- **A General Assembly can be deleted only while no vote points at it** — its items are the votes themselves.
- **Once any item of an assembly has opened, its agenda and start time are fixed:** no vote can be added to or moved onto it, its start time cannot change (open items keep the date they opened under), and it cannot be announced again (the voting-opened email has replaced the announcement). Place, meeting link and introduction stay editable. The edit page shows these controls disabled, with the reason.
- **"Voters" on the admin list** counts distinct people with an official ballot on any item of the assembly, out of the distinct people on any opened item's official roster, with the percentage rounded down; indicative ballots are left out. An erased member's roster row counts on its own.
- **The admin list is in time order, soonest first;** assemblies that started on an earlier day (organization time zone) sit below in a collapsed Archive.
- **Every vote belongs to a General Assembly** (Peter, 2026-12-10: there is no vote without a meeting). The admin pages offer no way to create one outside an assembly; the old standalone path in the service is dead code awaiting removal.
- **Announcing** stamps `AnnouncedAt` once, then emails the chosen audience (the open-time roster rules, nothing persisted) in each person's language. The delivery id hashes assembly, user and the rendered subject and body, so a re-press reaches only those who lack this exact text. One `GeneralAssemblyAnnounced` audit entry per press. Preview and "Send to me" build the same email for the signed-in admin alone: they do not stamp `AnnouncedAt`, carry no delivery id, and so never count as that admin's announcement.
- **Opening voting on an unannounced assembly announces it**, with no separate announcement email: `OpenAgendaAsync` stamps `AnnouncedAt` and writes one `GeneralAssemblyAnnounced` audit entry, so the voting-opened email is the only one sent (for an assembly convened outside Humans). A Board-only opening refuses an unannounced assembly, since members could not find the votes. The voting-opened email has the same Preview and "Send to me": neither opens anything nor carries a delivery id.
- Assembly create/edit/delete and vote-draft create/edit/delete each write an audit entry; the audit log is their history.
- Assembly-vote draft Create/Edit require explicit kind, majority, indicative audience, ballot disclosure and binding-culture choices. Missing fields or binding errors display field errors before mapping or saving; they cannot lower a majority, switch the binding text or delete ranked options through defaults. Explicit zero-valued choices remain valid; rejected forms write no audit entry.
- **A ranked draft is publishable only when every option carries a label in the vote's official culture** — a keyed-but-unlabelled option would open as a blank line on a binding ballot.
- **Only roster rows with `IsOfficial = true`** contribute to the official result. Indicative ballots are tallied separately and never merged.
- **A ballot** can be cast or changed only while `Status = Open` and `now < ClosesAt`, by the roster member it belongs to. One ballot per roster row; changes bump `Revision`, preserve `CastAt`, and append a history row. History rows are deleted at close; a ballot row is never deleted, because it is the record that the member voted.
- **Content** (`Title`, `OfficialText`, options, `Kind`, `RequiredMajority`, audiences, disclosure) is immutable once Open, `ClosesAt` included: voting ends when the Board stops it (Peter, 2026-12-09: "we stop when we stop"). TEMPORARY (December 2026 test GA): an Admin can also change `Seats` on an Open RankedChoice item from the General Assembly admin page (`POST /Governance/Assembly/Admin/{assemblyId}/Items/{voteId}/Seats`, audited as `AssemblyVoteSeatsChanged`). Ballots hold rankings only and seats are read when counting, so ballots already cast count toward the new number. Remove once the seat count is clear on entry.
- **The embargo:** no read path returns per-option counts, rankings, or any ballot content for an Open vote except `Peek`, which writes its audit entry and peek row in the same unit of work as the read. Structurally, only `GetResultsAsync` and `PeekAsync` on `IAssemblyVoteService` can return ballot-derived content, and both return totals only; a third such path is a change to the association's voting guarantees, not a refactor.
- Bounded assembly notice/email titles retain their UTF-16 limits without splitting a Unicode surrogate pair.
- Ranked ballot forms reject binding errors before projecting ranks or casting: the existing localized invalid-ballot message redisplays the submitted choice and leaves the stored ballot, revision and ballot history unchanged, without writing a ballot audit. Redisplay skips missing option keys and refuses non-roster POSTs. Intentional blank ranks remain valid, and Abstain ignores inactive rank fields, including their binding errors.
- **A ballot audit entry** names the actor and the vote, never the choice. The choice lives only in `governance_assembly_ballots` / `governance_assembly_ballot_history`, until close and shred empty them.
- **The result** is computed once, at close, and stored in `ResultJson`; the results page renders the stored result rather than recounting. Closure persists the closed status before it reads the ballots, and `UpsertBallotAsync` re-reads the vote under its row lock, so no ballot is ever told "recorded" and then left out of the tally. Every write to a vote row — close, cancel, draft edit, open, delete — names the state it read and applies under the same lock only while the row is still in it, so a transition that committed first is never undone or repeated by a request that started before it.
- **A vote whose `ClosesAt` has passed is Closed for every purpose**, whether or not the hourly lapse job has run: every service read and write settles the state first, so the job is a backstop rather than the thing that makes closing correct. Such a vote's `ClosedAt` is its announced `ClosesAt`, not the instant the lapse was noticed — the acta prints `ClosedAt`, so a late sweep must not make the record claim the vote ran long. An Admin `Stop` stamps the moment it was stopped.
- **No screen shows an individual ballot after close**, for any role: not the results page (not even the viewer's own, so it is safe on a projector), not an admin page. A member still sees their own ballot, and only their own, on their own screens ("Your votes" and the vote page), before and after close. A Cancelled vote's ballots are retained as an abandoned record with no result, until the shred.
- **Shred** (Peter, 2026-12-20): the Ballots card on the General Assembly admin page (Board and Admin) unlocks 41 days after the assembly's last item closed: members may challenge an assembly decision in court for 40 days (LO 1/2002, Art. 40.3), plus one day to be safe. Pressing it empties `Choice` and `Ranking` on every ballot of the assembly's Closed and Cancelled items and deletes any history left. Rows stay, so participation, the Voters count and "you voted" keep working; the stored result is the only record of the outcome afterwards, so the shred refuses while any Closed item lacks one, and while any item is Open. A member's own pages then say they voted but not what. Audited per item as `AssemblyBallotsShredded`. Never automatic.
- **Closed and Cancelled are terminal.**
- **YesNo verdict:** Simple passes when `Yes > No`, fails when `Yes < No`, and is `Tie` when equal; TwoThirds passes when `Yes >= ceil(2/3 × (Yes + No))`. Abstain is excluded from both bases. With zero ballots cast, Simple is a Tie and TwoThirds Failed.
- **Ranked votes count by ranked pairs**, one seat at a time (`AssemblyVoteCounting`, Governance's own code; never Surveys'). At close the result stores each audience's pair counts and each candidate's for and against only. Only a candidate with strictly more for than against can be elected (statutes Art. 11.2); a seat nobody with that majority is left to take is vacant, not tied. Who is elected is worked out on every read by one pure function, `ElectInChain` → `Elect`, which the results page, acta, Results.csv and Peek all call. Rules and the chain: [Ranked pairs](#ranked-pairs).
- **The chain:** within one General Assembly the RankedChoice items, in agenda order, form a chain: someone elected in an earlier item (same option key) is left out of a later one. A Cancelled earlier item is skipped; an Open or Draft one leaves the later item naming nobody; a tied one splits the later outcome into one branch per joint outcome its tie-break orders produce. A published result must not change, so creating, editing or opening a ranked item before a ranked item of its assembly that is already Open or Closed is refused (`ChainLocked`), and a ranked item opens only with an agenda order no other ranked item of its assembly shares (`ChainOrderUnclear`) and no earlier ranked item of its assembly is still Draft (`ChainWaiting`, naming it; Cancelled ones do not block), so no draft is stranded behind a later open item. Because the chain reads "same key = same person", Open also refuses a ranked item when, across the non-cancelled ranked items of its assembly (or within the item itself, for a standalone vote), one linked member stands under two keys (`CandidateUnderTwoKeys`) or one key is linked to two members (`KeyForTwoCandidates`). A key linked in one item and unlinked in another is allowed.
- **Ties are reported, never resolved.** A YesNo tie prints statutes Art. 10.2 (the President of the Board's casting vote, recorded by the Secretary in the acta) and stops. A ranked count reports tied seats and the people level for them, and vacant seats apart; Art. 10.2 is never printed for an election.
- Results stored by the former instant-runoff count still deserialize and render (rounds and winner); in a chain they leave out only their stored winner.
- An application's history line renders from the application row itself: the submission (`SubmittedAt`, by the applicant), then the resolution once `ResolvedAt` is set (`Status`, by `ReviewedByUserId`, or the applicant for a withdrawal, with `DecisionNote`). There is no history table.

The Board-voting dashboard controller orders member columns by display name with ordinal case-insensitive comparison. The decision service returns the member data without presentation ordering.

### Ranked pairs

`AssemblyVoteCounting` (pure, Governance's own; Surveys is never referenced):

1. Ranking someone is a vote for them, leaving them off a vote against them; an Abstain ballot is neither. An election with one candidate shows Yes, No and Abstain instead of a ranking; the service stores Yes as a ranking of that candidate and No as an empty ranking, so it counts like any other. A ballot puts everyone it ranks above everyone it leaves out; people left out are level with each other. At close, `CountSupport` stores each option's for and against (`CandidateSupport`) and `CountPairs` one `PairCount` per pair of options; that is all a closed ranked vote stores.
2. `Elect(pairs, support, options, seats, excluded)` first removes the excluded keys (elected in an earlier chain item), then everyone without strictly more for than against (statutes Art. 11.2: an office needs a simple majority, and there is no casting vote; level is not enough). If no more people are left than seats, all of them are elected and every seat left over is **vacant**. A vacant seat is not a tie.
3. Per seat: sort the pair wins by margin, then by winning votes; keep them in that order, skipping any that would close a cycle with the ones kept. The person nobody beats in the kept set takes the seat; remove them and repeat.
4. A seat needs a tie-break when more than one person is unbeaten, or when a group of equally strong wins contains a skipped one (another order among them could keep different wins). The count first runs under authored order only to find whether that happens. If it does, with up to 8 candidates (`MaxEveryOrderCandidates`) the whole seat loop is rerun under every order of the candidates as tie-break: someone is elected only if elected under every order, and the seats left over are tied between those elected under some order. Above 8 candidates, the seats from the first one needing a tie-break are tied among everyone left. The system never picks.
5. `Elect` returns its steps (who lacked a majority, each seat's wins in order, kept or skipped, level-in-strength marks, who is unbeaten), how many orders it ran and the vacant seats; the page, CSV and acta render these, never a recount of their own. A seat that needed a tie-break shows its kept and skipped list in ballot order, one of the orders counted, and says so; the seats after it are not listed step by step, and a sentence points to the outcome for them. The page's breakdown lists for and against per candidate first, then who was left out and why, then the pairs and the seat steps.

**The chain.** `ElectInChain` runs the RankedChoice items of one General Assembly in agenda order (Cancelled skipped). Each earlier item's winners are excluded from the later ones (same option key = same person). An earlier item that is Open, Draft or has no stored result makes the later one show its pairs and "waiting for <item>", naming nobody. An earlier tied seat splits the outcome into one branch per distinct joint outcome the tie-break orders produce ("If Ana takes the tied seat in Secretary: …"); above 8 candidates, where the orders are not counted, one branch per choice among the tied. Official and indicative audiences each run their own chain; an earlier item without an indicative result feeds its official winners into the indicative chain. An old instant-runoff earlier item excludes its stored winner only. A ranked vote outside an assembly has no chain. An option may be linked to a member for display; the chain never reads the link, so Open refuses an item whose links contradict the keys across its assembly's ranked items: one member under two keys, or one key linked to two members.

### Assembly agenda presentation

Agenda authoring maps election, motion and bylaw amendment choices onto vote kind and majority rather than storing another type. Election titles use the localized office labels; candidate reuse preserves the same option key across elections. The agenda form hides full-vote settings and preserves their stored values. A new item has no indicative audience and Board-only ballot disclosure. Supporting documents use Markdown links or the information link.

A GitHub PR information link can render its title, sanitized description and up to 100 changed-file diffs inline. `GitHubPullRequestSource` uses the configured GitHub token, caches success for 10 minutes and failure for one minute, and falls back to the link if unavailable. Authors must link only material appropriate for the assembly audience: the token may read private repositories.

Announced assemblies appear on personal and community calendars, with a localized title, intro, agenda link and a two-hour assumed duration. A meeting URL becomes the calendar location link; plain place text stays location text. The UID is `general-assembly-{id}@humans.nobodies.team`. Reading calendar items does not settle votes.

Opening the agenda processes Draft items in agenda order and stops at the first refusal, leaving earlier items open. The electorate of those opened items receives one assembly voting email per resolved person, including after a later item refuses. No items opened means no email. Its delivery ID uses assembly, recipient and rendered text; sends are best effort with no assembly-email retry. Each item writes its own Open audit, and the assembly send audits item and recipient counts. Stopping processes every Open item independently of browser cancellation. Agenda items do not send standalone opening or T-24h reminder emails, and their seven-day backstop is not shown as a voting deadline. Instead, the hourly sweep sends one reminder per person in the 24 hours before the assembly starts, listing the open items they have not voted on and linking the voting flow. Only items whose voting-opened email reached them count (the send stamps `NotifiedAt` on their rows), so a Board-only opening reminds only the Board until everyone is mailed; it stamps `ReminderSentAt` on all their rows of that assembly, so nobody is reminded twice, and audits the count against the assembly.

### Assembly ballot and result presentation

The ballot form is one partial, used by the vote page and the voting flow. It works without JavaScript using Yes/No/Abstain buttons or rank selects; partial rankings are valid and duplicate ranks are refused. With scripts enabled, ranked cards support adding, removing, moving and dragging, synchronized with the selects and restored on page navigation. Changing controls alone never submits a ballot.

Closed results show separate official and indicative counts, the official text and published peeks; no ballot. The acta uses authored option labels in the official culture, the recorded closing time in the organisation's zone and the closer. The CSV renders the same counting output as the page. A cancelled vote retains its reason on the vote page but has no results page. `TwoThirds` applies only to YesNo; a ranked draft with that threshold is refused.

### Assembly design decisions (Peter, 2026-09-10)

1. **Open** is Admin-only for the first votes (live testing); moves to BoardOrAdmin afterwards.
2. **Closed results** are visible to every logged-in member.
3. **`BallotDisclosure`** is no longer read: assembly votes are secret (Peter, 2026-12-10). The enum, its hidden form field and its column stay until the post-16-Dec-2026 clean-up.
4. **T-24h reminder** stays, for General Assembly votes too (Peter, 2026-12-15): their reminder goes 24 hours before the assembly starts.
5. **No shared localized-text type** with Surveys; Governance owns its own.
6. **Statutes** reviewed from `nobodies-collective/legal`; no secrecy rule; the Reglamento de Régimen Interno does not exist yet.
7. **Ties** are reported, never resolved in-system; statutes Art. 10.2 gives the President the casting vote, recorded in the acta.
8. **Visibility:** every member sees every vote and its live stats; only the roster can cast.
9. **Board members are de facto Asociados** and sit on the official roster.


### Assembly design rationale (review recorded 2026-09-10)

Historical rationale from the signed design, not a new legal review. Sources used then: Ley Orgánica 1/2002 reguladora del Derecho de Asociación; the association's statutes, Spanish original at `nobodies-collective/legal/Estatutos/ESTATUTOS NOBODIES.md` (also published at `/Legal` in Humans). The review recorded that the Reglamento de Régimen Interno mentioned by the statutes (Art. 7.7, Art. 11.2) was not present then.

| Question | Answer | Consequence for the design |
|---|---|---|
| Who may vote? | Statutes Art. 22 grant vote to Asociados; Art. 24 says Colaboradores are not members and may not vote; volunteers are not addressed. Board members are elected from the membership (Art. 11) and are de facto Asociados. | Asociados and Board members cast **official** ballots. Colaborador / community ballots are **indicative** and are never counted in the official result. |
| Is remote / electronic voting allowed? | Statutes Art. 8.2: yes, "salvo que la mayoría de los asistentes manifieste expresamente su oposición", provided identity and vote validity are guaranteed. Art. 10.7: advance votes count with session votes. | Voter identity comes from the Humans login; every ballot is tied to a user. Its history is deleted at close and its choice shredded after the challenge window. The Assembly can still reject the system on the day, so the Admin **stop** must exist and be cheap. |
| Majority? | Statutes Art. 10.2: simple majority (more for than against). Art. 10.4: statute changes need at least half the Asociados attending and 2/3 of those present in favour. Art. 10.5 / Art. 33: dissolution and disposal of assets have their own threshold. LO 1/2002 Art. 12.d adds Board remuneration to the qualified list. | Per-vote `RequiredMajority` (Simple / TwoThirds). Abstentions are neither for nor against. The attendance condition in Art. 10.4 is a quorum matter (below), not computed here. |
| Ties? | Statutes Art. 10.2: on a tie between opposing options, and only then, the President of the Board (or whoever chairs the Assembly) may cast a deciding vote. Not applicable to Board elections (Art. 11.2). | The system never breaks a tie. A YesNo tie prints the Art. 10.2 rule; the Secretary records the President's casting vote, if used, in the acta. An election reports its tied seats and never prints Art. 10.2. |
| Quorum? | Statutes Art. 9.1: half plus one of members on first call; any number on second call. Quorum is a property of the **assembly's attendance**, not of the ballot. | Humans reports turnout against the roster; it does **not** decide quorum. The Secretary does, in the acta. |
| What must the minutes contain? | Statutes Art. 8.6: summary of deliberations, text of adopted agreements, **numerical** voting results, attendee list. | The results page and export give the numbers and the adopted text. Names per ballot are not required by the statutes. |
| Secret or nominal? | Neither the law nor the statutes require either; the word "secreto" does not appear in the statutes. Spanish doctrine treats the voting method as a matter for the association's internal rules. Board elections follow a method the Reglamento de Régimen Interno is to define (Art. 11.2), which that review recorded as unwritten. | The choice is policy. Peter chose secret (2026-12-10): totals only on every screen; the ballot rows stay linked to the voter in the database for an emergency look-up until the Board shreds the choices 41 days after the assembly (2026-12-20). |
| Publish who voted what? | Not required. Not forbidden. A member's vote is personal data under GDPR; the association needs a basis (legitimate interest in the integrity of its decisions covers Board/Secretary access; publishing to all members is a further disclosure). | Nobody: after close every member sees the numbers only. No role sees anyone's ballot on a screen. |
| Proxy / delegated vote? | Statutes Art. 10.3: allowed, both parties notify the Board 24h before. | Out of scope for v1. Delegated votes are recorded by the Secretary in the acta, outside Humans. |
| Notice period? | Statutes Art. 8.4: 15 days, by email to all Asociados. | The convocatoria is not this feature. The vote-open email is a ballot notification, not the legal notice. |

## Negative Access Rules

- Regular humans **cannot** view other humans' applications, cast Board votes, or manage role assignments.
- Board **cannot** assign the Admin role.
- Board **cannot** add or end Board seats or set Board offices; only UsersAdmin and Admin can, on `/Governance/Board` (Auth's add-role form no longer offers Board).
- A signed-in human outside a body, who is neither Board nor Admin, **cannot** see that body's Google group or files on `/Governance/{body}` (its member list stays visible).
- UsersAdmin **cannot** assign the Admin role.
- A human with a pending (Submitted) application **cannot** submit another, of any tier, until the first is resolved. Concurrent submissions share a short in-process gate; only one is inserted, and the other returns `AlreadyPending`.
- Non-roster members **cannot** cast or change a ballot.
- No one, Board and Admin included, **can** see another person's ballot on any screen, before or after close.
- The voting flow, the assembly card and "Your votes" **cannot** show anyone's ballot but the viewer's own, nor any tally or turnout.
- The assembly results page and the "Results are in" card **cannot** show anyone's ballot, the viewer's included, nor any total of an item that is not closed.
- Board **cannot** open, stop, cancel or peek an assembly vote — all AdminOnly.
- Board **cannot** announce a General Assembly — AdminOnly. Members **cannot** read an agenda before it is announced (404).
- Nothing **can** bypass the embargo: no export, no Backdoor endpoint, and no Debug page returns ballot content for an Open vote.
- Indicative ballots **cannot** appear in the official tally, the acta block, or the verdict.
- Nothing **can** reopen a Closed or Cancelled vote.
- The lapse job **cannot** touch a repository directly — it calls `IAssemblyVoteService` like every other job in this section.

## Triggers

- The member's tier-application GDPR export includes saved update and renewal-reminder timestamps as UTC ISO-8601 text; an unsent reminder stays null. Existing application and history fields remain present, and other applicants' records are excluded.

- When an application is submitted: the voting-badge cache is cleared so every Board member's unvoted count updates. `GovernanceNotificationSources.ApplicationSubmitted` is retired — no new rows emit it (historical rows only).
- When an application is approved: the human's `governance_membership_tiers` row is written atomically with the decision (`ApplicationRepository.FinalizeAsync`), Google is asked to sync the Colaboradores or Asociados body's group and files (`GovernanceBodySync`), an audit-log entry is written (`GovernanceAuditActions.TierApplicationApproved`), an approval email is sent (`GovernanceEmails.ApplicationApproved` via `IEmailService.SendAsync`), and an in-app notification is dispatched (`GovernanceNotificationSources.ApplicationApproved`). Email + notification are best-effort.
- When an application is withdrawn: an audit-log entry is written (`GovernanceAuditActions.TierApplicationWithdrawn`), actor the applicant.
- When an application is rejected: an audit-log entry is written (`GovernanceAuditActions.TierApplicationRejected`), a rejection email is sent (`GovernanceEmails.ApplicationRejected` via `IEmailService.SendAsync`), and an in-app notification is dispatched (`GovernanceNotificationSources.ApplicationRejected`). Email + notification are best-effort.
- Approval and rejection emails and in-app notices use the applicant’s supported saved language in all supported cultures, with English fallback for missing/unsupported languages or failed profile lookup. The language read for the decision email is reused even if email preparation or delivery fails.
- When an application is approved or rejected: all Board vote records for that application are deleted (atomic inside `IApplicationRepository.FinalizeAsync`).
- Board vote and finalization forms require an explicit valid choice. Missing or malformed vote/approval values return HTTP 400 with a Warning before any vote, decision, audit or notification is written. Explicit `Yay`/zero and rejection/false remain valid; BoardOnly and AdminOnly gates are unchanged.
- Renewal emails and in-app notices use the applicant’s supported preferred language, with English fallback for blank, malformed or unsupported preferences. Both format the expiry date through the shared display formatter inside the recipient’s culture scope, which is restored afterward.
- Decision, term-renewal and assembly-vote email paths skip missing or tombstoned recipients even if an address remains readable. Skipped renewal and assembly emails leave delivery stamps unchanged. Retained applications, rosters and ballots remain intact; merged IDs that resolve to a live survivor still reach that survivor under the existing recipient rules.
- Only the latest approved application (by submission time) per human and tier can receive a renewal reminder. Selection precedes the expiry-window and sent-stamp filters: an older term never reappears after renewal or after the latest reminder was sent. Other tiers and humans remain independent.
- Governance mail skips null, empty and whitespace-only notification addresses. Renewal reminders log the skip at Warning and remain unstamped for retry; assembly opening/reminder stamps likewise remain unset until an address is available.
- A renewal reminder email + in-app notification is dispatched 90 days before term expiry (`TermRenewalReminderJob`, `GovernanceNotificationSources.TermRenewalReminder`). The job is `Humans.Governance/Jobs/TermRenewalReminderJob.cs`; it reads and stamps Applications only through `IGovernanceManagement`. Reads retain shutdown cancellation, and the job checks it before starting each recipient. Once enqueue begins, that recipient's email, sent stamp and best-effort notice finish without the shutdown token. Email preparation, enqueue and sent-stamp failures are collected while the remaining eligible recipients are attempted unless shutdown stops the loop; those genuine failures still fail the run, which shows red on `/Cron`. Successfully stamped reminders stay excluded on the next run. Each application’s ID is the reminder’s stable Email delivery ID, so a retry after a failed stamp reuses the persisted outbox row. The in-app notice remains best-effort after the email and stamp succeed, and targets the same resolved live applicant ID as the email. Cancellation that interrupts a read or stops the next recipient propagates with a Warning without an exception and records neither success nor failure.
- On term expiry without renewal: the body's roster drops the human at once (it reads the date-filtered active approvals, so it never waits on the tier write); Google's hourly group sweep and nightly Drive run remove the access. `MembershipTierExpiryJob` (`Humans.Governance/Jobs/`, `ISectionJobs` cron `5 0 * * *`, UTC) runs Asociado then Colaborador directly through the existing internal `MembershipTierService.ExpireAsync`, which **rewrites the member's tier row** — to another still-active tier the human holds, otherwise to `Volunteer` — and returns the downgrades. `MembershipTierService` loads the audit display name before changing each tier, then commits the tier before attempting its independently persisted, best-effort `GovernanceAuditActions.TierDowngraded` audit (entity `Profile`, actor `MembershipTierExpiryJob`, unchanged wording). A later lookup failure leaves that member eligible for retry without losing audits for earlier committed downgrades. The job checks shutdown before each tier; requested cancellation propagates with a Warning without an exception and no success/failure metric, while committed tier writes and their audit entries remain intact.
- **Membership tier GDPR:** `MembershipTierService` exports the `MembershipTier` slice (tier, granted, term end, granting application; null when no row exists). Art. 17 retains it — the register of members (LO 1/2002 Art. 14; GDPR Art. 17(3)(b)) — and it holds no free text. Account merge: the survivor's tier wins, otherwise the source's recorded tier moves with its granting application and term dates. An explicit Volunteer row remains authoritative. Tier merging runs before application reassignment; the source row is removed and retries preserve the result.
- `TermExpiryCalculator` owns term-card state and the inclusive 90-day renewal threshold shared with `TermRenewalReminderJob`. The card uses the latest non-null approved expiry for the current tier; expiry today is still active, and an expiry 90 days away is already in the reminder window. Any Submitted application supplies the pending flag independently of expiry, including an older pending application retained when accounts merge.
- Expired and expiring term cards keep their expiry warning while an application is pending, but show the pending message instead of a renewal link that application creation would refuse.
- Term-card expiry uses a direct maximum.
- The Board voting grid links row content to the application detail. Applicant profile links retain their own destination, including modified clicks that open another tab without navigating the grid.
- After an application is submitted, withdrawn, approved, rejected or moved by a merge, `ApplicationDecisionService` clears the voting-badge cache because every unvoted count may change. A Board-vote upsert evicts only that voter's count.
- When an account merge accepts, `AccountMergeService.AcceptAsync` fans out to all `IUserMerge` implementations; `ApplicationDecisionService.ReassignAsync` re-FKs `Application.UserId` (the applicant) from source to target. `BoardVote.BoardMemberUserId` is not re-FK'd — votes are transient, deleted on finalization.
- Assembly opening, reminder and cancellation emails use the recipient's supported saved language, falling back to English for blank, invalid or unsupported preferences. Titles still fall back to the vote's official culture when that language has no translation.
- Application decision and assembly emails use the already-resolved `UserInfo.Email` alongside the same snapshot’s name and preferred language. They do not resolve recipients again through an email-only lookup.
- **Assembly vote opened:** the roster is snapshotted; each roster member is emailed in their preferred language (`GovernanceEmails.AssemblyVoteOpened`, `MessageCategory.System`, per-recipient try/catch; never for an agenda item, whose electorate gets one `GeneralAssemblyVotingOpened` per assembly instead) and stamped `NotifiedAt`; one in-app notification goes out via `INotificationEmitter.SendAsync` with `sourceKey` = the vote id; audit `AssemblyVoteOpened` carries the official and indicative roster counts. The complete official title is passed to Notifications, which owns storage previews and retains overlong legacy titles in the notice body; email subjects keep their separate bound.
- The hourly assembly sweep collects per-recipient opening-email retry and T-24h reminder eligibility-read, preparation, enqueue and stamp failures. A failed per-recipient vote-state or ballot read leaves that recipient unstamped and does not block the remaining electorate. Recipient-discovery failures are isolated per vote so other votes still receive delivery attempts. A failed reminder discovery stage does not prevent lapse closure or interrupted-close recovery; opening-email retry discovery likewise cannot skip recovery or delivery for later votes. The sweep audits successful sends, then fails for retry when delivery preparation or delivery failed. Transition and tally failures still propagate directly. Successfully stamped rows stay excluded and stable delivery IDs reuse the outbox entry. Initial opening notices remain best effort after their committed transition; requested cancellation propagates.
- **Ballot cast or changed:** a history row is appended and audit `AssemblyBallotCast` / `AssemblyBallotChanged` is written naming the voter and the vote but **not** the choice. The audit entity is the **vote**, never the ballot row: an audit entry keeps its actor for good, so naming the ballot id would leave a permanent join from an erased person to their recorded choice. After recording, only the voter’s `AssemblyVoteOpened` notification for this vote is resolved; other voters and open votes are untouched, and a resolve failure is logged without failing the saved ballot.
- **Stop / Cancel:** audited with before/after values or the required reason. Cancellation audit entries preserve the complete accepted reason, including a 4000-character reason plus the vote-id prefix. Cancel emails the roster (`GovernanceEmails.AssemblyVoteCancelled`) and computes no result.
- **Close (any path):** stamps `ClosedAt`, computes and stores the result once, deletes the vote's ballot history, resolves the open-vote notification via `INotificationAutoResolve.ResolveBySourceKeyAsync`, and audits `AssemblyVoteClosed` / `AssemblyVoteStopped` — under the job actor (the `jobName` overload of `IAuditLogService.LogAsync`) when the hourly `governance-assembly-vote-lapse` job did it. Any earlier request that observes the deadline passed closes inline before serving.
- **Peek:** an `governance_assembly_vote_peeks` row plus audit `AssemblyVotePeeked`, in the same unit of work as the read.
- **T-24h reminder:** an agenda item's `ClosesAt` is only a backstop, so its reminder is the one sent 24 hours before its assembly starts (`GovernanceEmails.GeneralAssemblyVoteReminder`, one per person per assembly). Any other vote gets one email to roster members with no ballot (`GovernanceEmails.AssemblyVoteReminder`), stamped on the roster row (`ReminderSentAt`) so it never repeats for one deadline, and only while the vote still closes at the time the email named. An accepted extension clears the stamps written up to that moment and the roster is reminded again when the new deadline comes into range; a stamp written after it belongs to the new deadline and is kept. Sent by the same hourly job as the lapse sweep (`ISectionJobs`, cron `0 * * * *`).
- **GDPR export:** `IUserDataContributor` contributes the member's roster rows, standing ballots (choice null once shredded) and history (none after close) under the export key it declares as `AssemblyVoteService.AssemblyVotes`. A second slice, `AssemblyVoteService.AssemblyVoteActions`, carries the other side of the feature: the votes the person drafted, opened or closed, and the live tallies they peeked at — an officer who runs a vote without being on its roster has no rows in the first slice at all. A third slice, `AssemblyVoteService.AssemblyVoteCandidacies`, lists every option linked to the member (or an account merged into theirs): vote title, label, the candidate's link and status.
- **Art. 17 erasure:** the roster row's `UserId` is set to null (a tombstone that keeps counts and the stored result valid); ballot and history rows are retained unlinked, because the vote is a legal record of the association (GDPR Art. 17(3)(b) / (e)). Declared as partial retention in the section's `ErasureDeclaration`. A candidate option linked to the member has its `UserId` and `Url` cleared; its label stays, as the record of who stood (also declared as partial retention).
- Assembly opening and closing-reminder emails use stable delivery IDs derived from the email kind, smallest roster-row ID for the resolved human, and announced deadline. Retrying an unstamped handoff reuses its persisted Email outbox row; a new deadline gets a new delivery identity, so extension can re-arm reminders.
- **Account merge (`IUserMerge`):** roster rows and ballots are left alone, a human enrolled or voting twice is a defect in the vote, and collapsing the rows would erase the record of it. `AssemblyVoteService.ReassignAsync` audits each vote the merged-away account was rostered on and moves only the vote actor columns (`CreatedByUserId`, `OpenedByUserId`, `ClosedByUserId`, `AssemblyVotePeek.AdminUserId`). Member-facing reads walk the chain instead of the record being rewritten: `AssemblyVoteService.EffectiveRosterAsync` resolves a viewer to their own roster row or one on an account merged into theirs, preferring in id order whichever candidate row already holds a ballot so a second one cannot be cast, and `AssemblyVoteService`'s roster slice runs over the resolved record's `UserInfo.AllUserIds`. Its actor slice is the mirror image and reads the survivor's id alone — `ReassignAsync` already moved those columns, so a merged-away id owns none and asking with the raw id would return an empty slice. Following a merge forward is Users' business, and the user read now does it: a roster row left on a tombstone resolves to the surviving human, so the opening and reminder emails reach them. Two roster rows for one human mail once and stamp both, and both the opening retry and the reminder decide per human over every row they hold: a human with one voted or already-sent row is not mailed through their blank one.
- Tier-application submission validates its fields in the service (`ValidateSubmission`, run first by `SubmitAsync`): only Colaborador/Asociado, motivation 50–2000 characters, additional information at most 1000, contribution and role understanding at most 2000. Asociado still requires both extra fields. Refusals return field error keys before any write; `/Governance/Applications/Create` localizes them through the shared application resource vocabulary. The create model has no implicit or explicit required-string validation that bypasses those messages. The Governance page links to this form.

## Cross-Section Dependencies

- **Audit actions:** declared on `GovernanceAuditActions` (`src/Sections/Humans.Governance/GovernanceAuditActions.cs`), one `AuditActionDefinition` each, written through `IAuditLogService`: `TierApplicationApproved`, `TierApplicationRejected`, `TierApplicationWithdrawn`, `TierDowngraded`, `TierTermExpiryCorrected` (kept so past entries stay readable; nothing writes it now), `AssemblyVoteOpened`, `AssemblyVoteStopped`, `AssemblyVoteExtended` (kept so past entries stay readable; nothing writes it now), `AssemblyVoteCancelled`, `AssemblyVoteClosed`, `AssemblyVotePeeked`, `AssemblyBallotCast`, `AssemblyBallotChanged`, `AssemblyBallotsViewed` (no longer written; kept for old rows), `AssemblyVoteRosterMerged`, `AssemblyVoteRemindersSent`, `AssemblyBallotsShredded`, `GeneralAssemblyVotingOpened`, `GovernanceBodyLinksCopied`, `GovernanceBodyLinksChanged`, `BoardPositionSet`.
- **Notifications:** `INotificationEmitter` (and `INotificationAutoResolve` where a source resolves). Its sources are declared in `GovernanceNotificationSources` (`src/Sections/Humans.Governance/GovernanceNotificationSources.cs`), one `NotificationSourceDefinition` each: `ApplicationApproved` (informational, to the applicant: board approves application); `ApplicationRejected` (informational, to the applicant: board rejects application); `TermRenewalReminder` (actionable, to the user: 90 days before term expiry); `AssemblyVoteOpened` (actionable, to the assembly roster: an assembly vote opens); `ApplicationSubmitted` (actionable, to board role: retired, purged nightly).
- **Users:** `IUserService` — single-user tier reads and exports resolve the merge chain through `UserInfo.Id`. Users renders the tier on its popover, profile card, admin detail and duplicate-account queue through `IGovernanceService`, while the Governance page links to `/Governance/Applications/Create`. `GovernanceIndexService` counts the sidebar tiers itself from `IUserService.GetAllUserInfosAsync`. Account merge: `ApplicationDecisionService` implements `IUserMerge`; `AccountMergeService` (Users section) fans out to all `IUserMerge` implementations, which triggers `ApplicationDecisionService.ReassignAsync` → `IApplicationRepository.ReassignApplicationsToUserAsync` to re-FK `Application.UserId` from source to target. `BoardVote.BoardMemberUserId` is not re-FK'd (votes are transient, deleted on finalization).
- **Teams:** `ITeamService` reads only (see Assembly votes below). The retired `governance.body-links-from-teams` handover reads `teams` and Google's `google_resources` in its own statements. Teams makes no Governance write.
- **Google:** `GovernanceBodyGoogleSource` implements `IGoogleGroupMembershipSource` and `IGoogleDriveAccessSource` for the bodies' groups and files; `GovernanceBodySync` calls `IGoogleGroupSync.RequestSyncAsync` and `IGoogleSyncWrite.RequestSyncAsync` after a tier approval, a Board seat added or ended on Governance, or an edit of a body's group or files; `ITeamResourceService` checks a pasted Drive link (`LookUpDriveLinkAsync`). Other changes (term lapses, Board role changes made elsewhere, suspensions) wait for the hourly group sweep and the nightly Drive run.
- **Tier readers:** Tickets (who-hasn't-bought tier filter), Surveys (Asociado eligibility) and Agent (user snapshot) read the tier through `IGovernanceService`. Pages that only show a member's standing (the Shell's dashboard heading, Users' popover, human summary, profile card and admin detail, Consent's review queue and detail, the Workgroups roster) render the `UserPartSlots.NameBadge` slot, which Governance fills with `MembershipTierBadgeViewComponent`: Board for a Board role holder, else the tier, and nothing for a plain Volunteer.
- **Onboarding:** Tier applications are a separate, optional path — never block Volunteer onboarding.
- **Consent:** `ILegalDocumentService` — `GovernanceIndexService` renders the statutes on `/Governance`. The pending-consents alert, the consents to-do entry and the consent gauges belong to Consent. Consent checks are reviewed alongside (but independently of) tier applications.
- **Users/Identity:** `IUserService.GetUserInfosAsync` — applicant email and Board-member names, stitched into DTOs; applicant, reviewer and history-author names ride as user ids and render through `Human`.
- **Auth:** `ISystemRoleService.GetActiveUserIdsInRoleAsync` — used by `ApplicationDecisionService.GetBoardVotingDashboardAsync` (behind `ApplicationDecisionService`) to enumerate Board member IDs for vote grid headers, by `GovernanceIndexService` for the Governance page's Board list and count, and by `AssemblyVoteService` (behind `AssemblyVoteService`) to put the active Board role holders on the official roster.
- **Email:** Governance owns its templates — `GovernanceEmails` (internal) builds each `EmailMessage` from Governance's own `Governance_Email_*` keys in `GovernanceResource`, rendered in the recipient's culture via `CultureScope`; `GovernanceEmailPreviews` (`IEmailPreviewContributor`, registered in `Section.Register`) lists them at `/Email/EmailPreview`. Email supplies transport only — `IEmailService.SendAsync` (`memory/architecture/email-templates-live-in-sender.md`, peterdrier/Humans#1651).
- **Assembly votes** additionally use: `IUserService` (names, preferred language, active state and canonical notification address from the same snapshot); `ITeamService` for Volunteers-team membership when `IndicativeAudience = AllMembers`; `IEmailService.SendAsync` with the `GovernanceEmails` messages (`AssemblyVoteOpened` and `AssemblyVoteReminder`, neither for an agenda item; `GeneralAssemblyVotingOpened`, once per member for an assembly's items opened together; `AssemblyVoteCancelled`); `INotificationEmitter` + `INotificationAutoResolve` with `GovernanceNotificationSources.AssemblyVoteOpened`; `IAuditLogService`; `IGoogleTranslationService` for the draft-only translate-blanks assist; and `IUserDataContributor` / `ErasureDeclaration` for GDPR. **Nothing new on `Humans.Governance.Contracts`** — no other section reads votes, and the roster is derived from Governance's own data.
- **Calendar:** `GeneralAssemblyCalendarContributor` implements Calendar's `ICalendarFeedContributor` (registered in `Section.Register`, as Workgroups does): every announced General Assembly on each member's personal feed and on the community calendar, from `IAssemblyVoteService.GetAssembliesAsync`. See [Assembly agenda presentation](#assembly-agenda-presentation).
- **GitHub (outbound):** `GitHubPullRequestSource` reads the pull request an agenda item's information link names (`https://github.com/{owner}/{repo}/pull/{n}`: title, description and up to 100 changed files with their patches) through Octokit, authenticated with the `GitHubSettings` token the legal-repo reads use. Read-only. Cached in its own `TrackedCache` (`Governance.GitHubPullRequests`): 10 minutes after a read, 1 minute after a failure, so a page load inside that window never calls GitHub. A refusal, timeout or unreachable GitHub is logged and the item shows only its link. The agenda shows a changed file's diff only in the reader's language, by the legal repo's naming (`name.md` the Spanish original, `name-en.md` its translation): a translation into another language, or an original whose translation into the reader's language is in the same pull request, is listed by name only.

## Architecture

`AssemblyVoteService` owns draft read/create/update/delete, blank-only translation filling, validation and option construction. `AssemblyVoteService` forwards the existing authoring methods and reuses the same text bounds and safe-URL policy. Draft-state/revision guards, official-culture rules, ranked-option validation and cancellation remain unchanged.

`ApplicationDecisionService` owns member application history/detail, filtered admin lists/detail, pending snapshots, Board dashboard/detail and summary counts, including shared history/vote projections. Admin application statistics are calculated there from the repository's materialized non-withdrawn applications: total, approval/rejection counts and tier application counts count applications rather than distinct people. The repository returns entities rather than the statistics DTO. `ApplicationDecisionService` retains application reads, voting-badge cache clearing, decisions, approval-time tier grants, reminder workflows, GDPR and expiry repair. Ownership checks, filter/paging behavior, applicant fallbacks, vote/history ordering and cancellation are unchanged.

**Owning services:** `ApplicationDecisionService`, `MembershipTierService`, `AssemblyVoteService`, `GovernanceBodyLinksService`, `GovernanceBoardSeats`, `GovernanceBodySync`, `GovernanceBodyGoogleSource`
**Owned tables:** `governance_applications`, `governance_board_votes`, `governance_assembly_votes`, `governance_assembly_vote_options`, `governance_assembly_vote_roster_entries`, `governance_assembly_ballots`, `governance_assembly_ballot_history`, `governance_assembly_vote_peeks`, `governance_membership_tiers`, `governance_body_links`, `governance_body_files`, `governance_board_positions`
**Public surface:** the cross-section surface — `IGovernanceService` and `MembershipTier` — lives in `Contracts/` within `Humans.Governance` (namespace `Humans.Governance.Contracts`). `ApplicationStatus` is internal to Governance’s domain; its persisted member names and numeric values stay fixed. Everything else is `internal`.

### Public contract

| Public interface | Notes |
|---|---|
| `IGovernanceService` | Read contract: the active-tier lookups and the tier reads `GetMembershipTierAsync` / `GetMembershipTiersAsync`. DTOs only. Tier applications are never read outside Governance: their reads sit on the internal `IGovernanceManagement`. |
| `INotificationMeterContributor` | Governance contributes outstanding roster ballots, renewals in the 90-day window and unvoted applications for Board members. The meter read never settles a vote or exposes a choice. |

`AssemblyVoteService` owns the opening-time electorate snapshot: active approved terms from Governance, Board roles from Auth, the indicative Volunteers audience from Teams, and active-account filtering through Users. Official precedence, deduplication, tier attribution, clock reads and cancellation are unchanged. The builder performs no writes; `AssemblyVoteService.OpenAsync` retains both deadline checks, the atomic draft-to-open roster save, and post-save audit and notices.

`AssemblyVoteService` owns roster/ballot snapshot assembly, official and indicative tally projections, published peek rows and closer-name lookup. It reuses the repository, Users contract and clock without a DI registration. The facade retains embargo decisions, peek audits, close/repair ordering, result serialization and storage; counting algorithms remain in `AssemblyVoteCounting`. Read order, attribution, timestamps and cancellation are unchanged, and no ballot-derived contract entry point is added.

`AssemblyVoteService` owns roster delivery, merged-recipient grouping, stable delivery IDs, deadline-conditional stamps, retry/reminder delivery audits and the shared post-transition error boundary. Opening inbox alerts resolve stored roster IDs to live recipients and deduplicate aliases without changing the frozen electorate or requiring an email address; failed identity lookups retain stored IDs. `AssemblyVoteService` retains result publication and sweep ordering; internal owners handle participation, administration and settlement. Recipient preparation retains cancellation and eligibility re-reads. Started emails and their deadline-conditional markers finish independently of shutdown. Interrupted batches audit completed deliveries, and the sweep preserves earlier delivery failures across later faults or shutdown.

`ApplicationDecisionService` owns approval/rejection recipient lookup, culture selection, email and in-app delivery. Decision eligibility, persistence, tier changes, body synchronization and audits remain in `ApplicationDecisionService`, in their existing order. Notice delivery carries the live recipient ID from the same lookup as the saved language; merged aliases cannot strand new inbox rows on archived accounts. A resolved identity and culture remain available to the inbox attempt if email preparation or delivery fails.

The existing `MembershipTierService` implements `IGovernanceService` directly: membership-tier reads and active-approved-term lookups no longer pass through `ApplicationDecisionService`. It remains the section's `IUserDataContributor` / `IUserMerge` for `governance_membership_tiers` and the only caller of `IMembershipTierRepository`; its public read alias resolves the same scoped instance. `MembershipTierExpiryJob` calls its existing `ExpireAsync` directly. `ApplicationDecisionService` implements internal `IGovernanceManagement` for application reads, renewal reminders and admin counts; that contract no longer inherits the tier-read face. Approve, reject, withdraw and board voting stay on the concrete decision service, injected by the section's own controllers. Read order, UTC dates, cancellation, atomic approval-time tier grants and expiry audit order are unchanged.

- **Architecture tests:** this section has no architecture test project of its own; the solution-wide rules in `tests/Humans.Web.Tests/Architecture/` cover it, including `ApplicationServicesTakeNoMemoryCacheRule`; nothing in Governance takes `IMemoryCache`.
- `ApplicationDecisionService` lives in `Humans.Governance/Services/` and depends only on Application-layer abstractions. No `HumansDbContext`. Two `TrackedCache` decorators wrap the section's read interfaces: `CachingGovernanceService` (over `IGovernanceService`) holds each looked-up member's tier, loaded on first read through the inner (which follows merges), so repeat tier pill and popover renders never query; `CachingGovernanceManagement` (over `IGovernanceManagement`) holds each Board member's unvoted-application count, loaded on first read. The full tier list and term reads (`GetActiveApprovedTierUserIdsAsync`, `HasActiveApprovedTierAsync`) are not cached.
- `IApplicationRepository` (impl `src/Sections/Humans.Governance/Data/ApplicationRepository.cs`) is the only non-test file that touches `DbContext.Applications` / `BoardVotes`. Aggregate loads include `Application` + `BoardVote`.
- `FinalizeAsync(app, ct, tierGrant)` is the atomic approve/reject commit: application update, board-vote deletion and (on approval) tier insertion/update share one `SaveChangesAsync`. A failed tier write preserves the submitted application and its votes. Audit, body sync and decision notices follow the successful commit.
- Application writes update only the root; existing history and Board votes are not rewritten. Finalization still deletes the application's votes in that save.
- **Decorator decision.** Only the two hot reads are cached: the tier pill (every profile render) and the voting pill (every page for Board members). Applications themselves are not: a handful of Board-driven writes per week and a few admin reads per day.
- **Cross-domain navs stripped:** `Application.User`, `Application.ReviewedByUser`, `ApplicationStateHistory.ChangedByUser`, `BoardVote.BoardMemberUser`. Applicant email and Board-member names resolve via `IUserService` and are stitched into DTOs (`ApplicationAdminDetailDto`, `ApplicationAdminRowDto`, `BoardVotingDashboardData`); applicant, reviewer and history-author names ride as user ids (`ApplicationUserDetailDto`, `ApplicationStateHistoryDto`) and render through `Human`.
- `AssemblyVoteService` and its internal helpers use `IAssemblyVoteRepository`, the only non-test code that touches the `governance_assembly_*` tables. The counting itself is `AssemblyVoteCounting`, a pure static with no clock and no repository, so the verdict logic is testable in isolation and the stored `ResultJson` is reproducible from ballots alone. `AssemblyVoteLapseJob` calls the service, never the repository. No caching decorator: one vote at a time, ~120 voters.
- **Write-side invalidation** is in the writing services, after the write, even when it fails. `ApplicationDecisionService` clears the voting-badge cache on submit, withdraw, approve, reject and merge, evicts one voter's count on a Board vote, and clears the tier cache when an approval grants a tier (the grant stays in the approval's single save). `MembershipTierService` clears the tier cache after each expiry downgrade and after a merge moves a tier.

### Touch-and-clean guidance

- Nothing outside this section reads the governance-owned tables. `OnboardingService` goes through `IGovernanceService`; Notifications reads nothing from Governance and gets the voting meter through `GovernanceNotificationMeters`.
- The board-voting methods have no delegating wrapper; callers reach them directly. `GetBoardVotingDashboardAsync`, `GetBoardVotingDetailAsync` and `CastBoardVoteAsync` are internal, consumed only by the section's own `GovernanceBoardVotingController` at `/Governance/BoardVoting`. `GetUnvotedApplicationCountAsync` sits on the internal `IGovernanceManagement` (this section's own nav pill, Governance index, and `GovernanceNotificationMeters`). `CastBoardVoteAsync` returns `ApplicationDecisionResult` (not `OnboardingResult`); error keys `NotFound` and `NotSubmitted` are still returned by the service. The controller switch handles `NotFound` and `NoteTooLong` explicitly and maps all other error keys (including `NotSubmitted`) to the same "not votable" message via the default arm.

## Issue queue

`Section` also declares this queue’s Area-label resource key and page-path aliases; Issues discovers both with the queue.

Governance owns the `Governance` issue queue: it implements `IIssueQueueOwner` (Issues' `Contracts/`
folder) on its `Section` entry point, declaring the queue key and the roles that handle
issues filed against it — `Board`, plus `Admin`, which handles every queue. Issues
discovers the declaration through DI and holds no list of sections; dropping the seam
sends this section's stored issues to the Admin-only queue.

Governance resource keys use `Governance_` in all supported cultures; reflective `Enum_` keys retain their shared naming shape. Assembly vote status, kind, choice, majority and tally-method lookups build the same section-prefixed keys.

`AssemblyVoteService` owns both assembly-vote GDPR slices. Voting records follow every merged account ID, while officer and peek records use the survivor ID because merge reassigns actor columns.

`AssemblyVoteService` owns deadline closure, interrupted-close recovery, notification cleanup, closure audit and final result storage. `AssemblyVoteService` retains its existing settlement/close entry points and supplies the existing effects handler, result reader and shared JSON options. Conditional transitions, replay claims/grace period, actor attribution, tally serialization, cancellation and side-effect order are unchanged.

`AssemblyVoteService` owns open, stop and cancel transitions. It reuses the existing roster builder, settlement path and transition effects. Both opening deadline checks, frozen roster persistence, settle-before-admin-action ordering, conditional state/revision writes, cancellation reason bounds and post-transition audit/notification/reminder effects are unchanged. The façade keeps its existing entry points; ballot eligibility, embargo/disclosure and lapse/reminder sweep remain separate.

`AssemblyVoteService` owns member vote lists/details and ballot submission, including ballot normalization, revision audit and notification resolution. The results page reuses its detail projection without a viewer or ballot. Frozen-roster entitlement, merged-account ballot precedence, draft hiding, settlement before reads/writes, conditional ballot persistence and choice-free audit descriptions are unchanged. Tally computation and embargo decisions remain with their existing owners; no contract or DI registration is added.

Tier-application form labels and feedback live in `GovernanceResource` as `Governance_Application_*` in en, es, de, it, fr, ca and nl. `ApplicationStatus_*` retains its existing keys in `SharedResource`; common profile labels also remain shared.

Governance contributes only its own Governance guide and glossary through `ISectionHelp`. The Shell owns the Admin and Board frame help, embedded in `Humans.Web` and contributed by its existing `ShellChrome` provider.
