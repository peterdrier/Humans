<!-- freshness:triggers
  src/Sections/Humans.Onboarding/**
  src/Sections/Humans.Users/Services/ProfileService.cs
  src/Sections/Humans.Consent/Services/**
  src/Sections/Humans.Teams/**
  src/Sections/Humans.Governance/Services/**
  src/Humans.Web/Controllers/HomeController.cs
  src/Humans.Web/Authorization/NameRequiredFilter.cs
  src/Humans.Web/Authorization/MembershipRequiredFilter.cs
  src/Sections/Humans.Users/Views/Profile/Edit.cshtml
  src/Sections/Humans.Users/Controllers/ProfileController.cs
  src/Sections/Humans.Consent/Controllers/ConsentController.cs
  src/Sections/Humans.Consent/Controllers/ConsentReviewQueueController.cs
  src/Sections/Humans.Onboarding/Controllers/OnboardingWidgetController.cs
  src/Sections/Humans.Governance/Controllers/GovernanceApplicationsController.cs
  src/Humans.Web/Views/Home/**
  src/Sections/Humans.Consent/Views/ConsentReviewQueue/**
  src/Sections/Humans.Onboarding/Views/OnboardingWidget/**
  src/Sections/Humans.Onboarding/Views/Shared/Components/OnboardingProgressBanner/**
  src/Sections/Humans.Onboarding/ViewComponents/OnboardingProgressBannerViewComponent.cs
  src/Sections/Humans.Users/Domain/Profile.cs
  src/Sections/Humans.Governance/Domain/Application.cs
-->
<!-- freshness:flag-on-change
  Guided onboarding, optional shift selection, required consents and parallel tier applications — review when the widget, intake or admission rules change.
-->

# Onboarding Pipeline

Humans new to the app enter their names, can choose a shift, and sign required consents through a short guided flow. [Onboarding.md](../Onboarding.md) owns step selection, admission, name-save safeguards, access and the independent consent-review track. [Volunteer Status](volunteer-status.md) describes how people understand their access and next step.

## User Stories

### US-16.1: Begin participating as a Volunteer

As a new human, I enter my burner and legal names, browse priority shifts and either sign up or skip, then sign the required documents one at a time. I can start helping without filling every optional profile field first.

If I sign in with a blank burner name, first name or last name, my next ordinary app request takes me back to complete my names. A sign-in alone never establishes Volunteer membership. Skipping shift selection leaves any outstanding signatures to complete.

### US-16.2: Apply for another commitment in parallel

As a human interested in Colaborador or Asociado responsibilities, I apply from Governance's own pages while completing Volunteer onboarding. The [tier application](../../../Humans.Governance/Docs/features/asociado-applications.md) follows its own Board review and does not block my Volunteer path.

### US-16.3: Join Volunteers without a manual admission decision

As a human who has supplied the required names and consents, I want my Volunteers-team membership reconciled automatically so I do not wait for a Board decision or consent-review clearance before team provisioning.

If a reviewer flags my signup, the flag records a follow-up. It neither supplies a missing signature nor reverses admission by itself. A rejection is a separate action. See [Coordinator roles](../../../Humans.Shifts/Docs/features/coordinator-roles.md).

### US-16.4: Resume my next incomplete step

As a human returning to setup, I follow the progress banner or re-enter the widget and reach my next incomplete step. If I have previously signed documents and now owe current consents, I return directly to signing rather than repeating shift selection.

## Related

[Consent](../../../Humans.Consent/Docs/Consent.md) owns signatures and the review annotation; [Shifts](../../../Humans.Shifts/Docs/Shifts.md) owns signup policies and capacity. Neither rule set is duplicated here.
