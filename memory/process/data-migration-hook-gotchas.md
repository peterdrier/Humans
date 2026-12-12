---
name: data-migration-hook-gotchas
description: "`block-data-migration-hook.sh` always executes from the MAIN checkout regardless of Bash cwd, false-positives on trigger DDL and merge commits absorbing main's migrations, and also blocks raw data SQL outside repositories."
---

`.claude/block-data-migration-hook.sh`, referenced from `settings.json`, has these gotchas worth knowing before assuming a block is a real violation:

1. **The executing copy is always the MAIN checkout's** — `$CLAUDE_PROJECT_DIR` resolves to the main checkout even when the Bash cwd is a worktree. Stubbing a worktree copy does nothing.
2. **It false-positives on plpgsql trigger DDL.** It trips on `migrationBuilder.Sql(` plus any word-bounded UPDATE/INSERT/DELETE, and `CREATE TRIGGER ... BEFORE UPDATE ON` / `TG_OP = 'UPDATE'` can't be written without those words. The `consent_records` and `audit_log_entries` immutability-trigger migrations hit this every time — their SQL *blocks* writes, it performs none.
3. **It false-positives on merge commits that absorb main's migrations.** It diffs `--cached` with no provenance check, so a branch merging a main that contains a legitimate data-touching migration file gets blocked once, even though nothing on the branch authored the file. Confirm with `git diff --cached --quiet origin/main -- '*Migrations*'` and check the exit status (`echo $?`): 0 means every staged migration is byte-identical to main; 1 means the branch authored a real change and the block stands.
4. **It also blocks raw data SQL in plain source.** An `ExecuteSql*`/`SqlQuery*` call carrying UPDATE/INSERT/DELETE in a `src` file that is not a repository or a migration is denied: a data move belongs in a `Handover` registration or behind a service ([[no-data-backfills]]).
5. **Claude cannot stub the hook itself** — the permission classifier blocks overwriting it. Peter has to run the override himself.

**How to apply:** verify it's a false positive first (case 2 or 3 above, with the `--cached` diff as evidence), then ask Peter to temporarily neutralize the main checkout's copy via `!` (Git Bash syntax, forward slashes — a backslash path silently creates a junk file in cwd), commit without staging the hook, then restore your worktree's copy with `git checkout -- .claude/block-data-migration-hook.sh`. Peter restores the main checkout's copy himself — never touch it ([[always-use-worktree]]).

Related: [[no-manual-db-writes]], [[no-data-backfills]].
