#!/usr/bin/env bash
# The only way board-tidy's Claude can comment: a fixed gh call, so no file-reading flag
# (--body-file, -F, --editor) can be passed, and a body that carries a token is refused.
# Usage: .claude/board-tidy-comment.sh <owner/repo> <issue number> <body>
set -euo pipefail
[ $# -eq 3 ] || { echo "usage: $0 <owner/repo> <number> <body>" >&2; exit 2; }
repo="$1" number="$2" body="$3"

case "$repo" in
  nobodies-collective/Humans|peterdrier/Humans) ;;
  *) echo "refused: repo $repo is not allowed" >&2; exit 2 ;;
esac
[[ "$number" =~ ^[0-9]+$ ]] || { echo "refused: $number is not an issue number" >&2; exit 2; }
[ "${#body}" -le 4000 ] || { echo "refused: body over 4000 characters" >&2; exit 2; }

# Keep this pattern in step with the "Publish report" step of board-tidy.yml.
if grep -qE 'gh[pousr]_|github_pat_|sk-ant-' <<<"$body"; then
  echo "refused: body looks like it holds a token" >&2; exit 2
fi
for secret in "${GH_TOKEN:-}" "${CLAUDE_CODE_OAUTH_TOKEN:-}"; do
  if [ -n "$secret" ] && [[ "$body" == *"$secret"* ]]; then
    echo "refused: body holds a secret" >&2; exit 2
  fi
done

gh issue comment "$number" -R "$repo" --body="$body"
