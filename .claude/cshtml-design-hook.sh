#!/usr/bin/env bash
# cshtml-design-hook.sh — PreToolUse hook (Write).
#
# Non-blocking reminder when creating a new .cshtml view under src/: points the agent at
# docs/design/DESIGN.md, the shared components, and docs/design/screen-rules.md before the
# first draft lands. Fires only on brand-new files so routine edits stay silent.

set -euo pipefail

INPUT=$(cat)
TOOL=$(echo "$INPUT" | jq -r '.tool_name // ""')
[ "$TOOL" = "Write" ] || exit 0

FILE=$(echo "$INPUT" | jq -r '.tool_input.file_path // ""')
FILE_FS=$(printf '%s' "$FILE" | tr '\\' '/')

# Only new view files under src/ (skip build outputs and deliberate rule-violation examples).
echo "$FILE_FS" | grep -qiE '(^|/)src/.+\.cshtml$' || exit 0
echo "$FILE_FS" | grep -qiE '/(bin|obj)/|/Views/ScreenRules/Examples/' && exit 0
[ ! -f "$FILE_FS" ] || exit 0

MSG='New .cshtml view: follow docs/design/DESIGN.md (or the design-page skill) and docs/design/screen-rules.md. Build from shared components (/Development/Components): <page-header>, _Table + .Empty(...), <status-badge>, <empty-state>, <vc:human>; mark optional fields with "(optional)", put role="alert"/"status" on alerts, and keep admin-gated controllers in ISectionAdminNav (R92). Before done, verify on local demo data with screen-review (never QA/preview screenshots, R91).'

jq -nc --arg ctx "$MSG" '{hookSpecificOutput:{hookEventName:"PreToolUse",additionalContext:$ctx}}'
exit 0
