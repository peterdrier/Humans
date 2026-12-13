#!/usr/bin/env bash
# block-data-migration-hook.sh — PreToolUse hook.
#
# Hard-blocks authoring an EF *data* migration — a migrationBuilder.Sql(...) call
# carrying UPDATE/INSERT/DELETE in a *.cs file under a Migrations/ directory — at
# two enforcement points:
#   * Write|Edit|MultiEdit : the text this tool call would land in the file.
#   * Bash `git commit`    : the staged/committed Migrations/*.cs content. This is
#                            the backstop that also catches files produced by
#                            cat/tee/sed/python/etc., which never touch the
#                            Write/Edit tools.
#
# It also blocks raw data-mutating SQL anywhere else in src/: an ExecuteSql* or
# SqlQuery* call with UPDATE/INSERT/DELETE in a *.cs file that is not a
# repository. A repository is where a section writes its own rows; data moved
# between old and new places goes through a registered Handover, whose statements
# are shown on /Debug/DataMigrations before anything runs
# (docs/architecture/database-changes.md).
#
# Schema migrations are left alone — CreateTable/AddColumn and even raw DDL via
# migrationBuilder.Sql (e.g. CREATE INDEX) pass through; only data-mutating SQL
# (UPDATE/INSERT/DELETE) trips the block.
#
# Rationale: HARD RULE — an LLM must never author data migrations. Backfilling or
# transforming user data requires guessing prior state and produces
# audit-indefensible rows (UpdateSource="DataMigration"). Lazy-seed on first
# interaction instead; if a genuine backfill is truly required, stop and ask Peter.
#
# This is structural enforcement, not a reminder. There is no bypass.

set -euo pipefail

INPUT=$(cat)
TOOL=$(echo "$INPUT" | jq -r '.tool_name // ""')

GUIDANCE='An LLM must NEVER author data migrations: backfilling or transforming user data guesses prior state and yields audit-indefensible rows. Schema changes (including raw DDL such as CREATE INDEX) are fine — data-mutating SQL is not. Do this instead: (1) lazy-seed / transform on first interaction in application code, or (2) if a genuine backfill is truly required, STOP and ask Peter — do not write it yourself.'

# True when a blob carries a data-mutating raw-SQL migration call: a
# migrationBuilder.Sql( call AND a word-bounded UPDATE/INSERT/DELETE somewhere in
# the blob. Conservative by design (any DML keyword + any Sql() call trips it),
# which errs toward blocking — the intended bias for this guard.
is_data_migration() {
  printf '%s' "$1" | grep -qE 'migrationBuilder\.Sql\s*\(' \
    && printf '%s' "$1" | grep -qiE '\b(UPDATE|INSERT|DELETE)\b'
}

RAW_GUIDANCE='Raw data-mutating SQL belongs in the owning section'"'"'s repository. To move or fix existing rows, register a Handover (ISectionHandovers) so every row shows on /Debug/DataMigrations before an admin applies it — see docs/architecture/database-changes.md. Never a one-off SQL call from a service, job, controller or start-up code.'

# True for a src/ C# file that is neither a migration nor a repository.
is_plain_source() {
  echo "$1" | grep -qE '(^|[/\\])src[/\\].*\.cs$' \
    && ! echo "$1" | grep -qE '([/\\])Migrations[/\\]|([/\\])Repositories[/\\]|Repository\.cs$'
}

# True when a blob runs raw data-mutating SQL through EF: an ExecuteSql*/SqlQuery*
# call AND a word-bounded UPDATE/INSERT/DELETE somewhere in the blob. Same
# conservative bias as is_data_migration.
is_raw_dml() {
  printf '%s' "$1" | grep -qE '\b(ExecuteSql|SqlQuery)[A-Za-z]*\s*[<(]' \
    && printf '%s' "$1" | grep -qiE '\b(UPDATE|INSERT|DELETE)\b'
}

deny() {
  jq -nc --arg r "$1" '{hookSpecificOutput:{hookEventName:"PreToolUse",permissionDecision:"deny",permissionDecisionReason:$r}}'
  exit 0
}

case "$TOOL" in
  Write|Edit|MultiEdit)
    FILE=$(echo "$INPUT" | jq -r '.tool_input.file_path // ""')

    # Only C# files inside a Migrations/ directory (handles / and \ separators), or plain source files.
    if echo "$FILE" | grep -qE '([/\\])Migrations[/\\].*\.cs$'; then
      KIND=migration
    elif is_plain_source "$FILE"; then
      KIND=source
    else
      exit 0
    fi

    # New text this call would introduce: Write -> content; Edit -> new_string;
    # MultiEdit -> edits[].new_string.
    NEW=$(echo "$INPUT" | jq -r '[.tool_input.content, .tool_input.new_string, (.tool_input.edits[]?.new_string)] | map(select(. != null)) | join("\n")')

    # Edit/MultiEdit carry only a fragment, so the Sql( call and the DML keyword
    # can be split across the existing file and the edit — e.g. add an empty
    # Sql("") in one edit, then fill it with UPDATE in a second whose new_string
    # no longer mentions Sql(. Fold in the on-disk file so that split cannot slip
    # through. The pre-edit file over-approximates the post-edit result (an edit
    # only adds tokens to this scan, never hides one), so there are no false
    # negatives. Write replaces the whole file, so its content is self-complete.
    EXISTING=""
    if [ "$TOOL" != "Write" ]; then
      FILE_FS=$(printf '%s' "$FILE" | tr '\\' '/')
      if [ -f "$FILE_FS" ]; then
        EXISTING=$(cat "$FILE_FS")
      fi
    fi
    CONTENT=$(printf '%s\n%s' "$EXISTING" "$NEW")

    if [ "$KIND" = source ]; then
      is_raw_dml "$CONTENT" || exit 0
      deny "BLOCKED (hard rule, no bypass): this writes raw data-mutating SQL (ExecuteSql*/SqlQuery* with UPDATE/INSERT/DELETE) outside a repository. $RAW_GUIDANCE"
    fi

    is_data_migration "$CONTENT" || exit 0
    deny "BLOCKED (hard rule, no bypass): this writes an EF *data* migration — a migrationBuilder.Sql(...) containing UPDATE/INSERT/DELETE in a Migrations/*.cs file. $GUIDANCE"
    ;;

  Bash)
    CMD=$(echo "$INPUT" | jq -r '.tool_input.command // ""')

    # Backstop for non-Write authoring paths: gate the commit, where the content
    # to be shipped is final regardless of how it was produced. (Optional `-C
    # <path>` is honoured because the permission allowlist permits `git -C`.)
    echo "$CMD" | grep -qE '\bgit([[:space:]]+-C[[:space:]]+[^[:space:]]+)?[[:space:]]+commit\b' || exit 0

    # -a/-am/--all commits tracked working-tree edits → diff HEAD + read worktree;
    # a plain commit ships only the index → diff --cached + read the staged blob.
    # (Mirrors .claude/razor-lint-hook.sh's mode selection.)
    if echo "$CMD" | grep -qE '(\s-[a-zA-Z]*a[a-zA-Z]*(\s|$|"))|(\s--all(\s|=|$|"))'; then
      files=$(git diff HEAD --name-only --diff-filter=d 2>/dev/null | grep -E '\.cs$' || true)
      staged=0
    else
      files=$(git diff --cached --name-only --diff-filter=d 2>/dev/null | grep -E '\.cs$' || true)
      staged=1
    fi
    [ -n "$files" ] || exit 0

    hits=""
    raw_hits=""
    while IFS= read -r f; do
      [ -n "$f" ] || continue
      if echo "$f" | grep -qE '(^|/)Migrations/.*\.cs$'; then
        kind=migration
      elif is_plain_source "$f"; then
        kind=source
      else
        continue
      fi
      # A merge commit absorbs the other parent's already-reviewed migrations. A staged
      # blob byte-identical to MERGE_HEAD's copy was authored (and hook-gated) on the
      # side being merged, not here — skip it. Without this, every branch that merges a
      # main containing a DML-bearing baseline (e.g. Consent's BaselineLegal) is blocked
      # once at the merge commit despite authoring nothing (PR #1272, 2026-08-12).
      if [ "$staged" -eq 1 ] && git rev-parse -q --verify MERGE_HEAD >/dev/null 2>&1 \
         && [ -n "$(git rev-parse ":$f" 2>/dev/null)" ] \
         && [ "$(git rev-parse ":$f" 2>/dev/null)" = "$(git rev-parse "MERGE_HEAD:$f" 2>/dev/null)" ]; then
        continue
      fi
      if [ "$staged" -eq 1 ]; then
        body=$(git show ":$f" 2>/dev/null || true)
      else
        body=$(cat "$f" 2>/dev/null || true)
      fi
      if [ "$kind" = migration ] && is_data_migration "$body"; then
        hits="$hits $f"
      elif [ "$kind" = source ] && is_raw_dml "$body"; then
        raw_hits="$raw_hits $f"
      fi
    done <<< "$files"

    if [ -n "$raw_hits" ]; then
      deny "BLOCKED (hard rule, no bypass): this commit would ship raw data-mutating SQL outside a repository —$raw_hits calls ExecuteSql*/SqlQuery* with UPDATE/INSERT/DELETE. $RAW_GUIDANCE"
    fi
    [ -n "$hits" ] || exit 0

    deny "BLOCKED (hard rule, no bypass): this commit would ship an EF *data* migration —$hits contains a migrationBuilder.Sql(...) with UPDATE/INSERT/DELETE. $GUIDANCE"
    ;;

  *)
    exit 0
    ;;
esac
