<!-- freshness:triggers
  src/Sections/Humans.Users/Services/ContactFieldService.cs
  src/Sections/Humans.Users/Services/UserEmailService.cs
  src/Sections/Humans.Users/Controllers/ProfileController.cs
  src/Sections/Humans.Users/Views/ProfileEmails/Emails.cshtml
  src/Sections/Humans.Users/Domain/ContactField.cs
  src/Humans.Base/Users/UserEmail.cs
  src/Sections/Humans.Users/Data/Configurations/**
-->
<!-- freshness:flag-on-change
  ContactField visibility model, UserEmail entity, per-field access logic, and Profile/Emails routes — review when ContactFieldService, UserEmailService, or related entities change.
-->

# Contact Fields with Granular Visibility

Members share phone and messaging details with audiences they choose. Email addresses use the separate [email-management journey](preferred-email.md); historical email contact rows are retained read-only until their owner explicitly removes them.

## User Stories

### US-10.1: Add Contact Fields
**As a** member
**I want to** add multiple contact methods to my profile
**So that** other members can reach me through my preferred channels

**Acceptance Criteria:**
- Can add multiple contact fields
- Choose from predefined types: Phone, Signal, Telegram, WhatsApp, Discord
- Can add "Other" type with custom label (e.g., Matrix, IRC)
- Each field has a value (the actual contact info)
- Email addresses are managed separately via the Manage Emails page (`/Profile/Me/Emails`)
- Fields can be reordered

### US-10.2: Set Per-Field Visibility
**As a** member
**I want to** control who can see each contact field
**So that** I can share different information with different groups

**Acceptance Criteria:**
- Each field has independent visibility setting
- Visibility levels from most to least restrictive:
  - Board only
  - Coordinators + Board (coordinators and board)
  - My teams (members sharing a team with me)
  - All active members
- There is no default: the member must choose a level for each field, and a save without one is rejected

### US-10.3: View Contact Fields on Profile
**As a** member viewing another member's profile
**I want to** see their contact fields appropriate to my access level
**So that** I can reach them through their shared channels

**Acceptance Criteria:**
- Only shows fields I'm authorized to see
- Displays visibility icon indicating the restriction level
- Shows field type icon for quick recognition
- Fields ordered by member's preference

### US-10.4: Edit Contact Fields
**As a** member
**I want to** update or remove my contact fields
**So that** my contact information stays current

**Acceptance Criteria:**
- Can edit value, type, and visibility of current contact types
- Historical email contacts are read-only, preserve their visibility, and survive ordinary saves; the owner can explicitly select them for removal
- Can delete fields
- Can reorder fields
- Empty fields are automatically removed on save

## Functional contract

[Users' ContactField model](../Users.md#contactfield) owns types, field limits and visibility levels. Its [access-level resolution](../Users.md#access-level-resolution) defines self, Board, coordinator and shared-team access; the Volunteers system team does not confer shared-team visibility. [Profile editing and discovery](../Users.md#profile-editing-and-discovery) owns contact presentation, blank-row removal and facilitated-message affordances. [Users' invariants](../Users.md#invariants) own explicit visibility selection, preservation of legacy rows and save ordering.

For example, a member without a shared non-Volunteers team sees only AllActiveProfiles fields; a coordinator may also see CoordinatorsAndBoard fields, but not BoardOnly fields. Owner and Board access includes every contact visibility level.
