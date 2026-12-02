<!-- freshness:triggers
  src/Sections/Humans.Users/Services/ProfileService.cs
  src/Sections/Humans.Users/Controllers/UsersController.cs
  src/Sections/Humans.Users/Views/Users/Birthdays.cshtml
  src/Sections/Humans.Users/Controllers/ProfileController.cs
  src/Sections/Humans.Users/Controllers/ProfileViewController.cs
  src/Sections/Humans.Users/Views/Profile/Edit.cshtml
  src/Sections/Humans.Users/Domain/Profile.cs
  src/Sections/Humans.Users/Data/Configurations/**
-->
<!-- freshness:flag-on-change
  Profile picture upload/serve route, birthday calendar view, and DOB privacy rules — review when Profile entity, the ProfileViewController picture endpoint, or the `/Users/Birthdays` view change.
-->

# Profile Pictures & Birthday Calendar

## Business Context

Humans need a way to personalize their profiles. Custom profile pictures make team pages more personal and help humans recognize each other. The birthday calendar fosters community by letting humans see upcoming birthdays within the organization. Google OAuth avatars are not rendered anywhere in the UI, and there is no Google-photo import.

## User Stories

### US-14.1: Upload Profile Picture
**As a** human
**I want to** upload a custom profile picture
**So that** I can personalize my profile

**Acceptance Criteria:**
- Can upload JPEG, PNG, WebP, HEIC/HEIF, or AVIF images (max 20MB; large images are auto-resized)
- The custom picture is rendered everywhere a profile picture is shown
- Can remove the custom picture; profile then falls back to the initial-letter placeholder
- Picture is shown on profile page, team detail pages, and birthday calendar
- Picture served via dedicated endpoint: cached for a year (`immutable`) when the URL carries its version, otherwise for one hour

### US-14.2: View Team Photo Gallery
**As a** human
**I want to** see profile pictures of all team members on the team detail page
**So that** I can put faces to names

**Acceptance Criteria:**
- Team detail page shows members in a grid layout with profile pictures
- Leads shown first with larger photos (80x80) and primary border
- Regular members shown with standard photos (64x64)
- Placeholder initials shown for members without a custom picture
- Only custom uploaded pictures are rendered (Google avatars are never shown directly)

### US-14.3: Set Date of Birth
**As a** member
**I want to** set my date of birth on my profile
**So that** my birthday appears in the birthday calendar

**Acceptance Criteria:**
- Date of birth field on profile edit page
- Only month and day shown in the birthday calendar (privacy)
- Profile cards likewise show only the localized month and day, without a weekday or year; February 29 is supported.
- DOB only visible to the member themselves and board members
- DOB included in GDPR data export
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
- System teams excluded from team name display

### US-14.5: Import Google Photo as Profile Picture — not offered

There is no Google-photo import; humans upload pictures via US-14.1 only.

## Data Model

### Profile Entity (additions)
```
Profile
├── DateOfBirth: LocalDate? [PersonalData]
├── ProfilePictureContentType: string? (100)
└── ProfilePictureStorageKey: string? (300) — versioned key; null = legacy key
```

### Computed Properties
```
Profile.HasCustomProfilePicture: bool (computed, not mapped)
  → ProfilePictureContentType is not null
```

### Storage Approach
Profile pictures are stored on the application's filesystem via the shared `IFileStorage` abstraction (rooted at `wwwroot/`, the same Coolify-mounted volume that serves camp images and any future uploads). Each upload is written to a new versioned key `uploads/profile-pictures/{profileId}-{guid}{.ext}` (stored in `ProfilePictureStorageKey`) before the metadata saves, and the previous file is deleted only after that save commits. Pictures that predate versioning have a null stored key and live at the legacy key `uploads/profile-pictures/{profileId}{.ext}`; readers fall back to it. `.ext` is derived from the content type (`.jpg`, `.png`, `.webp`, or empty for unknown). The filesystem is the only store — there is no DB picture column. Writes go to a temporary sibling and rename into place so readers never see a partial file.

Profile pictures live under `uploads/` but are NOT publicly served — `Program.cs` registers middleware that 404s `/uploads/profile-pictures/*` before `UseStaticFiles` sees it, so reads must go through the controller (and therefore through the GDPR gate below).

The read path lives in `IProfilePictureService.GetProfilePictureAsync` and is the only entry point the `Profile/Picture` endpoint calls — the controller does not touch `IFileStorage` directly. The service:

1. Reads the profile's picture key and content type from the cached `UserInfo` (no query). If the content type is null (no picture, or the row was anonymized), there is no key, it returns `null` and the endpoint responds with 404 — even if a stale file still exists on disk.
2. Otherwise reads the filesystem store at the stored key (or the legacy key when none). A hit is returned immediately.
3. On a filesystem miss it returns `null` — there is no DB-column fallback.

Picture saves use `IProfileEditorService.SaveProfileAsync`: `UserService` writes bytes before committing their content-type metadata, then the editor cleans superseded files without request cancellation. `IProfilePictureService` only reads pictures. Ordinary picture removal clears the content-type gate before best-effort file cleanup. GDPR erasure deletes the resolved legacy or versioned file before anonymizing the profile; a storage failure propagates with the picture metadata intact so the deletion cascade can retry.

## Routes

| Route | Method | Description |
|-------|--------|-------------|
| `GET /Profile/Picture?id={userId}` | GET | Serve profile picture (anonymous; cached a year with `v`, else 1hr) |
| `GET /Users/Birthdays` | GET | Birthday calendar (current month) |
| `GET /Users/Birthdays?month=N` | GET | Birthday calendar for specific month |

## Picture Upload Flow

```
┌─────────────────┐
│  User selects   │
│  file on Edit   │
└──────┬──────────┘
       │
┌──────▼──────────┐
│  Validate:      │
│  - Size ≤ 20MB  │
│  - JPEG/PNG/WebP│
└──────┬──────────┘
       │
┌──────▼──────────────┐
│  Read into byte[]   │
│  Write to IFile-    │
│  Storage (FS only); │
│  set content-type   │
│  column             │
└──────┬──────────────┘
       │
┌──────▼──────────────┐
│  Served via         │
│  /Profile/Picture   │
│  (content-type gate │
│   → FS read,        │
│   versioned cache)  │
└─────────────────────┘
```

## Picture Priority

Only the custom uploaded picture is rendered in the UI. Google OAuth avatar URLs are never displayed directly — humans without a custom picture get the initial-letter placeholder.

The team photo gallery (US-14.2) renders member pictures through the shared `<vc:human>` component (`HumanViewComponent`), not a per-page view model: it reads `UserInfo.ProfilePictureUrl`, which for a custom picture is `/Profile/Picture?id={id}&v={updatedAtTicks}` (the profile's `UpdatedAt`; the `v` query param cache-busts on picture change). The own-profile edit page renders its preview through `<vc:human>` by `UserId` as well. Either way, a null/false result falls back to the initial-letter placeholder — never a Google avatar.

## Privacy Model

| Data | Member | Other Members | Board |
|------|--------|---------------|-------|
| Profile picture | Yes | Yes (in teams) | Yes |
| Birthday (month+day) | Yes | Yes (calendar) | Yes |

## Localization

All UI strings are localized in every supported language: EN, ES, CA, DE, FR, IT, NL. Keys include:
- `Users_Profile_ProfilePicture`, `Users_Profile_DateOfBirth`
- `Users_Profile_PictureTooLarge`, `Users_Profile_PictureInvalidFormat`
- `Users_ProfileEdit_PictureHelp`, `Users_ProfileEdit_RemovePicture`
- `Teams_TeamDetail_TeamCoordinators`
- `Users_Birthdays_Title`, `Users_Birthdays_Count`, `Users_Birthdays_None`, `Users_Birthdays_Privacy`, `Users_Birthdays_CardDescription`

## Related Features

- [Profiles](profiles.md) - Profile entity and edit flow
- [Teams](../../../Humans.Teams/Docs/features/Teams-feature.md) - Team detail page and membership
- [Contact Fields](contact-fields.md) - Other profile visibility controls
