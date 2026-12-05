<!-- freshness:triggers
  src/Sections/Humans.Users/Controllers/ProfileApiController.cs
  src/Humans.Base/Models/SearchResponseModels.cs
  src/Humans.Base/Views/Shared/Components/HumanSearch/Default.cshtml
  src/Sections/Humans.Users/Services/PersonSearchMatcher.cs
  src/Humans.Base/Users/HumanSearchResult.cs
  src/Sections/Humans.Users/Services/ContactFieldService.cs
  src/Sections/Humans.Users/Services/UserEmailService.cs
-->
<!-- freshness:flag-on-change
  Detail priority order, avatar visibility rule, or the viewer-access ladder used by ContactFieldService / UserEmailService — review when any of these shift.
-->

# Profile Search Detail

Barrio leads and role-assignment callers need enough visible context to distinguish humans with the same burner name. The shared picker enriches each row without widening the viewer's contact access.

## User Stories

### US-S.1: Disambiguate by visible contact info
**As a** barrio lead
**I want to** see a second line on each picker row (email / phone / Signal handle / etc.)
**So that** I can tell apart members whose Playa names collide

**Acceptance Criteria:**
- Each result row in the shared human picker shows: optional avatar (32px circular), burner/playa name (bold), and an optional detail line (small muted text) underneath.
- The detail line is computed per result based on what the **current viewer** is allowed to see; the search bit / endpoint does not change visibility.
- If the viewer can see nothing about the target beyond name, the detail line is omitted (no empty space, no placeholder).
- Rows remain compact within a scrolling dropdown.

### US-S.2: Lookup by userId
**As a** caller that already knows a userId
**I want to** request the same picker row for that single human
**So that** I can pre-fill a picker, render a known reference, or recover from a name collision when search isn't narrowing enough

**Acceptance Criteria:**
- `GET /api/profiles/by-userid/{userId:guid}` returns one `HumanLookupSearchResult` (same shape as the search endpoint elements).
- Authentication required (same `[Authorize]` boundary as search). Privacy gating identical to search-result enrichment.
- Unavailable or unsearchable targets return 404; archived IDs resolve to the surviving account.

## Functional contract

[Users: people discovery](../Users.md#people-discovery) owns the endpoint shapes, detail priority, visibility, avatar and cache rules. The shared picker can also opt into a ticket-barcode source for the Team Admin Early Entry card; this does not change profile-search permissions. See the [opt-in source convention](../../../../../docs/architecture/conventions.md).
