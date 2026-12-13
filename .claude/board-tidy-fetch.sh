#!/usr/bin/env bash
# Dumps the project board and the open issues of both repos as JSON for the board-tidy prompt.
# Usage: .claude/board-tidy-fetch.sh <out-dir>
set -euo pipefail
out="${1:?out dir}"
mkdir -p "$out"

gh api graphql --paginate --slurp -f query='
query($endCursor: String) {
  organization(login: "nobodies-collective") {
    projectV2(number: 1) {
      id
      field(name: "Status") { ... on ProjectV2SingleSelectField { id options { id name } } }
      items(first: 50, after: $endCursor) {
        pageInfo { hasNextPage endCursor }
        nodes {
          id
          status: fieldValueByName(name: "Status") { ... on ProjectV2ItemFieldSingleSelectValue { name } }
          content {
            ... on Issue {
              number title url state stateReason createdAt updatedAt body
              repository { nameWithOwner }
              assignees(first: 5) { nodes { login } }
              labels(first: 20) { nodes { name } }
              comments(last: 10) { totalCount nodes { author { login } createdAt body } }
              timelineItems(itemTypes: [CROSS_REFERENCED_EVENT], last: 20) {
                nodes { ... on CrossReferencedEvent { willCloseTarget source {
                  ... on PullRequest { number url title state mergedAt repository { nameWithOwner } }
                } } }
              }
            }
          }
        }
      }
    }
  }
}' > "$out/board.json"

for repo in nobodies-collective/Humans peterdrier/Humans; do
  gh issue list -R "$repo" --state open --limit 5000 --json number,title,url,labels,createdAt
done | jq -s 'add' > "$out/open-issues.json"
