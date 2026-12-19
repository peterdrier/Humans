#!/usr/bin/env bash
# One PR's preview, reconciled against the PR's live state on the QA host.
#
#   preview.sh reconcile <pr>   eligible: make sure its database and uploads exist and find the
#                               image to deploy; ineligible: remove the preview entirely
#   preview.sh record <pr>      after a successful deploy, store the migrations it applied
#
# Runs from main's checkout on the QA runner and never executes PR code. Needs GH_TOKEN,
# GITHUB_REPOSITORY, COOLIFY_API_URL, COOLIFY_API_TOKEN, COOLIFY_APP_UUID, and docker access
# to the humans-db container and /opt/docker/human.
set -euo pipefail

action="$1"
pr="$2"
[[ "$pr" =~ ^[1-9][0-9]*$ ]] || { echo "::error::Bad PR number '$pr'"; exit 1; }
db="humans_pr_$pr"
manifest_file="$RUNNER_TEMP/migrations-$pr.txt"

psql_db() { docker exec -i humans-db psql -U humans -v ON_ERROR_STOP=1 -qtA "$@"; }

# The database comment tracks the clone: __cloning__ while QA's data and uploads are copied,
# __cloned__ once both are in, then the migrations the last successful deploy applied.
comment_db() { psql_db -d postgres -v db="$db" -v note="$1" <<<'COMMENT ON DATABASE :"db" IS :'"'"'note'"'"';'; }

# The Coolify preview goes first, so the app is never connected to what is deleted after it.
# 404 = the PR never had one.
stop_preview() {
  local status
  status=$(curl -sS -o "$RUNNER_TEMP/coolify-response" -w '%{http_code}' -X DELETE \
    "${COOLIFY_API_URL%/}/api/v1/applications/$COOLIFY_APP_UUID/previews/$pr" \
    -H "Authorization: Bearer $COOLIFY_API_TOKEN")
  cat "$RUNNER_TEMP/coolify-response"; echo
  case "$status" in 200|404) ;; *) echo "::error::Coolify answered $status"; return 1 ;; esac
}

drop_database() {
  # FORCE: a preview still shutting down reconnects faster than terminate-then-drop.
  psql_db -d postgres -v db="$db" <<<'DROP DATABASE IF EXISTS :"db" WITH (FORCE);'
}

# The uploads folder is emptied in place, never replaced: a running preview keeps its bind
# mount on the original folder. The runner cannot see the host's /opt/docker, so a
# throwaway container does the work.
uploads() { # remove | refresh | ensure
  docker run --rm -e PR_ID="$pr" -e MODE="$1" -v /opt/docker/human:/h alpine:3.20 sh -euc '
    d="/h/uploads-pr-$PR_ID"
    if [ "$MODE" = remove ]; then
      [ -d "$d" ] || { echo "No $d"; exit 0; }
      find "$d" -mindepth 1 -delete; rmdir "$d"; echo "Removed $d"; exit 0
    fi
    if [ "$MODE" = ensure ] && [ -d "$d" ] && [ -n "$(ls -A "$d")" ]; then
      echo "Keeping $d"; exit 0
    fi
    mkdir -p "$d"
    find "$d" -mindepth 1 -delete
    cp -a /h/uploads/. "$d/"
    chown "$(stat -c %u:%g /h/uploads)" "$d"
    echo "Copied QA uploads to $d ($(du -sh "$d" | cut -f1))"'
}

teardown() {
  echo "PR $pr has no preview to keep; removing it."
  stop_preview
  drop_database
  uploads remove
}

# path:blob of every migration in a commit, sorted, one per line.
head_migrations() {
  gh api "repos/$GITHUB_REPOSITORY/git/trees/$1?recursive=1" --jq '
    if .truncated then error("tree is truncated") else
      .tree[] | select(.path | test("/Migrations/([^/]+/)?[0-9]{14}_[^/]+\\.cs$"))
              | select(.path | endswith(".Designer.cs") | not) | "\(.path):\(.sha)" end' | sort
}

if [ "$action" = record ]; then
  [ -s "$manifest_file" ] || { echo "::error::No migration manifest for PR $pr"; exit 1; }
  comment_db "$(cat "$manifest_file")"
  echo "Recorded $(wc -l < "$manifest_file") migrations on $db."
  exit 0
fi
[ "$action" = reconcile ] || { echo "::error::Unknown action $action"; exit 1; }

read -r state draft base head_repo head_sha head_ref author < <(gh api "repos/$GITHUB_REPOSITORY/pulls/$pr" \
  --jq '[.state, .draft, .base.ref, (.head.repo.full_name // "-"), .head.sha, .head.ref, .user.login] | @tsv')
if [ "$state" != open ] || [ "$draft" != false ] || [ "$base" != main ] \
   || [ "$head_repo" != "$GITHUB_REPOSITORY" ] || [ "$author" = 'dependabot[bot]' ]; then
  teardown
  exit 0
fi

head_migrations "$head_sha" > "$manifest_file"
exists=$(psql_db -d postgres -v db="$db" <<<"SELECT 1 FROM pg_database WHERE datname = :'db';")
deployed=$(psql_db -d postgres -v db="$db" <<<"SELECT coalesce(shobj_description(oid, 'pg_database'), '') FROM pg_database WHERE datname = :'db';")

# A database that already applied a migration the head removed or changed would apply the
# same schema change twice (a regenerated /ef-regen migration gets a new id). Added
# migrations are fine: the app applies them on start. __cloned__ means no deploy has run on
# this clone yet; no comment or __cloning__ means the clone never finished; malformed
# metadata re-clones.
reclone=false
if [ -z "$exists" ]; then
  echo "$db does not exist."
  reclone=true
elif [ -z "$deployed" ] || [ "$deployed" = __cloning__ ]; then
  echo "$db was never fully cloned."
  reclone=true
elif [ "$deployed" != __cloned__ ]; then
  if grep -qvE '^[^:[:space:]]+:[0-9a-f]{40}$' <<<"$deployed"; then
    echo "Deployed-migration metadata on $db is malformed."
    reclone=true
  else
    changed=$(comm -23 <(sort <<<"$deployed") "$manifest_file")
    if [ -n "$changed" ]; then
      echo "Migrations removed or changed since the last deploy:"; echo "$changed"
      reclone=true
    fi
  fi
fi

if [ "$reclone" = true ]; then
  stop_preview
  drop_database
  psql_db -d postgres -v db="$db" <<<'CREATE DATABASE :"db";'
  comment_db __cloning__
  docker exec humans-db bash -c "set -o pipefail; pg_dump -U humans humans | psql -U humans -v ON_ERROR_STOP=1 -q '$db'"
  echo "Cloned QA into $db."
  uploads refresh
  comment_db __cloned__
else
  echo "Keeping $db."
  uploads ensure
fi

# The image to deploy: the newest PR run for exactly this head, if it passed and built one.
# The branch name reaches jq through the environment, never spliced into the program.
run=$(HEAD_REF="$head_ref" gh api "repos/$GITHUB_REPOSITORY/actions/workflows/pr.yml/runs?event=pull_request&head_sha=$head_sha&per_page=20" \
  --jq '[.workflow_runs[] | select(.head_branch == env.HEAD_REF and .head_repository.full_name == env.GITHUB_REPOSITORY)][0] | select(.) | "\(.id) \(.run_attempt) \(.status) \(.conclusion)"')
tag=""
if [ -n "$run" ]; then
  read -r run_id attempt status conclusion <<<"$run"
  if [ "$status" = completed ] && [ "$conclusion" = success ]; then
    # Re-running only the failed jobs keeps the image an earlier attempt built, under that
    # attempt's tag: walk back to the attempt whose Build Image job actually ran.
    built=""
    for ((a = attempt; a >= 1; a--)); do
      built=$(ATTEMPT="$a" gh api "repos/$GITHUB_REPOSITORY/actions/runs/$run_id/attempts/$a/jobs?per_page=100" \
        --jq '[.jobs[] | select(.name == "Build Image" and .conclusion == "success" and .run_attempt == (env.ATTEMPT | tonumber))][0].run_attempt // empty')
      [ -z "$built" ] || break
    done
    if [ -n "$built" ]; then
      tag="pr-$pr-$run_id-$built"
    else
      echo "PR run $run_id built no image (no image path changed)."
    fi
  else
    echo "PR run $run_id is $status/${conclusion:-pending}; deploying when it passes."
  fi
else
  echo "No PR run for $head_sha yet."
fi
{
  echo "tag=$tag"
  echo "head_sha=$head_sha"
} >> "$GITHUB_OUTPUT"
