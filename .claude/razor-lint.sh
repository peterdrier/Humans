#!/usr/bin/env bash
# razor-lint.sh — Lint Razor views and C# files for common pitfalls
#
# Usage:
#   razor-lint.sh [--staged | --commit-all] [--hook] [file...]
#
# Options:
#   --staged       Check staged files (git diff --cached). Use for plain `git commit`.
#   --commit-all   Check tracked modifications (git diff HEAD). Use for `git commit -a`,
#                  which stages tracked edits during the commit itself.
#   --hook         Output in Claude Code hook JSON format
#   file...        Check specific files (supports .cshtml and .cs)
#
# Checks (INFO level — review suggested):
#   1. Terminology: "member(s)", "volunteer(s)", "user(s)" in user-facing text (.cshtml)
#   2. String methods without StringComparison (.cs)
#
# Exit codes:
#   0 — always; findings are informational

set -euo pipefail

INFOS=0
OUTPUT=""

emit() {
    local file="$1"
    local line="$2"
    local msg="$3"
    OUTPUT+="INFO: $file:$line: $msg"$'\n'
    ((INFOS++)) || true
}

lint_cshtml() {
    local file="$1"

    # 1. Terminology — flag lines with "member(s)", "volunteer(s)", "user(s)" for review
    # Exclude lines that are clearly C# code, Razor directives, tag helper attributes, or localizer calls.
    # Also exclude CamelCase compound identifiers (TeamMember, VolunteerProfiles, UserService, etc.)
    while IFS=: read -r num _rest; do
        emit "$file" "$num" "Terminology — verify 'humans' should be used instead of member/volunteer/user"
    done < <(grep -niE '(^|[^A-Za-z])(members?|volunteers?|users?)([^A-Za-z]|$)' "$file" 2>/dev/null \
        | grep -viE '@(if|for|foreach|while|using|model|inject|section)\b|@\{|@\*|@member|@user|@volunteer|\.Members|\.Volunteers|\.Users|\.Member|\.User|\.Volunteer|Model\.|ViewData\[|ViewBag\.|asp-(action|controller|route|area)=|@Localizer|@SharedLocalizer|MembershipTier|TeamMember|IsVolunteer|VolunteerProfile|VolunteerCoordinator|volunteer-|UserId|UserName|UserEmail|userName|userId|userEmail|user-|member-|GetUser|AddUser|RemoveUser|CurrentUser|fa-users|fa-user|AuthorizeAsync|ClaimsPrincipal|HttpContext|var\s|await\s|return\s|<!--' \
        | cut -d: -f1 || true)
}

lint_cs() {
    local file="$1"

    # Skip generated files (migrations, designer files)
    if echo "$file" | grep -qE '(\.Designer\.cs|\.g\.cs|Migrations/)'; then
        return
    fi

    # String methods without StringComparison parameter
    # Match: .Contains("...") .StartsWith("...") .EndsWith("...") with only a string argument
    # Skip: lines that are clearly LINQ/EF queries (these can't use StringComparison)
    while IFS=: read -r num _rest; do
        emit "$file" "$num" "String method without StringComparison — consider adding StringComparison.Ordinal[IgnoreCase]"
    done < <(grep -nE '\.(Contains|StartsWith|EndsWith)\("[^"]*"\)' "$file" 2>/dev/null \
        | grep -vE '\.Where\(|\.Any\(|\.All\(|\.Count\(|\.First\(|\.Single\(|\.Select\(|\.OrderBy\(|Include\(' \
        | cut -d: -f1 || true)
}

# --- Parse arguments ---

FILES=()
STAGED=false
COMMIT_ALL=false
HOOK_FORMAT=false

for arg in "$@"; do
    case "$arg" in
        --staged)     STAGED=true ;;
        --commit-all) COMMIT_ALL=true ;;
        --hook)       HOOK_FORMAT=true ;;
        *)            FILES+=("$arg") ;;
    esac
done

# Collect files to check. --commit-all takes precedence (git commit -a mode).
if [ "$COMMIT_ALL" = true ]; then
    # git commit -a will stage tracked modifications during the commit — check all tracked changes
    while IFS= read -r f; do
        [ -n "$f" ] && FILES+=("$f")
    done < <(git diff HEAD --name-only --diff-filter=ACM -- '*.cshtml' '*.cs' 2>/dev/null || true)
elif [ "$STAGED" = true ]; then
    while IFS= read -r f; do
        [ -n "$f" ] && FILES+=("$f")
    done < <(git diff --cached --name-only --diff-filter=ACM -- '*.cshtml' '*.cs' 2>/dev/null || true)
fi

# Nothing to check
if [ ${#FILES[@]} -eq 0 ]; then
    exit 0
fi

# --- Run checks ---

for file in "${FILES[@]}"; do
    [ -f "$file" ] || continue
    case "$file" in
        *.cshtml) lint_cshtml "$file" ;;
        *.cs)     lint_cs "$file" ;;
    esac
done

# --- Output ---

if [ -z "$OUTPUT" ]; then
    exit 0
fi

if [ "$HOOK_FORMAT" = true ]; then
    # Escape for JSON: newlines and quotes
    ESCAPED=$(echo "$OUTPUT" | sed 's/\\/\\\\/g; s/"/\\"/g' | tr '\n' '|' | sed 's/|/\\n/g')
    echo "{\"hookSpecificOutput\":{\"hookEventName\":\"PreToolUse\",\"additionalContext\":\"RAZOR LINT found issues in staged files:\\n${ESCAPED}\\n${INFOS} info(s). Review them before committing.\"}}"
else
    echo "$OUTPUT"
    echo "--- razor-lint: $INFOS info(s) ---"
fi

exit 0
