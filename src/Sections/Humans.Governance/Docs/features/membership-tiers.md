<!-- freshness:triggers
  src/Sections/Humans.Governance/**
  src/Sections/Humans.Users/Services/ProfileService.cs
  src/Sections/Humans.Teams/**
  src/Sections/Humans.Users/Controllers/ProfileController.cs
  src/Sections/Humans.Users/Domain/Profile.cs
  src/Humans.Base/Constants/SystemTeamIds.cs
  src/Sections/Humans.Governance.Contracts/MembershipStatusLabels.cs
  src/Sections/Humans.Governance.Contracts/**
-->
<!-- freshness:flag-on-change
  Tier definitions, term expiry rules, system-team mapping per tier, and tier-application flow — review when MembershipTier enum, term calculator, or governance services change.
-->

# Membership Tiers

## Business Context

Nobodies Collective has four effective membership tiers, though only three are managed within this system. **All humans start as Volunteers** — the default tier with immediate access once their name is complete and required consents are signed. Humans who want deeper involvement can apply for **Colaborador** status (active contributor) or **Asociado** status (voting member per Spanish nonprofit statutes). **Board** membership is a fourth tier managed through an external process — the system only tracks their role assignments.

Tier is held in Governance's `governance_membership_tiers` (one row per non-default member), not on the profile and not as a role. Tier applications use the `Application` entity (with a `MembershipTier` field) and always go through the dedicated Governance Applications route; initial profile setup describes the tiers and links there.

Approval commits the application decision, Board-vote removal and membership-tier grant together. A failed tier insert or update leaves the application Submitted and its votes intact; the audit and follow-up effects run only after that save.

Admin expiry correction saves the application date and its granting tier’s expiry together before auditing. A failed tier save preserves drift for retry. It does not create missing tier rows or change a tier granted by another application.

### Three Managed Tiers

| Tier | Description | Application Required | Board Vote | Term |
|------|-------------|---------------------|------------|------|
| **Volunteer** | Default. Full app access, team participation. | No | No (name + consents only) | Indefinite |
| **Colaborador** | Active contributor with project/event responsibilities. | Yes | Yes | 2-year cycle (Dec 31, odd years) |
| **Asociado** | Voting member with governance rights (assemblies, elections). | Yes | Yes | 2-year cycle (Dec 31, odd years) |

### Bodies (Separate, Not Nested)

Each tier is its own Governance body with its own Google group and files. Asociados are **not** in the
Colaboradores body; they are separate memberships:

| Group | Members |
|------|---------|
| Volunteers team | All active humans (every tier) |
| Colaboradores body | Only humans with an approved Colaborador application in term |
| Asociados body | Only humans with an approved Asociado application in term |
| Board body | Holders of the Board role, added and ended on /Governance/Board |

### No Volunteer Badge

Volunteer is the default tier for everyone. No badge is displayed for Volunteers on the dashboard — badges are only shown for Colaborador and Asociado, and a Board role holder's badge says Board instead of their tier.

## User Stories

### US-15.1: Tier Application Link During Signup

**As a** new human signing up
**I want to** see the tiers and how to apply during my initial profile setup
**So that** I can apply for Colaborador or Asociado if I want deeper involvement

**Acceptance Criteria:**
- During initial signup, profile setup shows a membership tier card describing the three tiers
- The card links to `/Governance/Applications/Create`; the profile form submits no application
- With a pending or approved application, the card shows a note instead of the link
- The card is initial-setup only; after onboarding, profile edit has NO tier/application sections
- Default is Volunteer (nothing to submit)

### US-15.2: Apply for Tier After Onboarding

**As an** active Volunteer
**I want to** apply for Colaborador or Asociado status
**So that** I can increase my involvement

**As an** active Colaborador
**I want to** apply for Asociado status
**So that** I can participate in governance

**Acceptance Criteria:**
- Uses the dedicated Application route (not profile edit)
- Application form collects tier-specific information (motivation, etc.)
- Creates a new Application entity for the target tier
- User retains current tier/access while application is pending
- On approval, tier is upgraded; on rejection, stays at current tier

### US-15.3: View My Tier and Application

**As a** human
**I want to** see my current tier and any pending application
**So that** I know where my application stands

**Acceptance Criteria:**
- Dashboard shows Colaborador/Asociado badge if applicable (no badge for Volunteer)
- If a tier application is pending, shows status
- If application was rejected, shows notification with reason
- Term expiry date shown for Colaboradors/Asociados

## Data Model

### MembershipTier Enum
```
MembershipTier:
  Volunteer = 0    // Default tier, no application needed
  Colaborador = 1  // Active contributor, requires application + Board vote
  Asociado = 2     // Voting member, requires application + Board vote
```

### MembershipTierRecord (`governance_membership_tiers`)
```
MembershipTierRecord
├── UserId: Guid (PK)
├── Tier: MembershipTier
├── GrantedAt: Instant
├── ExpiresAt: LocalDate? (term end)
├── GrantedByApplicationId: Guid?
```

No row means Volunteer. Account merges keep the survivor's recorded tier first, otherwise the source's, preserving the granting application and term metadata. Explicit Volunteer rows remain authoritative.

Tier is **not** a RoleAssignment. Roles (Admin, Board, ConsentAdmin, ShiftsAdmin) are tracked separately via RoleAssignment.

### Application Changes
```
Application (existing entity — new fields)
├── MembershipTier: MembershipTier (Colaborador or Asociado — never Volunteer)
├── TermExpiresAt: LocalDate? (set on approval: Dec 31 of the current cycle's odd year; next cycle from Oct 1 of an odd year)
├── BoardMeetingDate: LocalDate? (when Board finalized decision)
├── DecisionNote: string? (4000) (Board's collective note)
```

## Term Lifecycle

### Synchronized 2-Year Cycles

Terms are synchronized to fixed 2-year cycles ending Dec 31 of **odd years**:
- Cycle 1: Jan 1, 2026 → Dec 31, 2027
- Cycle 2: Jan 1, 2028 → Dec 31, 2029
- Cycle 3: Jan 1, 2030 → Dec 31, 2031

All Colaborador and Asociado terms within a cycle expire on the same date. A mid-cycle approval **is** shortened to the current cycle end — the first term runs short, never long. Q4 of an odd year is the renewal window (reminders go out 90 days before expiry), so an approval from October 1 of an odd year onward belongs to the next cycle.

### Term Expiry Calculation

`TermExpiresAt` = Dec 31 of the current cycle's odd year: the approval year if odd, else the following year; plus one cycle when approved in Q4 of an odd year. Computed by `TermExpiryCalculator.ComputeTermExpiry()`.

Examples:
- Approved March 2026 → Dec 31, 2027
- Approved June 2027 → Dec 31, 2027
- Approved November 2027 → Dec 31, 2029 (renewal window)
- Approved January 2028 → Dec 31, 2029

### Renewal

Renewal is a new Application entity (same tier). Goes through normal Board voting. Approved renewal grants the next 2-year cycle.

### Lapse

If term expires without renewal, the human drops off the Colaboradores/Asociados body (and its group and files) and their tier is downgraded — to another tier they still hold an active approval for, otherwise to Volunteer.

## Application Flow

Initial profile setup links to the application route below; the application runs in parallel with Volunteer access (name + consents) and never gates it.

### Dedicated Application Route
```
Volunteer/Colaborador → /Governance/Applications/Create → Fill form → Submit
    │
    ▼
Application created → Board Voting → Approve/Reject
    │
    ├── Approved → membership tier row granted, tier body's group and files synced
    └── Rejected → stays at current tier
```

## Business Rules

1. **Everyone starts as Volunteer** — tier selection is optional
2. **Volunteer doesn't require an Application** — a legal name plus the required consents is sufficient. The Consent Admin's clear/flag review is an independent audit annotation and does not gate admission (admission never reads `ConsentCheckStatus`)
3. **No inline application** — initial profile setup only links to the application route
4. **Applications use the dedicated route** — profile edit is just profile data
5. **Asociados are not in the Colaboradores body** — separate bodies
6. **One pending Application per user** — cannot have multiple active tier applications
7. **Downgrades happen only at term expiry** — no admin or self-service downgrade; `MembershipTierExpiryJob` removes the tier when the term ends. Approving a lower tier for a member with an in-term higher tier records the approval but leaves the higher tier in place; the expiry job falls back to it
8. **Terms are synchronized** — all expire Dec 31 of odd years
9. **Renewal is a new Application** — same Board voting process
10. **No Volunteer badge** — only Colaborador/Asociado badges on dashboard

## Related Features

- [Onboarding Pipeline](../../../Humans.Onboarding/Docs/features/onboarding-pipeline.md) — How tier selection fits into the signup flow
- [Tier Applications](asociado-applications.md) — Application entity and state machine
- [Board Voting](board-voting.md) — How the Board decides on tier applications
- [Coordinator Roles](../../../Humans.Shifts/Docs/features/coordinator-roles.md) — Consent Admin review (audit annotation, Volunteer only)
- [Teams](../../../Humans.Teams/Docs/features/Teams-feature.md) — the Volunteers system team
