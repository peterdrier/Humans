<!-- freshness:triggers
  src/Sections/Humans.Users/Controllers/ProfileApiController.cs
  src/Humans.Base/Users/PersonSearchFields.cs
  src/Sections/Humans.Users/Services/PersonSearchMatcher.cs
  src/Sections/Humans.Users/Data/CachingUserService.cs
  src/Humans.Base/Models/SearchResponseModels.cs
  src/Sections/Humans.Users/Views/Profile/Edit.cshtml
-->
<!-- freshness:flag-on-change
  Exact-match semantics (accent-/case-folded full-string equality), the self/rejected/tombstone exclusion set, or the burner-name-count endpoint contract — review when any of these shift.
-->

# Burner-Name Collision Warning

Burner names need not be unique. The profile editor offers a non-blocking nudge so a member can choose a more distinctive name if desired.

## User Stories

### US-BNC.1: Live collision count while editing my burner name
**As a** user editing my own profile
**I want to** see how many other humans already use the burner name I'm typing
**So that** I can choose a more distinctive name if I'd rather not collide

**Acceptance Criteria:**
- On `/Profile/Me/Edit`, typing in the burner-name field fires a debounced
  (350 ms) lookup against `GET /api/profiles/burner-name-count`.
- The warning shows the count and the typed name, localized singular/plural, and
  hides when the count is `0` (or the field holds fewer than 2 characters).
- The match is **exact**: accent-/case-folded full-string equality on the
  resolved display name — not substring, token, or prefix. `José` collides with
  `jose`; `Peter` does not collide with `Peter Pan`.
- The count **excludes the editing user themselves**, and excludes rejected
  profiles and tombstones and accounts without profiles.
- The count is **uncapped** — it reports the true number of collisions, never
  a clamped subset.
- The warning is best-effort: transient fetch failures are swallowed and never
  block editing or saving.

### US-BNC.2: The self-exclusion cannot be spoofed
**As the** system
**I want to** identify "the editing user" from the authenticated session, not a
client-supplied id
**So that** the count can't be skewed by a caller passing an arbitrary id

**Acceptance Criteria:**
- `GET /api/profiles/burner-name-count` takes only `name`; the user to exclude is
  resolved server-side via `ResolveCurrentUserOrUnauthorizedAsync(ct)`, honoring request cancellation.
- The endpoint is `[Authorize]`; an unresolvable session fails closed.

## Functional contract

[Users: people discovery](../Users.md#people-discovery) owns exact-name matching, the count endpoint and response, cache eligibility and editor request ordering. [Picker details](profile-search-detail.md) describe the related disambiguation journey.
