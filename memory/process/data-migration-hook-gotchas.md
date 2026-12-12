---
name: data-migration-hook-gotchas
description: "Check `block-data-migration-hook.sh` in the main checkout for trigger DDL, merged migrations and raw data SQL outside repositories. Report false positives."
---

`.claude/block-data-migration-hook.sh`, referenced from `settings.json`, has these gotchas worth knowing before assuming a block is a real violation:

1. Check the configured hook path and `CLAUDE_PROJECT_DIR`. A worktree cwd alone doesn't identify the executing copy.
2. Trigger DDL such as `CREATE TRIGGER ... BEFORE UPDATE ON` can match the data-write check. Inspect the complete migration and the generated pair. Explain the effect of every statement.
3. A merge can bring in migrations already on main. With a verified base, `git diff --cached --quiet origin/main -- '*Migrations*'` returning 0 means matching staged paths agree. A 1 means inspect the diff, which cannot by itself establish authorship. Other statuses indicate errors.
4. The hook also checks data SQL outside repositories in ordinary source. Follow [[no-data-backfills]] and inspect the service and repository boundary.

**How to apply:** leave the check in place. Stop and report the matched file, staged diff, verified base and expected effect. A suspected false positive needs a separately reviewed checker correction and regression fixture. Rerun the check and migration review before committing.

Related: [[no-manual-db-writes]], [[no-data-backfills]].
