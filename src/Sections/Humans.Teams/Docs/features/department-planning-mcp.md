<!-- freshness:triggers
  src/Sections/Humans.Teams/Mcp/*.cs
  src/Sections/Humans.Teams/Authorization/*.cs
  src/Sections/Humans.Teams/Services/**/*.cs
  tests/Humans.Teams.Tests/TeamsMcpToolTests.cs
-->
<!-- freshness:flag-on-change
  Check discovery, target permissions and what each planning action reads or changes.
-->

# Department planning through MCP

Use `teams` to read the directory or supply a slug or id to inspect one team. Details include Markdown, calls to action, parent and child teams, resource links and member ids, burner names and team roles. The page service enforces hidden-team visibility. Callers without a profile receive its anonymous view. Use `managed=true` to include readable teams with `Teams.Manage`, even when a sub-team is absent from the directory.

## Management

| Action on `team_manage` | Required access | Effect |
|---|---|---|
| `page` | `Teams.Manage` on the target | Updates Markdown and calls to action under the usual page limits and link validation. Empty content or an empty link list clears the corresponding field. |
| `add` | TeamsAdmin or Admin | Creates an active team with a required name, optional description and optional parent department slug or id. Joining requires approval. No Google Group is provisioned. |
| `edit` | TeamsAdmin or Admin | Changes the name or description. Empty description clears it. |

Edits preserve omitted fields, hierarchy, visibility, permissions and Google settings. Every write checks its target. A sub-team manager cannot change a sibling or parent on that basis. Board alone can read hidden teams but cannot discover or call management. People, assignments, permission grants and deletion have no action here.

For example, a manager of one sub-team passes an empty link list and omits the page text. Only that team's links are cleared. Reusing the request with its sibling's id is refused when the manager has no access there. The sibling's text and links remain unchanged. See [the gateway](../../../Humans.Backdoor/Docs/features/mcp.md) and [role planning](../../../Humans.Roles/Docs/features/mcp-planning.md) for the other checks.

Add and edit record the caller after a successful save. Page edits use the existing audited service. No new storage or personal-data fields are introduced.

`TeamsMcpToolTests` covers discovery, hidden visibility, managed children, private-field exclusion, target denials, omitted fields, validation, creation and attributed writes.
