<!-- freshness:triggers
  src/Sections/Humans.Teams/Services/TeamPageService.cs
  src/Sections/Humans.Teams/Services/TeamDirectoryBuilder.cs
  src/Sections/Humans.Teams/Controllers/TeamController.cs
  src/Sections/Humans.Users/ViewComponents/ProfileCardViewComponent.cs
  src/Sections/Humans.Users/Controllers/UsersController.cs
-->
<!-- freshness:flag-on-change
  Hidden-team discovery, detail access or self/public profile presentation changed.
-->

# Hidden Teams

Some programs, such as low-income ticket-code distribution, need a team for targeting without exposing membership through ordinary team discovery.

## Member and Operator Journeys

- An administrator creates or edits a team with Hidden selected and uses its ID as a Campaigns target.
- Other members do not discover that team through directory, detail, My Teams, roster or public-profile links.
- A human can still see their own hidden memberships on their own profile card.
- Admin, Board and TeamsAdmin inspect hidden teams through their privileged read access; hiding a team does not prevent Campaigns from using its membership.

## Functional Contract

[Teams invariants](../Teams.md#invariants) owns hidden-team filtering, including parent/child metadata, pending requests and the self-profile exception. [Actors and roles](../Teams.md#actors--roles) owns privileged visibility; [Users](../../../Humans.Users/Docs/Users.md#part-2--profiles) owns profile rendering. The flag is not an alternative to those authorization rules.

## Related Features

- [Teams](Teams-feature.md)
- [Campaigns](../../../Humans.Campaigns/Docs/features/Campaigns-feature.md)
