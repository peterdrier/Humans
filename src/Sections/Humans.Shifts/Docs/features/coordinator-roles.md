<!-- freshness:triggers
  src/Sections/Humans.Auth/Authorization/SystemRoleRules.cs
  src/Sections/Humans.Auth/Controllers/SystemRolesController.cs
  src/Sections/Humans.Consent/Controllers/ConsentReviewQueueController.cs
  src/Sections/Humans.Consent/Section.cs
  src/Sections/Humans.Onboarding/Section.cs
  src/Sections/Humans.Shifts/Contracts/ShiftsRoles.cs
  src/Humans.Web/Authorization/MembershipRequiredFilter.cs
-->
<!-- freshness:flag-on-change
  Role assignment, consent-review access, onboarding queue ownership or the account-state gate changed.
-->

# Coordinator Roles

Consent Admin and Shifts Admin delegate review and operational work without making consent review a condition of Volunteer admission. They are separate roles with different capabilities.

## User Stories

### US-17.1: Assign Coordinator Roles
An Admin or Users Admin assigns or ends Consent Admin and Shifts Admin roles from a human's admin detail page, with temporal assignments and an audit trail. Board membership alone does not grant role-management access.

### US-17.2: Consent Admin Reviews New Humans
A Consent Admin opens pending or flagged consent reviews, inspects the review details, and clears, flags or rejects a signup under Consent's rules. Clear/flag are annotations; they do not decide tier applications or gate Volunteer admission.

### US-17.3: Shifts Admin Assists Onboarding
A Shifts Admin helps humans find and manage volunteer work as a facilitation contact. Holding this role alone grants neither consent-review actions nor access to the Onboarding issue queue.

A signed-in Shifts Admin with no additional role is denied at `/Consent/ReviewQueue`. Compare a Consent Admin who sees pending or flagged reviews, or the queue's explicit empty state. A page heading alone does not demonstrate access. Open the corresponding review detail to check an action. A team coordinator is a separate actor, and the Onboarding issue queue is a different destination.

## Functional Contracts

- [Auth — role catalog and assignment](../../../Humans.Auth/Docs/Auth.md#roles-the-catalog) owns role declarations, temporal assignments, management authorization and audit behavior.
- [Consent — actors and roles](../../../Humans.Consent/Docs/Consent.md#actors--roles) and [invariants](../../../Humans.Consent/Docs/Consent.md#invariants) own review access, annotation effects, required feedback and rejection semantics.
- [Onboarding — issue queue](../../../Humans.Onboarding/Docs/Onboarding.md#issue-queue) owns its handler roles. Its [invariants](../../../Humans.Onboarding/Docs/Onboarding.md#invariants) own account access and Volunteer admission.
- [Shifts — actors and roles](../Shifts.md#actors--roles) owns Shifts Admin's shift-management capabilities and their distinction from department coordination.

## Related Features

- [Shift Management](shift-management.md)
- [Onboarding Pipeline](../../../Humans.Onboarding/Docs/features/onboarding-pipeline.md)
