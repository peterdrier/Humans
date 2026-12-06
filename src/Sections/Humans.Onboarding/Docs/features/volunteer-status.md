<!-- freshness:triggers
  src/Sections/Humans.Teams/**
  src/Sections/Humans.Onboarding/**
  src/Sections/Humans.Consent/Services/**
  src/Sections/Humans.Auth/**
  src/Humans.Web/Authorization/MembershipRequiredFilter.cs
  src/Humans.Web/Authorization/SystemRoleClaimsTransformation.cs
  src/Humans.Web/Controllers/HomeController.cs
  src/Humans.Base/Constants/SystemTeamIds.cs
  src/Humans.Base/Constants/RoleNames.cs
  src/Sections/Humans.Teams/Services/SystemTeamSyncJob.cs
-->
<!-- freshness:flag-on-change
  UserState access gate and Volunteers-team eligibility (name + consents) — review when team sync, claims transformation, or the access gate changes.
-->

# Volunteer Status

People need to understand whether they can use the app and what remains to complete. [Onboarding.md](../Onboarding.md) owns the distinction between stored account access, guided setup and Volunteers-team provisioning. Users owns account-state transitions; Consent owns signature requirements and review annotations.

## User Stories

### US-5.1: Understand my current access

As a human, I see my account and membership information and can distinguish an unfinished setup step from a Colaborador or Asociado term. Volunteer is the normal baseline, without a separate tier badge.

### US-5.2: Find the next required step

As a human with unfinished setup or new consent requirements, I follow the onboarding banner to the appropriate widget step so I know what to do next.

### US-5.3: Follow up on account changes

As an authorized administrator, I review account states in the human list and the relevant audit trail so I can investigate suspensions, rejected signups or unfinished setup without treating a consent-review annotation as an access decision.

## Related

- [Onboarding Pipeline](onboarding-pipeline.md) — the guided participation journey.
- [Users.md](../../../Humans.Users/Docs/Users.md) — stored account state, suspension and restoration.
- [Consent.md](../../../Humans.Consent/Docs/Consent.md) — required versions, grace periods and consent review.
- [Membership Tiers](../../../Humans.Governance/Docs/features/membership-tiers.md) — commitments and term membership.
- [Teams.md](../../../Humans.Teams/Docs/Teams.md) — Volunteers system-team reconciliation.
