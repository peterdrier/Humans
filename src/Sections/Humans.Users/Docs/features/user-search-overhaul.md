<!-- freshness:triggers
  src/Sections/Humans.Users/Services/PersonSearchMatcher.cs
  src/Humans.Base/Users/PersonSearchFields.cs
  src/Sections/Humans.Users/Data/CachingUserService.cs
  src/Sections/Humans.Search/Controllers/SearchController.cs
  src/Sections/Humans.Users/Controllers/ProfileApiController.cs
  src/Sections/Humans.Teams/**
  src/Sections/Humans.Shifts/Controllers/ShiftAdminController.cs
  src/Sections/Humans.Shifts/Controllers/ShiftDashboardController.cs
  src/Sections/Humans.Shifts/Helpers/ShiftVolunteerSearchBuilder.cs
-->
<!-- freshness:flag-on-change
  Search scope authorization model (LegalName/Admin gating, never-searchable fields) and matcher semantics (resolved name, accent folding, token split). Review when the matcher, PersonSearchFields, or search endpoints change — especially the §Follow-up per-window scope flip landing.
-->

# Human Search

Humans can find one another using the name they see on screen, even when its spelling includes accents or its words are typed in another order. Public discovery preserves the distinction between burner names and legal identities.

The resolved-name, accent-folding and token-matching corrections are shipped. [Users: people discovery](../Users.md#people-discovery) owns matcher scopes and current endpoint behavior; [person search](../../../../../memory/architecture/person-search.md) owns the shared service/UI convention.

## Proposed coordinator legal-name expansion

This remains unimplemented: team and shift volunteer pickers currently select `Name`, and the profile search API has no `manage` scope. The Users admin directory already uses `AdminAll`.

The proposal is to let appropriately authorized team/shift management windows search `Name | Bio | LegalName`, including role-assignment candidates, and to offer a role-checked `scope=manage` for inline management pickers. Public `/Search` and ordinary profile pickers must keep legal names excluded. This proposal is not the current search contract.

Accent folding for non-person entity searches (teams, camps, shifts and events) is outside this feature.
