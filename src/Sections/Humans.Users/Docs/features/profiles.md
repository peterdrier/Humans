<!-- freshness:triggers
  src/Sections/Humans.Users/Services/**
  src/Sections/Humans.Gdpr/**
  src/Sections/Humans.Users/Controllers/ProfileController.cs
  src/Sections/Humans.Users/Controllers/ProfileViewController.cs
  src/Sections/Humans.Users/Controllers/ProfileApiController.cs
  src/Sections/Humans.Users/Views/Profile/**
  src/Sections/Humans.Users/Domain/Profile.cs
  src/Sections/Humans.Users/Data/Configurations/**
  src/Sections/Humans.Users/Jobs/ProcessAccountDeletionsJob.cs
-->
<!-- freshness:flag-on-change
  Profile editing journeys, private-field visibility and links to GDPR workflows — review when Profile entity, ProfileService, or ProfileController change.
-->

# Profiles

Members maintain their personal information while using burner names in community views. Profile editing also supplies location for the Humans map and private emergency information for authorized viewers.

## User Stories

### US-2.1: View My Profile
**As a** member
**I want to** view my complete profile information
**So that** I can verify what the organization has on record

**Acceptance Criteria:**
- Profile displays all personal information
- Shows the association badge supplied by Governance
- Displays list of team memberships; public cards omit hidden teams and hidden parent-name prefixes, while self/admin cards retain them
- Links to the member's consent documents and outstanding actions

### US-2.2: Edit Personal Information
**As a** member
**I want to** update my personal details
**So that** the organization has accurate contact information

**Acceptance Criteria:**
- Can edit burner name, legal name, phone, bio
- Can update location with Google Places autocomplete
- Changes are timestamped (UpdatedAt)
- Validation prevents invalid data

### US-2.3: Set Burner Name
**As a** member
**I want to** set a public "burner name" separate from my legal name
**So that** my real identity is protected in public contexts

**Acceptance Criteria:**
- Burner name displayed in team listings and public views
- Legal names stay restricted in ordinary member views; self and authorized administrative cards retain their private fields
- Burner and legal names are stored on the user record, not the profile

### US-2.4: Location Autocomplete
**As a** member
**I want to** enter my location using autocomplete
**So that** I can easily specify my city without manual entry

**Acceptance Criteria:**
- Google Places autocomplete suggestions as user types
- Selecting a place captures: city, country, coordinates
- Stored coordinates feed the Humans map (`/Users/Map`)
- PlaceId stored for reference

## Functional contract

[Users](../Users.md) owns the profile model, field visibility, editor validation and save rules. [Profile editing and discovery](../Users.md#profile-editing-and-discovery) describes the form, location selection, private-card fields and calendar. [Contact fields](contact-fields.md) and [pictures and birthdays](profile-pictures-birthdays.md) cover the corresponding member journeys.

Account state belongs to User, not Profile; Governance owns association tier. Consent review is an independent annotation and does not gate Volunteer admission.

## Data rights

Members reach export and deletion through My Data. [Gdpr](../../../Humans.Gdpr/Docs/Gdpr.md) owns the routes and orchestration surface; [Users](../Users.md) owns account deletion, its grace period and ticket-hold floor, merge-chain erasure, audits and confirmation delivery. Each section exports and erases its own data through the existing contributor seam. Cancelling deletion does not restore revoked memberships; ordinary admission rules decide subsequent access.
