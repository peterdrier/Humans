#!/usr/bin/env bash
#
# Daily unattended Codex tech-debt runner.
#
# Runs a native Codex goal against a DEDICATED clone of this repo (never a
# human's working checkout), gates the result on build+test, and opens a PR
# only when there is something real and green to review.
#
# Scheduler-agnostic: this script does not know or care whether it was
# invoked by systemd, cron, or a human. See .codex/cron/README.md for the
# systemd timer that drives it in this repo.
#
# Every machine-specific value lives in the CONFIG block below, and every one
# of them can be overridden by .codex/cron/debt-runner.env (gitignored) next
# to this script, or by the calling environment. Nothing here hardcodes a
# particular machine's paths.
#
# NOTE ON SELF-MODIFICATION: this script lives inside the dedicated clone it
# refreshes (WORK_DIR), so a run rewrites its own file on disk mid-execution
# (git fetch/reset/clean). To make that safe, the entire script body is
# wrapped in main() below and invoked only as the very last line. Bash parses
# a function body fully — up to its closing brace — before executing
# anything in it, so by the time main() runs, this whole script is already
# parsed into memory; the destructive git operations inside main() cannot
# corrupt execution of the copy already running. Do not move code outside
# main() unless it truly must run before the file could change.

set -euo pipefail

# Is codex signed in? Prefer asking codex itself; fall back to the stored
# credential when this CLI version has no `login status` subcommand.
codex_auth_ok() {
  if codex login status >/dev/null 2>&1; then
    return 0
  fi
  # `login status` may not exist on this version — distinguish "no such
  # subcommand" from "genuinely signed out" by looking at what it printed.
  #
  # Capture the output first rather than piping straight into grep. Under
  # `set -o pipefail` the pipeline takes the non-zero exit of a signed-out
  # `codex login status`, which masks grep's successful match and skips the
  # `return 1` below — leaving a stale auth.json to report a signed-out CLI
  # as authenticated. That is exactly the "broken runner looks healthy"
  # failure this preflight exists to catch.
  local status_output
  status_output="$(codex login status 2>&1 || true)"
  if codex login --help >/dev/null 2>&1 && grep -qi "not logged in\|signed out" <<<"$status_output"; then
    return 1
  fi
  [[ -s "${CODEX_HOME:-$HOME/.codex}/auth.json" ]]
}

# App-server events can contain megabytes on a single JSON line. Keep the full
# log on disk; prompts and PRs get only bounded, human-readable diagnostics.
log_excerpt() {
  python3 - "$1" <<'PYTHON'
from collections import deque
from pathlib import Path
import sys

lines = deque(maxlen=160)
with Path(sys.argv[1]).open(errors="replace") as log:
    for line in log:
        if line.lstrip().startswith('{'):
            continue
        if len(line) > 2048:
            line = line[:1024] + " … [line shortened] … " + line[-1024:]
        lines.append(line)
excerpt = "".join(lines).encode("utf-8")
if len(excerpt) > 24000:
    excerpt = b"[Earlier diagnostics omitted; full output remains in the runner log]\n" + excerpt[-23000:]
sys.stdout.write(excerpt.decode("utf-8", errors="replace"))
PYTHON
}

# Give Codex one bounded repair pass when the final gate catches a regression
# left by the main sweep. The repair prompt is deliberately separate from the
# debt prompt: it may only make the current branch build/test green, commit
# that repair, and stop. Returning non-zero keeps the normal fail-closed path.
run_gate_repair() {
  local failure_kind="$1" work_dir="$2" log_dir="$3" log_file="$4" run_date="$5"
  local branch="$6" codex_model="$7" codex_effort="$8" dangerous="$9" repair_seconds="${10}"
  local repair_prompt="$log_dir/repair-prompt-$run_date.md"
  local repair_message="$log_dir/repair-message-$run_date.md"
  local repair_started repair_deadline repair_exit=0 current_branch

  repair_started="$(date -u +%s)"
  repair_deadline=$(( repair_started + repair_seconds ))
  {
    echo "# Final gate repair"
    echo
    echo "The scheduled Humans tech-debt sweep has already completed its work window."
    echo "The $failure_kind gate failed afterward. Repair only this failure on the current branch."
    echo "Do not start new debt work, switch branches, reset commits, or leave uncommitted changes."
    echo "Inspect the failure excerpt below, make the smallest correct production/tooling fix,"
    echo "run focused verification, commit the repair, and finish with a concise report."
    echo
    echo "Expected branch: $branch"
    echo
    echo "## Failure excerpt"
    log_excerpt "$log_file"
  } >"$repair_prompt"
  rm -f "$repair_message"
  log "starting bounded Codex gate-repair pass for $failure_kind (deadline $repair_deadline)"
  export WORK_DIR="$work_dir" CODEX_MODEL="$codex_model" CODEX_EFFORT="$codex_effort" CODEX_DANGEROUS="$dangerous"
  python3 "$script_dir/run-goal.py" "$repair_prompt" "$repair_message" "$repair_deadline" repair \
    >>"$log_file" 2>&1 || repair_exit=$?
  if (( repair_exit != 0 )); then
    log "gate-repair Codex session failed (exit $repair_exit)"
    return 1
  fi
  current_branch="$(git rev-parse --abbrev-ref HEAD)"
  if [[ "$current_branch" != "$branch" ]]; then
    log "gate-repair changed branches to '$current_branch' — refusing to continue"
    return 1
  fi
  if [[ -n "$(git status --porcelain)" ]]; then
    log "gate-repair left uncommitted changes — refusing to continue"
    return 1
  fi
  if [[ ! -s "$repair_message" ]]; then
    log "gate-repair produced no final report — refusing to continue"
    return 1
  fi
  return 0
}

main() {
  # ============================================================
  # CONFIG — every machine-specific value, sourced from
  # debt-runner.env if present, then defaulted. Override via env
  # file, not by editing this script.
  # ============================================================
  local script_dir
  local requested_time_budget="${TIME_BUDGET-}" requested_quota_override="${IGNORE_QUOTA_CUTOFF-}"
  script_dir="$(dirname -- "$(readlink -f -- "${BASH_SOURCE[0]}")")"
  local env_file="$script_dir/debt-runner.env"
  if [[ -f "$env_file" ]]; then
    set -a
    # shellcheck source=/dev/null
    source "$env_file"
    set +a
  fi

  REPO_URL="${REPO_URL:-}"                                    # git remote to clone/push, e.g. git@github.com:peterdrier/Humans.git
  WORK_DIR="${WORK_DIR:-$HOME/.humans-debt-runner/clone}"      # DEDICATED clone. Never Peter's working checkout.
  # Per-run time/quota overrides take precedence over the saved environment file.
  TIME_BUDGET="${requested_time_budget:-${TIME_BUDGET:-12h}}"
  IGNORE_QUOTA_CUTOFF="${requested_quota_override:-${IGNORE_QUOTA_CUTOFF:-0}}"
  export IGNORE_QUOTA_CUTOFF
  # Pinned rather than left to inherit the interactive `codex` config, so
  # changing Peter's own day-to-day model/effort preference doesn't silently
  # change what the nightly job runs.
  CODEX_MODEL="${CODEX_MODEL:-gpt-6.1-sol}"
  CODEX_EFFORT="${CODEX_EFFORT:-medium}"
  LOG_DIR="${LOG_DIR:-$HOME/.humans-debt-runner/logs}"         # must be outside WORK_DIR (git clean would wipe it)
  SPEND_SCRIPT="${SPEND_SCRIPT:-${CODEX_HOME:-$HOME/.codex}/skills/spend/scripts/spend.py}"
  BRANCH_PREFIX="${BRANCH_PREFIX:-codex/daily-debt}"           # branch = $BRANCH_PREFIX/YYYY-MM-DD
  GH_BASE_BRANCH="${GH_BASE_BRANCH:-main}"                     # base branch on origin
  CODEX_DANGEROUS="${CODEX_DANGEROUS:-1}"                      # 1 = dangerous mode on every turn, 0 = unattended workspace-write
  PUSH_RETRIES="${PUSH_RETRIES:-4}"                            # retries after the first push attempt, network failures only
  MAX_OPEN_AUTO_PRS="${MAX_OPEN_AUTO_PRS:-1}"                  # skip the night when this many of this runner's PRs are already open
  LOG_RETENTION_DAYS="${LOG_RETENTION_DAYS:-30}"
  GATE_REPAIR_ATTEMPTS="${GATE_REPAIR_ATTEMPTS:-2}"            # cap on TOTAL Codex repair passes across the build and test gates
  GATE_REPAIR_BUDGET="${GATE_REPAIR_BUDGET:-15m}"              # work window for each repair pass
  # Nightly reforge surface-score target (debt-ladder.md rung 14); score-target.py reads the exported ones.
  SCORE_TARGET_PERCENT="${SCORE_TARGET_PERCENT:-0.25}"         # target drop, % of the run's start total; 0 = no target
  SCORE_CEILING_PERCENT="${SCORE_CEILING_PERCENT:-0.5}"        # most that score-motivated commits may move in one night
  SCORE_SMELL_FLOOR="${SCORE_SMELL_FLOOR:-750}"                # smell-rule points below which the target switches itself off
  REFORGE_BIN="${REFORGE_BIN:-reforge}"                        # dotnet tool install --global reforge
  export SCORE_TARGET_PERCENT SCORE_CEILING_PERCENT SCORE_SMELL_FLOOR REFORGE_BIN
  SCORE_TIMEOUT="${SCORE_TIMEOUT:-30m}"                        # one deadline for a whole scoring run: server stop, restore, score
  # Applies to the wrapper and dotnet test commands launched by Codex.
  # Integration tests are outside nightly runs and manual runner trials.
  export VSTestTestCaseFilter='FullyQualifiedName!~Humans.Integration.Tests'
  readonly CLONE_MARKER_NAME=".codex-runner-clone"
  readonly ENV_FILE_REL_PATH=".codex/cron/debt-runner.env"     # excluded from `git clean` inside WORK_DIR

  # ---- run state, deliberately global, not local ------------------------
  # Every exit has to leave a SUMMARY line, including the ones nobody wrote
  # a branch for: a `set -e` abort on a failed fetch/reset/sed, or a signal.
  # A nightly that dies silently reads in the log exactly like a night with
  # nothing to do. The EXIT trap below is what covers those, and it cannot
  # see main()'s locals: `set -e` pops this function's frame *before* the
  # trap runs, so as locals these would all be unset by the time the trap
  # needs them — the silent-failure case would stay silent. Globals outlive
  # the frame, so the trap reports the real reason. Verified against a
  # failing `git fetch`.
  run_date="$(date -u +%F)"
  local run_started
  run_started="$(date -u +%s)"
  exit_reason="unknown"
  summary_written=0
  commits_made=0
  build_result="skipped"
  test_result="skipped"
  pr_url="none"
  trap 'exit_rc=$?; if (( summary_written == 0 )); then
          write_summary "$run_date" "${exit_reason:-unknown}:unexpected-exit-$exit_rc" \
            "$commits_made" "$build_result" "$test_result" "$pr_url"
        fi' EXIT

  local log_file="$LOG_DIR/debt-$run_date.log"
  LOG_FILE="$log_file" # used by log()/die() below
  local run_report="" worker_reason=""

  mkdir -p "$LOG_DIR"

  local budget_seconds
  if ! budget_seconds="$(parse_seconds "$TIME_BUDGET")"; then
    exit_reason="invalid-time-budget"
    die "TIME_BUDGET must be a positive integer with optional s/m/h/d suffix"
  fi
  if (( budget_seconds > 43200 )); then
    exit_reason="invalid-time-budget"
    die "TIME_BUDGET cannot exceed 12h"
  fi
  if [[ "$IGNORE_QUOTA_CUTOFF" != 0 && "$IGNORE_QUOTA_CUTOFF" != 1 ]]; then
    exit_reason="invalid-quota-override"
    die "IGNORE_QUOTA_CUTOFF must be 0 or 1"
  fi
  if [[ ! "$GATE_REPAIR_ATTEMPTS" =~ ^[0-9]+$ ]]; then
    exit_reason="invalid-gate-repair-attempts"
    die "GATE_REPAIR_ATTEMPTS must be a non-negative integer"
  fi
  local gate_repair_seconds
  if ! gate_repair_seconds="$(parse_seconds "$GATE_REPAIR_BUDGET")"; then
    exit_reason="invalid-gate-repair-budget"
    die "GATE_REPAIR_BUDGET must be a positive integer with optional s/m/h/d suffix"
  fi

  # ---- single-instance lock ----------------------------------------------
  local lock_file="$LOG_DIR/.run.lock"
  exec {lock_fd}>"$lock_file"
  if ! flock -n "$lock_fd"; then
    exit_reason="lock-held"
    log "another run is already in progress ($lock_file) — exiting"
    write_summary "$run_date" "$exit_reason" "$commits_made" "$build_result" "$test_result" "$pr_url"
    exit 0
  fi

  prune_old_logs

  # ---- preflight: log exactly which binaries will run tonight ------------
  # The PATH regression that motivated this (a stale system codex shadowing
  # the current user-local one) was invisible because nothing logged which
  # binary actually ran. Log resolved path + version for every tool this
  # script depends on, so a future PATH regression shows up in the log
  # instead of silently running the wrong binary.
  for tool in codex dotnet git gh "$REFORGE_BIN"; do
    local tool_path tool_version
    tool_path="$(command -v "$tool" 2>/dev/null || echo "NOT FOUND")"
    tool_version="$("$tool" --version 2>&1 | head -n1 || true)"
    log "tool: $tool -> $tool_path ($tool_version)"
  done
  # Reforge is the one optional tool: without it the night runs ledger-only and
  # the PR says the score was not measured. It is last in the loop above, so
  # `tool_version` still holds its answer.
  local reforge_version="unknown"
  if command -v "$REFORGE_BIN" >/dev/null 2>&1; then
    reforge_version="${tool_version%%+*}"
  fi

  # ---- preflight: fail fast, before spending any money -------------------
  if ! command -v codex >/dev/null 2>&1; then
    exit_reason="preflight-failed-no-codex"
    log "ERROR: 'codex' not found on PATH — cannot run"
    write_summary "$run_date" "$exit_reason" "$commits_made" "$build_result" "$test_result" "$pr_url"
    exit 1
  fi
  # We run on Codex plan quota via a ChatGPT sign-in, not an API key. That
  # credential is stored on disk by `codex login` and can expire, and a
  # refresh needs an interactive login that a 06:00 timer cannot perform.
  # So check it here: a stale credential must cost a log line, not the window.
  if ! codex_auth_ok >>"$log_file" 2>&1; then
    exit_reason="preflight-failed-codex-auth"
    log "ERROR: codex is not signed in (or the saved credential has expired)."
    log "       Run 'codex login' as $(id -un) on this machine, then re-run."
    write_summary "$run_date" "$exit_reason" "$commits_made" "$build_result" "$test_result" "$pr_url"
    exit 1
  fi
  if ! gh auth status >>"$log_file" 2>&1; then
    exit_reason="preflight-failed-gh-auth"
    log "ERROR: 'gh auth status' failed — gh is not authenticated on this machine. See $log_file"
    write_summary "$run_date" "$exit_reason" "$commits_made" "$build_result" "$test_result" "$pr_url"
    exit 1
  fi
  if [[ -z "$REPO_URL" ]]; then
    exit_reason="preflight-failed-no-repo-url"
    log "ERROR: REPO_URL is not configured — set it in $env_file"
    write_summary "$run_date" "$exit_reason" "$commits_made" "$build_result" "$test_result" "$pr_url"
    exit 1
  fi
  log "preflight ok: codex on PATH and signed in, gh authenticated"

  # owner/repo for every `gh` call that takes --repo — this repo has two
  # remotes (origin=peterdrier/Humans, upstream=nobodies-collective/Humans)
  # with overlapping issue/PR numbers, so a bare `gh` call can resolve
  # against the wrong one (memory/process/cross-repo-pr-push-target.md,
  # memory/process/issue-refs-qualified.md).
  local gh_repo
  gh_repo="$(printf '%s' "$REPO_URL" | sed -E 's#^(https://github\.com/|git@github\.com:)##; s#\.git$##')"

  # ---- assert this is a dedicated, disposable clone ----------------------
  if [[ ! -d "$WORK_DIR/.git" ]]; then
    exit_reason="work-dir-not-a-git-checkout"
    die "WORK_DIR ($WORK_DIR) is not a git checkout. Run the one-time setup in .codex/cron/README.md first."
  fi
  if [[ ! -f "$WORK_DIR/$CLONE_MARKER_NAME" ]]; then
    exit_reason="work-dir-missing-clone-marker"
    die "WORK_DIR ($WORK_DIR) has no $CLONE_MARKER_NAME marker — refusing to run destructive git operations on it. This must be a dedicated clone made for this runner, never a human's working checkout. See .codex/cron/README.md's one-time setup."
  fi

  # ---- from here on, the shell IS in the clone ---------------------------
  # This is the only directory change in the script, and it happens the
  # moment the checks above prove this clone is ours to work in. Everything
  # after it — git, dotnet, gh — runs plain, from here. No `git -C`, no
  # `(cd ... && ...)` subshell: one working directory, established once, so
  # git, the build and any file the script touches can never disagree about
  # where they are. Paths that must point outside the clone (LOG_DIR, the
  # evidence directory, the run report) are absolute for that reason.
  cd "$WORK_DIR"

  # ---- preserve evidence of an unfinished/failed previous run ------------
  # A dirty tree here means the previous run was interrupted (SIGKILLed
  # mid-write, crashed) before it could clean up after itself. Save what it
  # left before the hard reset below destroys it, so a failure can still be
  # diagnosed after the fact.
  if [[ -n "$(git status --porcelain 2>/dev/null)" ]]; then
    local prev_branch
    prev_branch="$(git rev-parse --abbrev-ref HEAD 2>/dev/null || echo unknown)"
    local evidence_dir="$LOG_DIR/evidence-$run_date-$(date -u +%H%M%S)"
    mkdir -p "$evidence_dir"
    log "previous run left a dirty tree on branch '$prev_branch' — saving evidence to $evidence_dir before reset"
    {
      echo "branch: $prev_branch"
      echo "saved: $(date -u +%Y-%m-%dT%H:%M:%SZ)"
    } >"$evidence_dir/info.txt"
    git status --porcelain >"$evidence_dir/status.txt" 2>/dev/null || true
    git diff >"$evidence_dir/uncommitted.diff" 2>/dev/null || true
    # Copy untracked files out bodily. Both captures around this line are
    # tracked-files-only — `git diff` by definition, and `git stash create`
    # has no untracked mode — while the `git clean -fdx` below deletes every
    # untracked file there is. A brand-new file the interrupted run had just
    # written is exactly the evidence worth having, and a filename in
    # status.txt is not recovery. --exclude-standard skips ignored paths, so
    # this saves real work and not bin/obj or the env file.
    mkdir -p "$evidence_dir/untracked"
    git ls-files --others --exclude-standard -z \
      | xargs -0 -r cp --parents -t "$evidence_dir/untracked" 2>>"$log_file" || true
    local stash_sha
    stash_sha="$(git stash create 2>/dev/null || true)"
    if [[ -n "$stash_sha" ]]; then
      echo "$stash_sha" >"$evidence_dir/stash-sha.txt"
      log "uncommitted work also saved as loose commit $stash_sha (not attached to any ref/stash-list entry)"
    fi
  fi

  # ---- refresh the dedicated clone ----------------------------------------
  # Reset/clean the current branch first, before switching branches, so a
  # dirty tree can never make the checkout below fail.
  # Both cleans must spare the clone marker as well as the env file. The
  # marker is gitignored, and `-x` deletes ignored files, so without this the
  # first clean removes the very thing that authorizes cleaning. It is only
  # re-touched after the fetch/checkout below, so any transient network
  # failure in between exits under `set -e` with the marker gone — and every
  # later run then dies at the marker preflight, permanently, until a human
  # recreates the file by hand. A blip must not brick the nightly.
  log "refreshing $WORK_DIR from origin/$GH_BASE_BRANCH"
  git remote set-url origin "$REPO_URL"
  git reset --quiet --hard
  git clean -fdx --quiet -e "$ENV_FILE_REL_PATH" -e "$CLONE_MARKER_NAME"
  git fetch --quiet origin "$GH_BASE_BRANCH" >>"$log_file" 2>&1
  git checkout --quiet "$GH_BASE_BRANCH" 2>/dev/null \
    || git checkout --quiet -b "$GH_BASE_BRANCH" "origin/$GH_BASE_BRANCH"
  git reset --quiet --hard "origin/$GH_BASE_BRANCH"
  git clean -fdx --quiet -e "$ENV_FILE_REL_PATH" -e "$CLONE_MARKER_NAME"
  touch "$CLONE_MARKER_NAME"

  local prompt_file="$script_dir/../prompts/daily-debt.md"
  if [[ ! -f "$prompt_file" ]]; then
    exit_reason="prompt-file-missing"
    die "prompt file missing after refresh: $prompt_file"
  fi

  # ---- branch: one per calendar day ---------------------------------------
  local branch="$BRANCH_PREFIX/$run_date"
  # Keep the cumulative report outside WORK_DIR. Publication also requires
  # the wrapper's write-once validation record for this exact report and head.
  local last_message_file="$LOG_DIR/last-message-$run_date.md"
  export DEBT_SESSION_MANIFEST="$LOG_DIR/sessions-$run_date.jsonl"
  local remote_slot remote_head
  if remote_slot="$(git ls-remote --exit-code --heads origin "refs/heads/$branch")"; then
    remote_head="${remote_slot%%$'\t'*}"
    # Branch already pushed today. If a PR exists for it in ANY state, today's
    # work is done — a PR Peter closed or merged during the day is finished
    # work, not missing work, and `--state open` alone would have a same-day
    # rerun open a second PR for the same branch. If there is no PR at all
    # (a prior run pushed but `gh pr create` failed), the work is invisible
    # until one exists — open it now instead of silently skipping every
    # remaining run today.
    local existing_pr
    existing_pr="$(gh pr list --repo "$gh_repo" --head "$branch" --state all --json url,state --jq '.[0] | select(.url) | "\(.state) \(.url)"' 2>>"$log_file")"
    if [[ -n "$existing_pr" ]]; then
      exit_reason="skip-already-ran-today"
      log "branch $branch already exists on origin with a PR ($existing_pr) — a run already completed today; skipping"
      write_summary "$run_date" "$exit_reason" "$commits_made" "$build_result" "$test_result" "$pr_url"
      exit 0
    fi
    local retry_draft metadata draft_reason publishing_run
    metadata="$(debt_evidence read "$remote_head" "$last_message_file" "$gh_repo" "$branch" "$GH_BASE_BRANCH")" \
      || die "missing or inconsistent publication evidence for $branch at $remote_head; no PR opened"
    IFS='|' read -r build_result test_result draft_reason publishing_run <<<"$metadata"
    retry_draft=true
    if [[ "$draft_reason" == ready ]]; then retry_draft=false; fi
    run_report="$(cat "$last_message_file")"
    log "retry for $remote_head from run $publishing_run ($draft_reason)"
    if pr_url="$(open_pr_for_branch "$branch" "$GH_BASE_BRANCH" "$run_date" "$log_file" "$run_report" "$gh_repo" "$retry_draft" "$remote_head" "$publishing_run" "$draft_reason")"; then
      exit_reason="pushed"
      log "opened PR for pre-existing branch: $pr_url"
      post_spend_comment "$pr_url" "$gh_repo" "$run_date" "$log_file"
    else
      exit_reason="pr-create-failed"
      pr_url="none"
      log "ERROR: gh pr create failed for pre-existing branch $branch. See $log_file"
      write_summary "$run_date" "$exit_reason" "$commits_made" "$build_result" "$test_result" "$pr_url"
      exit 1
    fi
    write_summary "$run_date" "$exit_reason" "$commits_made" "$build_result" "$test_result" "$pr_url"
    exit 0
  elif [[ $? -ne 2 ]]; then
    die "could not establish remote branch state"
  fi
  # ---- don't outrun the reviewer -----------------------------------------
  # Every run edits the same ledger files — bumping `next_id` in
  # docs/architecture/debt-ledger.yml and the per-section debt.yml, flipping
  # rows to closed. Two runs doing that from the same base conflict on the
  # counter alone, before any code is involved, and the second one re-reads a
  # ledger that still shows day one's work as open, so the ladder hands it
  # the same rung again. Capping the open PRs makes both impossible by
  # construction rather than merely unlikely, which is the property this
  # needs while running unattended: queue depth never exceeds the cap, and
  # the pipeline produces work at exactly the rate Peter merges it. Idling
  # while a PR waits is the intended behaviour — one unreviewed PR is a
  # better state to be in than a week of conflicting ones.
  local open_auto_prs
  if ! open_auto_prs="$(BRANCH_PREFIX="$BRANCH_PREFIX" gh pr list --repo "$gh_repo" \
      --state open --limit 100 --json headRefName,number,url \
      --jq '.[] | select(.headRefName | startswith(env.BRANCH_PREFIX + "/")) | "#\(.number) \(.url)"' \
      2>>"$log_file")"; then
    # Fail closed. An empty answer from a failed `gh` is indistinguishable
    # from "nothing is open", and guessing wrong here opens the second PR
    # this whole check exists to prevent.
    exit_reason="open-pr-check-failed"
    die "could not list this runner's open PRs on $gh_repo — refusing to run rather than risk a second concurrent debt PR. See $log_file"
  fi
  local open_auto_count
  open_auto_count="$(grep -c . <<<"$open_auto_prs" || true)"
  if (( open_auto_count >= MAX_OPEN_AUTO_PRS )); then
    exit_reason="skip-open-auto-pr"
    log "$open_auto_count of this runner's PRs still open (cap $MAX_OPEN_AUTO_PRS), nothing merged since the last run — skipping: $(tr '\n' ' ' <<<"$open_auto_prs")"
    write_summary "$run_date" "$exit_reason" "$commits_made" "$build_result" "$test_result" "$pr_url"
    exit 0
  fi

  git checkout --quiet -B "$branch" "origin/$GH_BASE_BRANCH"
  log "working on branch $branch"

  # ---- surface score at the base commit ------------------------------------
  # Measured before the work window opens, so it costs the worker no time. The
  # same tree is scored again after the gate: same base before and after, so
  # feature growth on main never counts against the run.
  local score_start="$LOG_DIR/score-start-$run_date.json" score_start_sum="" score_brief
  if measure_score "$score_start" "" "$log_file" \
      && score_brief="$(python3 "$script_dir/score-target.py" brief "$score_start" "$reforge_version" 2>>"$log_file")"; then
    # The worker can write to LOG_DIR; the end report refuses a start score that changed.
    score_start_sum="$(sha256sum <"$score_start")"
  else
    rm -f "$score_start"
    score_brief="## Tonight's score target

Off tonight: the wrapper could not measure the surface score. Skip rung 14."
    log "WARNING: no score target tonight; see $log_file"
  fi

  # ---- run Codex with a persistent timed goal -------------------------------------
  local head_before
  head_before="$(git rev-parse HEAD)"

  # The goal client saves the final report outside the checkout, keeping
  # runner evidence out of the tree being tested and pushed.
  : >"$DEBT_SESSION_MANIFEST"
  rm -f "$last_message_file"

  local work_started work_deadline
  work_started="$(date -u +%s)"
  work_deadline=$(( work_started + budget_seconds ))
  local rendered_prompt_file="$LOG_DIR/prompt-$run_date.md"
  sed -e "s/__TIME_BUDGET__/$TIME_BUDGET/g" \
    -e "s/__WORK_STARTED_UTC__/$(date -u -d "@$work_started" +%FT%TZ)/g" \
    -e "s/__WORK_DEADLINE_UTC__/$(date -u -d "@$work_deadline" +%FT%TZ)/g" \
    -e "s/__WORK_DEADLINE_EPOCH__/$work_deadline/g" \
    "$prompt_file" >"$rendered_prompt_file"
  printf '\n%s\n' "$score_brief" >>"$rendered_prompt_file"
  prompt_file="$rendered_prompt_file"

  log "starting one Codex session, work deadline $work_deadline, dangerous mode $CODEX_DANGEROUS"
  export WORK_DIR CODEX_MODEL CODEX_EFFORT CODEX_DANGEROUS
  local codex_exit=0
  : >"$last_message_file"
  printf '{"reason":"Goal client stopped without diagnostic details"}\n' >"$last_message_file.status.json"
  python3 "$script_dir/run-goal.py" "$prompt_file" "$last_message_file" "$work_deadline" \
    >>"$log_file" 2>&1 || codex_exit=$?
  if [[ -f "$last_message_file.status.json" ]]; then
    worker_reason="$(python3 -c 'import json, sys; print(json.load(open(sys.argv[1]))["reason"])' "$last_message_file.status.json")"
    log "Worker outcome: $worker_reason"
  else
    worker_reason="Goal client exited with status $codex_exit without diagnostic details; see $log_file"
    log "Worker outcome: $worker_reason"
  fi
  commits_made="$(git rev-list --count "$head_before..HEAD")"
  local goal_blocked=false
  if (( codex_exit == 4 )); then
    log "Worker reports the ledger drained"
    if (( commits_made == 0 )); then
      exit_reason="drained"
      write_summary "$run_date" "$exit_reason" "$commits_made" "$build_result" "$test_result" "$pr_url"
      return 0
    fi
  elif (( codex_exit == 2 )); then
    goal_blocked=true
    log "Codex goal blocked; validating committed work for a draft PR"
  elif (( codex_exit == 3 )); then
    log "Quota guard stopped new work; validating any completed fixes"
    if (( commits_made == 0 )); then
      exit_reason="skip-quota"
      write_summary "$run_date" "$exit_reason" "$commits_made" "$build_result" "$test_result" "$pr_url"
      return 0
    fi
  elif (( codex_exit != 0 )); then
    exit_reason="codex-failed"
    die "Codex goal failed; preserving local work without publishing"
  fi
  if [[ "$goal_blocked" == false ]] && (( codex_exit != 3 && codex_exit != 4 && $(date -u +%s) < work_deadline )); then
    exit_reason="goal-ended-early"
    die "Goal returned before the work deadline"
  fi
  local work_elapsed=$(( $(date -u +%s) - work_started ))
  log "Codex worker stopped after $work_elapsed seconds (goal blocked: $goal_blocked)"

  # ---- refuse to gate or push from anywhere but the branch we hand over ----
  # The gate below tests whatever is checked out, but the push names
  # "$branch". Codex switching branches or checking out a worktree makes
  # those two different commits, and the runner would advertise a green
  # build for code it never compiled. The prompt forbids it; this catches it
  # regardless, before the 30-minute build/test rather than after.
  local current_branch
  current_branch="$(git rev-parse --abbrev-ref HEAD)"
  if [[ "$current_branch" != "$branch" ]]; then
    exit_reason="branch-changed-during-run"
    log "ERROR: expected to be on '$branch' after codex, but HEAD is on '$current_branch'."
    log "       The tested tree would not be the pushed commit — refusing to continue."
    write_summary "$run_date" "$exit_reason" "$commits_made" "$build_result" "$test_result" "$pr_url"
    exit 1
  fi

  local head_after
  head_after="$(git rev-parse HEAD)"

  # ---- refuse to test or push a tree that isn't what would be pushed --------
  # `git push` only ever sends committed history. An interrupted agent can
  # leave uncommitted changes in the working tree; testing
  # that tree and then pushing head_after would advertise a green gate for code
  # that was never actually tested. Check this before the substantive-change check below,
  # since a dirty tree can coexist with head_before == head_after too.
  if [[ -n "$(git status --porcelain)" ]]; then
    exit_reason="dirty-tree-after-codex"
    log "ERROR: working tree has uncommitted changes after codex exited (status $codex_exit)."
    log "       Refusing to build/test/push a tree that is not what would be pushed."
    write_summary "$run_date" "$exit_reason" "$commits_made" "$build_result" "$test_result" "$pr_url"
    exit 1
  fi

  # ---- capture codex's run report -----------------------------------------
  # Saved by the goal client outside WORK_DIR, not part of the tested tree.
  if [[ "$goal_blocked" == true ]]; then
    local worker_report
    worker_report="$(cat "$last_message_file")"
    {
      printf '## Automated goal warning\n\n'
      printf 'The Codex goal stopped blocked. This draft preserves committed work for review; the goal did not complete.\n\n'
      printf 'Reason: %s\n\n' "$worker_reason"
      printf 'Committed changes (from Git):\n\n'
      git log --reverse --format='- %h %s' "$head_before..$head_after"
      printf '\n%s\n' "$worker_report"
    } >"$last_message_file"
  fi
  run_report="$(cat "$last_message_file")"

  # Bookkeeping and test-only work are not production debt fixes.
  # Executable tooling under docs/scripts still counts.
  if ! has_substantive_changes "$head_before" "$head_after"; then
    if (( codex_exit == 4 )); then
      exit_reason="drained"
      log "Ledger drained with only bookkeeping commits; nothing to publish"
      write_summary "$run_date" "$exit_reason" "$commits_made" "$build_result" "$test_result" "$pr_url"
      return 0
    fi
    exit_reason="no-substantive-fixes"
    die "No substantive fixes; ledger/documentation/test-only changes cannot produce a debt PR"
  fi

  commits_made="$(git rev-list --count "$head_before..$head_after")"
  log "codex made $commits_made commit(s)"

  # ---- gate before pushing: build + test ----------------------------------
  local gate_repair_count=0 failure_kind
  while true; do
    log "running dotnet build Humans.slnx -v quiet -clp:ErrorsOnly"
    if dotnet build Humans.slnx -v quiet -clp:ErrorsOnly >>"$log_file" 2>&1; then
      build_result="pass"
      log "running dotnet test Humans.slnx -v quiet -clp:ErrorsOnly --filter $VSTestTestCaseFilter"
      if dotnet test Humans.slnx -v quiet -clp:ErrorsOnly --filter "$VSTestTestCaseFilter" >>"$log_file" 2>&1; then
        test_result="pass"
        break
      fi
      test_result="fail"
      failure_kind="test"
    else
      build_result="fail"
      test_result="skipped"
      failure_kind="build"
    fi

    if (( gate_repair_count >= GATE_REPAIR_ATTEMPTS )); then
      exit_reason="$failure_kind-failed"
      log "ERROR: $failure_kind failed after $gate_repair_count repair pass(es) — publishing a draft PR. See $log_file"
      publish_failed_gate_draft "$failure_kind" "$branch" "$GH_BASE_BRANCH" "$run_date" "$log_file" "$last_message_file" "$gh_repo" "$commits_made" "$build_result" "$test_result" "$work_elapsed"
    fi
    gate_repair_count=$(( gate_repair_count + 1 ))
    if run_gate_repair "$failure_kind" "$WORK_DIR" "$LOG_DIR" "$log_file" "$run_date" "$branch" "$CODEX_MODEL" "$CODEX_EFFORT" "$CODEX_DANGEROUS" "$gate_repair_seconds"; then
      {
        printf '\n\n## Gate repair %s\n\n' "$gate_repair_count"
        cat "$LOG_DIR/repair-message-$run_date.md"
      } >>"$last_message_file"
    fi
    # A failed repair can still have changed Git state. Never gate a dirty
    # tree or advertise results for a different branch, even on fallback.
    if [[ "$(git rev-parse --abbrev-ref HEAD)" != "$branch" || -n "$(git status --porcelain)" ]]; then
      exit_reason="invalid-tree-after-gate-repair"
      die "gate repair changed branches or left uncommitted changes; preserving work without publishing"
    fi
    head_after="$(git rev-parse HEAD)"
    commits_made="$(git rev-list --count "$head_before..$head_after")"
    log "rerunning gates after repair pass $gate_repair_count/$GATE_REPAIR_ATTEMPTS"
  done
  log "build and test both passed"
  append_ledger_count "$head_before" "$last_message_file"
  append_score_report "$head_before" "$last_message_file" "$log_file"
  # Wrapper timestamps, not the agent's estimate. Save this with the report
  # so a retry of PR creation preserves the original run's timing.
  local timing="Goal time: $TIME_BUDGET; actual worker time: $(format_duration "$work_elapsed"); total run through validation: $(format_duration "$(( $(date -u +%s) - run_started ))")."
  printf '\n\n%s\n' "$timing" >>"$last_message_file"
  run_report="$(cat "$last_message_file")"

  # ---- assert HEAD hasn't moved between gate and push ---------------------
  # head_after was captured right after codex exited and validated by the
  # gate above; re-check it immediately before the one command that
  # publishes anything, so nothing can slip in between validation and push.
  local head_at_push
  head_at_push="$(git rev-parse HEAD)"
  if [[ "$head_at_push" != "$head_after" ]]; then
    exit_reason="head-changed-before-push"
    log "ERROR: HEAD moved between gate ($head_after) and push ($head_at_push) — refusing to push."
    write_summary "$run_date" "$exit_reason" "$commits_made" "$build_result" "$test_result" "$pr_url"
    exit 1
  fi

  # Preserve the wrapper's actual results even if PR creation fails after push.
  local draft_reason=ready publishing_run="$run_started-$$"
  if [[ "$goal_blocked" == true ]]; then draft_reason=goal-blocked; fi
  debt_evidence write "$head_after" "$last_message_file" "$gh_repo" "$branch" "$GH_BASE_BRANCH" \
    "$build_result" "$test_result" "$draft_reason" "$publishing_run" || die "cannot bind publication to validated head"

  # ---- push (retry on network failure only) -------------------------------
  if ! push_with_retry "$branch" "$log_file" "$PUSH_RETRIES"; then
    exit_reason="push-failed"
    log "ERROR: push failed after retries. See $log_file"
    write_summary "$run_date" "$exit_reason" "$commits_made" "$build_result" "$test_result" "$pr_url"
    exit 1
  fi
  log "pushed $branch to origin"

  # ---- open the PR (blocked work stays draft) -----------------------------
  if pr_url="$(open_pr_for_branch "$branch" "$GH_BASE_BRANCH" "$run_date" "$log_file" "$run_report" "$gh_repo" "$goal_blocked" "$head_after" "$publishing_run" "$draft_reason")"; then
    exit_reason="pushed"
    if [[ "$goal_blocked" == true ]]; then
      exit_reason="pushed-draft-goal-blocked"
    fi
    log "opened PR: $pr_url"
    post_spend_comment "$pr_url" "$gh_repo" "$run_date" "$log_file"
  else
    exit_reason="pr-create-failed"
    pr_url="none"
    log "ERROR: gh pr create failed — branch is pushed but no PR was opened. See $log_file"
    write_summary "$run_date" "$exit_reason" "$commits_made" "$build_result" "$test_result" "$pr_url"
    exit 1
  fi

  write_summary "$run_date" "$exit_reason" "$commits_made" "$build_result" "$test_result" "$pr_url"
  if [[ "$goal_blocked" == true ]]; then
    exit 1
  fi
}

# Publishes a failed gate as a draft so the follow-up reviewer can repair it.
# The caller has already confirmed the branch is clean and committed.
publish_failed_gate_draft() {
  local gate="$1" branch="$2" base_branch="$3" run_date="$4" log_file="$5"
  local last_message_file="$6" gh_repo="$7" commits="$8" build="$9" test="${10}" work_elapsed="${11}"
  local report warning

  warning="## Automated gate warning

This PR is a draft because the final $gate gate failed after the bounded repair passes. The follow-up debt reviewer should inspect and repair it before merge.

- Build gate: $build
- Test gate: $test

Relevant failure output:

$(log_excerpt "$log_file")

Goal time: $TIME_BUDGET; actual worker time: $(format_duration "$work_elapsed")."
  printf '\n\n%s\n' "$warning" >>"$last_message_file"
  append_ledger_count "$head_before" "$last_message_file"
  printf '\n\n## Surface score\n\nNot measured: the final %s gate failed.\n' "$gate" >>"$last_message_file"
  report="$(cat "$last_message_file")"
  local publishing_run="$run_started-$$"
  [[ "$(git rev-parse HEAD)" == "$head_after" ]] || die "gate failure belongs to a different head"
  debt_evidence write "$head_after" "$last_message_file" "$gh_repo" "$branch" "$base_branch" \
    "$build" "$test" "$gate-failed" "$publishing_run" || die "cannot bind draft to failed head"

  if ! push_with_retry "$branch" "$log_file" "$PUSH_RETRIES"; then
    exit_reason="draft-push-failed"
    log "ERROR: failed to push broken branch for draft PR"
    write_summary "$run_date" "$exit_reason" "$commits" "$build" "$test" "$pr_url"
    exit 1
  fi
  if pr_url="$(open_pr_for_branch "$branch" "$base_branch" "$run_date" "$log_file" "$report" "$gh_repo" true "$head_after" "$publishing_run" "$gate-failed")"; then
    exit_reason="pushed-draft-$gate-failed"
    log "opened draft PR for failed $gate gate: $pr_url"
    post_spend_comment "$pr_url" "$gh_repo" "$run_date" "$log_file"
    write_summary "$run_date" "$exit_reason" "$commits" "$build" "$test" "$pr_url"
    exit 1
  fi
  exit_reason="draft-pr-create-failed"
  log "ERROR: pushed broken branch but could not open draft PR — see $log_file"
  write_summary "$run_date" "$exit_reason" "$commits" "$build" "$test" "$pr_url"
  exit 1
}

# Reporting is best effort: a failed estimate/comment must not hide committed fixes.
post_spend_comment() {
  local pr="$1" gh_repo="$2" run_date="$3" log_file="$4"
  local report_file="$LOG_DIR/spend-$run_date.md"
  if ! python3 "$WORK_DIR/.codex/cron/spend-report.py" "$DEBT_SESSION_MANIFEST" "$SPEND_SCRIPT" >"$report_file" 2>>"$log_file"; then
    log "WARNING: spend report generation failed; see $log_file"
    return 0
  fi
  if gh pr comment "$pr" --repo "$gh_repo" --body-file "$report_file" >>"$log_file" 2>&1; then
    log "posted spend report: $pr"
  else
    log "WARNING: spend comment failed; report retained at $report_file"
  fi
  return 0
}

# No inference from timestamps, warning text or the retry process's defaults.
# Exclusive creation prevents another run rewriting a record for the same head.
debt_evidence() {
  python3 - "$@" <<'EVIDENCE'
import hashlib, json, os, re, sys
from pathlib import Path

mode, head, filename, repo, branch, base, *values = sys.argv[1:]
if not re.fullmatch("[0-9a-f]{40}", head):
    raise SystemExit("invalid head")
path = Path(filename)
report = path.read_bytes()
if not report.strip():
    raise SystemExit("empty report")
key = dict(head=head, repo=repo, branch=branch, base=base, report_sha256=hashlib.sha256(report).hexdigest())
record = path.with_name(f"{path.stem}-{head}.validation.json")
if mode == "read":
    data = json.loads(record.read_text(encoding="utf-8"))
    values = [data[k] for k in ("build", "test", "reason", "run")]
elif mode != "write":
    raise SystemExit("invalid mode")
build, test, reason, run = values
states = {"ready": ("pass", "pass"), "goal-blocked": ("pass", "pass"),
          "build-failed": ("fail", "skipped"), "test-failed": ("pass", "fail")}
if states.get(reason) != (build, test) or not re.fullmatch(r"[0-9]+-[0-9]+", run):
    raise SystemExit("invalid validation record")
expected = dict(key, build=build, test=test, reason=reason, run=run)
if mode == "write":
    with record.open("x", encoding="utf-8") as out:
        json.dump(expected, out, sort_keys=True)
        out.flush()
        os.fsync(out.fileno())
elif data != expected:
    raise SystemExit("report or publication identity changed")
else:
    print("|".join(values))
EVIDENCE
}

# One final comparison immediately before PR creation. Never replace a
# missing report with a guessed verdict, even for a draft.
open_pr_for_branch() {
  local branch="$1" base_branch="$2" run_date="$3" log_file="$4" run_report="${5:-}" gh_repo="${6:-}" draft="${7:-false}"
  local expected_head="$8" publishing_run="$9" draft_reason="${10}" current_tip checked
  checked="$(debt_evidence read "$expected_head" "$last_message_file" "$gh_repo" "$branch" "$base_branch")" || return 1
  [[ "$checked" == "$build_result|$test_result|$draft_reason|$publishing_run" && "$run_report" == "$(cat "$last_message_file")" ]] || return 1
  local pr_title="Daily tech-debt sweep — $run_date"
  local pr_body_file
  pr_body_file="$(mktemp)"
  if [[ -z "$run_report" ]]; then
    rm -f "$pr_body_file"
    echo "Cannot publish a debt PR without its cumulative report" >&2
    return 1
  fi
  printf '%s\n' "$run_report" >"$pr_body_file"
  # GitHub rejects bodies over 65,536 characters. Bound bytes below that
  # limit too, and preserve automation warnings even when they sit in the
  # omitted middle of an unusually large agent report or recovered log.
  python3 - "$pr_body_file" "${build_result:-skipped}" "${test_result:-skipped}" "$expected_head" "$publishing_run" "$draft_reason" <<'PYTHON' || return 1
from pathlib import Path
import re
import sys

path = Path(sys.argv[1])
report = path.read_text()
footer = f"\n\nRunner validation: build {sys.argv[2]}, tests {sys.argv[3]}; Humans.Integration.Tests excluded.\n"
footer += f"Validated head: {sys.argv[4]}. Publishing run: {sys.argv[5]}. Outcome: {sys.argv[6]}.\n"
budget = 60000 - len(footer.encode("utf-8"))
encoded = report.encode("utf-8")
if len(encoded) > budget:
    warnings = {}
    for match in re.finditer(r"^## Automated (?:gate|goal) warning\n.*?(?=^## |\Z)", report, re.M | re.S):
        warning = re.split(r"Relevant failure output:|Committed changes", match[0], maxsplit=1)[0]
        heading = warning.splitlines()[0]
        warnings[heading] = warning.encode("utf-8")[:2000].decode("utf-8", errors="ignore")
    notice = "\n\n[Report shortened for GitHub; complete report and logs remain in the runner log directory.]\n\n"
    prefix = "\n\n".join(warnings.values()) + "\n\n" if warnings else ""
    available = budget - len((prefix + notice).encode("utf-8"))
    half = available // 2
    report = prefix + encoded[:half].decode("utf-8", errors="ignore") + notice + encoded[-half:].decode("utf-8", errors="ignore")
path.write_text(report + footer)
PYTHON

  local result
  local -a draft_args=()
  if [[ "$draft" == "true" ]]; then
    draft_args+=(--draft)
  fi
  current_tip="$(git ls-remote --exit-code --heads origin "refs/heads/$branch")" || return 1
  if [[ "$current_tip" != "$expected_head"$'\t'"refs/heads/$branch" ]]; then
    echo "Branch changed since validation. No PR opened." >&2
    rm -f "$pr_body_file"
    return 1
  fi
  if result="$(gh pr create --repo "$gh_repo" --base "$base_branch" --head "$branch" \
      --title "$pr_title" --body-file "$pr_body_file" "${draft_args[@]}" 2>>"$log_file")"; then
    rm -f "$pr_body_file"
    echo "$result"
    return 0
  fi
  rm -f "$pr_body_file"
  return 1
}

log() {
  local line
  line="[$(date -u +%Y-%m-%dT%H:%M:%SZ)] $*"
  echo "$line"
  if [[ -n "${LOG_FILE:-}" ]]; then
    echo "$line" >>"$LOG_FILE"
  fi
}

die() {
  log "ERROR: $*"
  # Called only from within main(), where these locals are already declared
  # (bash's dynamic scoping makes them visible here) — every exit path,
  # including this one, must leave a SUMMARY line.
  write_summary "$run_date" "${exit_reason:-unknown}" "${commits_made:-0}" "${build_result:-skipped}" "${test_result:-skipped}" "${pr_url:-none}"
  exit 1
}

write_summary() {
  local run_date="$1" reason="$2" commits="$3" build="$4" test="$5" pr="$6"
  # Assigns main()'s local through dynamic scoping, so the EXIT trap there
  # knows a summary already went out and does not print a second one.
  summary_written=1
  log "SUMMARY date=$run_date exit_reason=$reason commits=$commits build=$build test=$test pr=$pr worker_reason=${worker_reason:-not-started}"
}

prune_old_logs() {
  find "$LOG_DIR" -maxdepth 1 -type f \( -name 'debt-*.log' -o -name 'score-*.json' \) -mtime "+$LOG_RETENTION_DAYS" -delete 2>/dev/null || true
}

# Whole-second work windows; reject typos rather than silently using the default.
parse_seconds() {
  local spec="$1" num
  [[ "$spec" =~ ^([0-9]+)([smhd]?)$ ]] || return 1
  num=$(( 10#${BASH_REMATCH[1]} ))
  case "${BASH_REMATCH[2]:-s}" in
    m) num=$(( num * 60 )) ;;
    h) num=$(( num * 3600 )) ;;
    d) num=$(( num * 86400 )) ;;
  esac
  (( num > 0 )) || return 1
  echo "$num"
}

format_duration() {
  printf '%dm %ds' "$(( $1 / 60 ))" "$(( $1 % 60 ))"
}

# The ledger is a holding bucket that should shrink over time. Counted by the
# wrapper, not taken from the agent's report, and saved with the report so a
# retried PR carries the same numbers. Gate-failed drafts get it too.
append_ledger_count() {
  local before after
  before="$(ledger_open_rows "$1")"
  after="$(ledger_open_rows HEAD)"
  printf '\n\n## Ledger\n\nOpen rows: %s → %s (net %+d).\n' \
    "$before" "$after" "$(( after - before ))" >>"$2"
  log "ledger open rows: $before → $after"
}

# Start → end surface score, measured here and never taken from the agent's
# report. Best effort, like the spend comment: a missing, slow or failing
# reforge costs the PR its numbers, never its fixes.
append_score_report() {
  local head_before="$1" report_file="$2" log_file="$3"
  local score_end="$LOG_DIR/score-end-$run_date.json" section reason=""
  if [[ ! -s "$score_start" ]]; then
    reason="there is no start score; reforge was unavailable or failed before the work began"
  elif [[ "$(sha256sum <"$score_start")" != "$score_start_sum" ]]; then
    reason="the start score file changed during the run"
  elif ! git diff --quiet "$head_before" HEAD -- reforge.surface-score.json; then
    reason="this run changed reforge.surface-score.json, so its start and end are not comparable"
  elif ! measure_score "$score_end" "$score_start" "$log_file"; then
    reason="reforge failed or timed out on the final commit"
  elif ! section="$(python3 "$script_dir/score-target.py" report "$score_start" "$score_end" "$reforge_version" 2>>"$log_file")"; then
    reason="reforge did not return a comparison against the start score"
  fi
  if [[ -z "$reason" ]]; then
    printf '\n\n%s\n\nScore-motivated commits (a `Score:` line): %s.\n' "$section" \
      "$(git log --format=%h --grep='^Score:' "$head_before..HEAD" | wc -l)" >>"$report_file"
    log "surface score: $(sed -n 's/^- Total: //p' <<<"$section")"
  else
    printf '\n\n## Surface score\n\nNot measured: %s. See the runner log.\n' "$reason" >>"$report_file"
    log "WARNING: surface score not reported: $reason"
  fi
}

# Scores the checked-out commit into $1, against baseline $2 when given. Returns
# non-zero, with the reason logged, when reforge is missing, slow, hung or
# failing, the tree does not compile (reforge refuses a degraded build), or the
# tree was not clean before and after: the number must belong to the commit.
measure_score() {
  local out="$1" baseline="$2" log_file="$3" seconds failed=0
  # --all: the start file doubles as the worker's rung-14 Finds, so no entry may be cut off.
  local -a args=(surface-score --solution Humans.slnx --format Json --all)
  rm -f "$out"
  if ! command -v "$REFORGE_BIN" >/dev/null 2>&1; then
    log "WARNING: '$REFORGE_BIN' not found — surface score not measured. See .codex/cron/README.md"
    return 1
  fi
  if ! seconds="$(parse_seconds "$SCORE_TIMEOUT")"; then
    log "WARNING: SCORE_TIMEOUT must be a positive integer with optional s/m/h/d suffix — surface score not measured"
    return 1
  fi
  if [[ -n "$(git status --porcelain)" ]]; then
    log "WARNING: working tree is not clean — surface score not measured"
    return 1
  fi
  if [[ -f reforge.surface-score.json ]]; then
    args+=(--config reforge.surface-score.json)
  fi
  if [[ -n "$baseline" ]]; then
    args+=(--baseline "$baseline")
  fi
  log "scoring $(git rev-parse --short HEAD) with $REFORGE_BIN $reforge_version"
  # One deadline for all three steps, so a hung server shutdown or restore can
  # never hold up publication. A stale server is stopped first so it cannot
  # answer for the tree; only the score itself goes to stdout.
  if ! timeout -k 30s "$seconds" bash -c '
        "$0" stop >&2 || true
        dotnet restore Humans.slnx -v quiet >&2 && exec "$0" "$@"' \
      "$REFORGE_BIN" "${args[@]}" >"$out" 2>>"$log_file"; then
    failed=1
    log "WARNING: reforge scoring failed or ran past $SCORE_TIMEOUT — surface score not measured"
  fi
  # Checked on the failure path too: a run that litters and then dies must not
  # leave the worker a dirty tree. The tree was clean going in, so everything
  # here is scoring's own litter.
  if [[ -n "$(git status --porcelain)" ]]; then
    failed=1
    git reset --quiet --hard
    git clean -fd --quiet
    log "WARNING: scoring changed the working tree — measurement discarded, tree restored"
  fi
  if (( failed )); then
    rm -f "$out"
    return 1
  fi
  return 0
}

# Open debt-ledger rows at a revision: inbox entries carry `<PREFIX>-<n>` ids
# (central and section ledgers); theme ids are lowercase slugs and don't match.
ledger_open_rows() {
  { git grep -hE '^\s+(- )?id: [A-Z][A-Z0-9]*-[0-9]+\s*$' "$1" -- \
      docs/architecture/debt-ledger.yml 'src/Sections/*/Docs/debt.yml' || true; } | wc -l
}

has_substantive_changes() {
  local path
  while IFS= read -r -d '' path; do
    case "$path" in
      docs/scripts/*) return 0 ;;
      tests/*|docs/*|memory/*|*/Docs/*|*.md) ;;
      *) return 0 ;;
    esac
  done < <(git diff --name-only -z "$1" "$2")
  # Test work that shrinks the suite (renames off NameBaseline.txt, split or
  # dropped theories) is a fix; test work that grows it is not.
  git diff --numstat "$1" "$2" -- tests | awk '$1 != "-" {a += $1; d += $2} END {exit !(d > a)}'
}

# Retries a push up to $4 additional times (2s/4s/8s/16s backoff), but only
# when the failure looks like a transient network error. Any other failure
# (auth, non-fast-forward, etc.) fails immediately without retrying.
push_with_retry() {
  local branch="$1" log_file="$2" max_retries="$3"
  local attempt=1
  local delay=2
  local err_file
  err_file="$(mktemp)"

  while true; do
    if git push -u origin "$branch" >"$err_file" 2>&1; then
      cat "$err_file" >>"$log_file"
      rm -f "$err_file"
      return 0
    fi
    cat "$err_file" >>"$log_file"

    if ! grep -qiE 'could not resolve host|connection (timed out|reset|refused)|network is unreachable|early eof|unexpected disconnect|temporary failure|the remote end hung up|rpc failed|ssl_connect|tls.*timeout' "$err_file"; then
      log "push failed with a non-network error — not retrying"
      rm -f "$err_file"
      return 1
    fi

    if (( attempt > max_retries )); then
      rm -f "$err_file"
      return 1
    fi

    log "push failed (network error), retrying in ${delay}s (attempt $attempt/$max_retries)"
    sleep "$delay"
    delay=$(( delay * 2 ))
    attempt=$(( attempt + 1 ))
  done
}

main "$@"
