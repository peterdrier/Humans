<!-- freshness:triggers
  src/Sections/Humans.Users/Services/ProfileService.cs
  src/Sections/Humans.Users/Services/ProfileEditorService.cs
  src/Sections/Humans.Users/Helpers/ProfilePictureProcessor.cs
  src/Sections/Humans.Users/Controllers/UsersController.cs
  src/Sections/Humans.Users/Views/Users/Birthdays.cshtml
  src/Sections/Humans.Users/Controllers/ProfileViewController.cs
  src/Sections/Humans.Users/Views/Profile/Edit.cshtml
  src/Sections/Humans.Users/Domain/Profile.cs
  src/Humans.Base/Users/UserInfo.cs
  src/Humans.Web/Middleware/PrivateUploadMiddleware.cs
-->
<!-- freshness:flag-on-change
  Picture upload/storage/read gates, canonical picture fallback or birthday month/day visibility may have changed.
-->

# Profile Pictures and Birthday Calendar

Pictures help humans recognize one another; the birthday calendar shows upcoming birthdays without collecting a birth year. There is no Google-photo import action.

## User Stories

### US-14.1: Upload Profile Picture
**As a** human
**I want to** upload a custom profile picture
**So that** I can personalize my profile

**Acceptance Criteria:**
- Can upload JPEG, PNG, WebP, HEIC/HEIF, or AVIF images (max 20MB; large images are auto-resized)
- The custom picture is rendered everywhere a profile picture is shown
- Can remove the custom picture; the shared Human component then uses its canonical fallback picture or initials
- Picture is shown on profile page, team detail pages, and birthday calendar
- Picture served via dedicated endpoint: cached for a year (`immutable`) when the URL carries its version, otherwise for one hour

### US-14.2: View Team Photo Gallery
**As a** human
**I want to** see profile pictures of all team members on the team detail page
**So that** I can put faces to names

**Acceptance Criteria:**
- Team detail page shows members in a grid layout with profile pictures
- Coordinators appear first with larger pictures and a primary border; regular members use the standard picture size
- The shared Human component renders the canonical picture URL, with initials when no picture URL is available

### US-14.3: Set Birthday
**As a** member
**I want to** set my birthday on my profile
**So that** my birthday appears in the birthday calendar

**Acceptance Criteria:**
- Optional month and day fields on the profile edit page; no birth year is collected
- Only month and day shown in the birthday calendar (privacy)
- Profile cards likewise show only the localized month and day, without a weekday or year; February 29 is supported.
- Month and day are visible on member profile cards and the birthday calendar
- Birthday is included in GDPR data export
- Field is optional

### US-14.4: View Birthday Calendar
**As a** human
**I want to** see upcoming birthdays by month
**So that** I can celebrate with my teammates

**Acceptance Criteria:**
- Monthly view with navigation between months
- Shows profile picture, display name, day of month, and team memberships
- Only shows humans who have set their birthday
- Reached from a card on the member dashboard
- Privacy note explaining visibility rules
- Hidden, inactive and system teams are excluded from team name display

### US-14.5: Import Google Photo as Profile Picture — not offered

There is no Google-photo import; humans upload pictures via US-14.1 only.

## Functional contract

[Users' invariants](../Users.md#invariants) own image formats and processing, versioned storage, cache headers, failed-save cleanup and GDPR erasure. [Profile editing and discovery](../Users.md#profile-editing-and-discovery) owns calendar selection and visibility, direct-upload blocking and picture fallback. [Teams](../../../Humans.Teams/Docs/Teams.md) owns its gallery presentation; pictures render through the shared Human component.

Members upload or remove pictures on `/Profile/Me/Edit` and reach `/Users/Birthdays` from their dashboard. Picture bytes are served through `/Profile/Picture?id={userId}`, not directly from the upload directory.
