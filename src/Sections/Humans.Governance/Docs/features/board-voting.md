<!-- freshness:triggers
  src/Sections/Humans.Governance/Domain/BoardVote.cs
  src/Sections/Humans.Governance/Domain/Application.cs
  src/Sections/Humans.Governance/Services/ApplicationDecisionService.cs
  src/Sections/Humans.Governance/Data/ApplicationRepository.cs
  src/Sections/Humans.Governance/Controllers/GovernanceBoardVotingController.cs
  src/Sections/Humans.Governance.Contracts/**
-->
<!-- freshness:flag-on-change
  Board voting workflow, finalize/approve/reject effects, BoardVote deletion-on-finalization rule, and voting routes — review when ApplicationDecisionService, BoardVote entity, or GovernanceBoardVotingController actions change.
-->

# Board Voting

## Business Context

When a human applies for Colaborador or Asociado tier, the Board votes on their application. This replaces the previous model where a single Board member could approve/reject an Asociado application. The new model requires a structured vote with individual Board member input, a meeting date, and a collective decision note. Voting happens through a dedicated dashboard that shows all pending applications and each Board member's vote.

Board voting only applies to tier applications (Colaborador and Asociado). Volunteer access is handled automatically once required name fields and consents are complete — see [Onboarding Pipeline](../../../Humans.Onboarding/Docs/features/onboarding-pipeline.md).

**GDPR data minimization:** Individual Board member votes are **deleted** when the application is finalized. Only the collective decision (approve/reject), meeting date, and decision note are retained as the audit record.

## User Stories

### US-18.1: View Voting Dashboard

**As a** Board member
**I want to** see all tier applications awaiting Board decision
**So that** I can review and vote on them

**Acceptance Criteria:**
- Dashboard shows all applications where Status is Submitted (not gated on consent-check status)
- Spreadsheet-style layout: rows = applications, columns = Board members
- Each cell shows the Board member's current vote (or empty if not yet voted)
- Sort by submission date (oldest first)
- Shows applicant name, tier, motivation preview, submission date

### US-18.2: Cast Vote on Application

**As a** Board member
**I want to** cast my vote on a tier application
**So that** my position is recorded for the group decision

**Acceptance Criteria:**
- Vote options: Yay, Maybe, No, Abstain
- Can add an optional note with vote
- Can change vote before application is finalized
- Vote is timestamped
- Each Board member votes independently
- Votes are working data — deleted when application is finalized

### US-18.3: Finalize Application Decision

**As an** Admin
**I want to** finalize the Board's decision on a tier application
**So that** the applicant is approved or rejected

**Acceptance Criteria:**
- Only Admin can finalize (Board members coordinate the decision and ask an Admin to record it)
- Finalization records: decision (approve/reject), meeting date (required), decision note
- On approve:
  - Application.Status → Approved
  - Application.TermExpiresAt set (Dec 31 of appropriate odd year)
  - Membership tier row granted (`governance_membership_tiers`) in the same save as the decision and Board-vote removal; a failed grant preserves the pending application and votes
  - Colaboradores/Asociados body's group and files synced
  - Approval email attempted best-effort, including recipient lookup; email failure does not skip the in-app notice.
- On reject:
  - Application.Status → Rejected
  - Decision note required (applicant deserves to know why)
  - Rejection email attempted best-effort, including recipient lookup; email failure does not skip the in-app notice.
  - No tier change — the applicant keeps whatever tier they already held
- **Individual votes are deleted** after finalization (GDPR data minimization)
- Cannot finalize if no Board members have voted
- Vote and finalization posts require an explicit valid choice; missing or malformed values return HTTP 400 without changing the application or existing votes.

### US-18.4: View Application Detail for Voting

**As a** Board member
**I want to** view the full application details before voting
**So that** I can make an informed decision

**Acceptance Criteria:**
- Shows applicant's profile (including Board-visible fields)
- Shows motivation statement and tier-specific application fields
- Shows all Board member votes cast so far (before finalization)
- Shows current team memberships (via the admin-mode ProfileCard)

## Data Model

### VoteChoice Enum
```
VoteChoice:
  Yay = 0      // In favor
  Maybe = 1    // Leaning yes but has concerns
  No = 2       // Against
  Abstain = 3  // No position
```

### BoardVote Entity (Transient — Deleted on Finalization)
```
BoardVote
├── Id: Guid
├── ApplicationId: Guid (FK → Application)
├── BoardMemberUserId: Guid [bare cross-section column — no FK constraint, no nav]
├── Vote: VoteChoice
├── Note: string? (4000)
├── VotedAt: Instant
└── UpdatedAt: Instant?
```

**Important:** BoardVote records are **deleted** when the application is finalized. They are working data used during the decision process, not audit records. Only the Application's DecisionNote, BoardMeetingDate, and final Status are preserved.

### Application Changes (from [Membership Tiers](membership-tiers.md))
```
Application (new fields)
├── MembershipTier: MembershipTier (Colaborador or Asociado)
├── TermExpiresAt: LocalDate? (set on approval)
├── BoardMeetingDate: LocalDate? (when Board finalized)
├── DecisionNote: string? (4000) (Board's collective decision note)
└── Navigation: BoardVotes (transient collection, empty after finalization)
```

### Constraints
- Unique: `(ApplicationId, BoardMemberUserId)` — one vote per Board member per application
- BoardVote.Vote stored as string (like other enums)

## Voting Dashboard Layout

```
┌──────────────────────────────────────────────────────────────────────────┐
│ Board Voting Dashboard                                                    │
│ [Colaborador (3)]  [Asociado (1)]  [All (4)]                            │
├──────────────────────────────────────────────────────────────────────────┤
│           │ Submitted │ Tier        │ Alice  │ Bob   │ Carlos │ Action   │
│ ───────── │ ───────── │ ─────────── │ ────── │ ───── │ ────── │ ──────── │
│ Human A   │ Feb 10    │ Colaborador │ Yay    │ Yay   │  —     │ [Review] │
│ Human B   │ Feb 12    │ Asociado    │ Maybe  │  —    │ No     │ [Review] │
│ Human C   │ Feb 14    │ Colaborador │  —     │  —    │  —     │ [Review] │
│ Human D   │ Feb 15    │ Colaborador │ Yay    │ Yay   │ Yay    │ [Finalize]│
└──────────────────────────────────────────────────────────────────────────┘
```

### Vote Display

| Vote | Display | Color |
|------|---------|-------|
| Yay | Yay | Green |
| Maybe | Maybe | Yellow |
| No | No | Red |
| Abstain | Abstain | Gray |
| Not voted | — | Light gray |

## Application Review + Vote Page

```
┌──────────────────────────────────────────────────────────────┐
│ ← Back to Dashboard                                          │
├──────────────────────────────────────────────────────────────┤
│ Application: Human A — Colaborador                           │
│ Submitted: Feb 10, 2026                                      │
├──────────────────────────────────────────────────────────────┤
│ APPLICANT PROFILE                                            │
│ [Photo] Legal Name: ... │ Burner Name: ... │ Location: ...   │
│ Bio: ...                                                     │
│ Contribution Interests: ...                                  │
├──────────────────────────────────────────────────────────────┤
│ MOTIVATION                                                   │
│ "I want to become a Colaborador because..."                  │
├──────────────────────────────────────────────────────────────┤
│ BOARD VOTES (deleted after finalization)                      │
│ Alice: Yay — "Strong candidate"              (Feb 11)        │
│ Bob:   Yay — (no note)                       (Feb 12)        │
│ Carlos: — (not yet voted)                                    │
├──────────────────────────────────────────────────────────────┤
│ YOUR VOTE                                                    │
│ [Yay] [Maybe] [No] [Abstain]                                │
│ Note: [____________________________________]                 │
│ [Submit Vote]                                                │
├──────────────────────────────────────────────────────────────┤
│ FINALIZE DECISION                                            │
│ Decision: [Approve ▼]                                        │
│ Meeting Date: [____]  (required)                             │
│ Decision Note: [____________________________________]        │
│ [Finalize]                                                   │
└──────────────────────────────────────────────────────────────┘
```

## Workflow

### Voting Flow

```
Application enters Board queue
(Application exists, Status = Submitted — not gated on consent-check status)
    │
    ▼
Board members cast individual votes (working data)
    │
    ▼
Admin finalizes decision
    │
    ├── Approve
    │   ├── Application.Status → Approved
    │   ├── Application.TermExpiresAt = Dec 31 of appropriate odd year
    │   ├── Application.BoardMeetingDate = entered date
    │   ├── Application.DecisionNote = entered note
    │   ├── Membership tier row → Application's tier
    │   ├── Sync the Colaboradores/Asociados body's group and files
    │   ├── Delete all BoardVote records for this Application
    │   └── Send approval notification email
    │
    └── Reject
        ├── Application.Status → Rejected
        ├── Application.BoardMeetingDate = entered date
        ├── Application.DecisionNote = reason (required)
        ├── Delete all BoardVote records for this Application
        └── Send rejection notification email
```

## Routes

| Route | Method | Action | Access |
|-------|--------|--------|--------|
| `/Governance/BoardVoting` | GET | Voting dashboard | Board, Admin |
| `/Governance/BoardVoting/{applicationId}` | GET | Application detail + vote form | Board, Admin |
| `/Governance/BoardVoting/Vote` | POST | Cast/update vote | Board |
| `/Governance/BoardVoting/Finalize` | POST | Finalize decision | Admin |

## Business Rules

1. **Only Board members can vote** — Admin can view and finalize but not vote
2. **One vote per Board member per application** — can update before finalization
3. **Only Admin can finalize** — Board members coordinate the decision and ask an Admin to record it
4. **Cannot finalize without at least one vote** — prevents empty decisions
5. **Finalization is irreversible** — once approved/rejected, the decision stands
6. **Meeting date required** — audit trail requirement
7. **Decision note required for rejection** — applicant deserves to know why
8. **Individual votes deleted on finalization** — GDPR data minimization
9. **Approval triggers immediate tier enrollment** — on the body's roster, its Google group and files synced, term starts
10. **Terms aligned to odd-year cycles** — Dec 31 of next appropriate odd year

## Related Features

- [Membership Tiers](membership-tiers.md) — Tier definitions and term lifecycle
- [Onboarding Pipeline](../../../Humans.Onboarding/Docs/features/onboarding-pipeline.md) — Where Board voting fits in the pipeline
- [Coordinator Roles](../../../Humans.Shifts/Docs/features/coordinator-roles.md) — Consent Admin review (audit annotation, separate from Board voting)
- [Tier Applications](asociado-applications.md) — Application entity and state machine
- [Administration](../../../../../docs/features/global/administration.md) — Admin role and access
