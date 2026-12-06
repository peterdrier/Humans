<!-- freshness:triggers
  src/Sections/Humans.Google/**
  src/Sections/Humans.Google/Contracts/**
-->
<!-- freshness:flag-on-change
  Google account, resource-management or recipient journeys described below.
-->

# Google Group Membership Sync

Group membership follows the rosters supplied by its owning sections. [Google.md](../Google.md) owns source claims, eligibility, collision handling, retry policy and the internal/public reconciliation boundary.

## Use Cases

- A team member or camp/workgroup role holder gains or loses group membership after the owning section saves the roster change. Google failures retry independently of that application write.
- An Admin previews all group differences, then executes a bulk or individual repair under the configured group sync mode.
- An operator investigates a refused address in the sync log. Repeated hourly attempts skip that address for that group, while another reconciliation can try it again.
- An operator investigates conflicting owners of a group key. Sync leaves the group unchanged until the ownership collision is resolved, rather than choosing a roster that could remove another owner's members.

[Google resource integration](google-integration.md) covers linking and the operator dashboard; [removal notifications](google-removal-notifications.md) covers the affected recipient's experience.
