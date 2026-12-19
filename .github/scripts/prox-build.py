"""Try the isolated QA worker. The normal build remains the fallback."""
import json
import os
import signal
import time
import urllib.request
from datetime import datetime

# A queued self-hosted job can otherwise wait for a day. Give a running build
# time to finish, but bound both the queue and a worker lost during a build.
START_GRACE = 60
MAX_QUEUE = 20 * 60
MAX_BUILD = 18 * 60
POLL = 10
WORKFLOW = ".github/workflows/prox-worker.yml"
# Workflows whose jobs can hold the humans-prox runner (BUILD_RUNS_ON may route main builds there).
RUNNER_SHARERS = (WORKFLOW, ".github/workflows/deploy-qa.yml", ".github/workflows/integration.yml",
                  ".github/workflows/localization.yml")


def api(path, body=None):
    request = urllib.request.Request(
        f"{os.environ['GITHUB_API_URL']}/repos/{os.environ['GITHUB_REPOSITORY']}/actions/{path}",
        data=json.dumps(body).encode() if body is not None else None,
        headers={"Authorization": f"Bearer {os.environ['GH_TOKEN']}",
                 "Accept": "application/vnd.github+json",
                 "Content-Type": "application/json", "X-GitHub-Api-Version": "2026-03-10"})
    with urllib.request.urlopen(request, timeout=10) as response:
        return json.loads(response.read() or b"{}")


def find_worker():
    # The API indexes PRs by head SHA, but the code tested is the merge SHA.
    # Require the workflow path, event, ref and *merge* SHA before trusting
    # a result or cancelling anything. Never adopt a previous attempt.
    query = f"event={os.environ['GITHUB_EVENT_NAME']}&head_sha={os.environ['HEAD_SHA']}"
    title = f"Proxmox {os.environ['EVENT_ACTION']} {os.environ['GITHUB_REF']} {os.environ['GITHUB_SHA']}"
    # Reopening a PR can reuse a SHA. Only pair runs created together.
    parent = api(f"runs/{os.environ['GITHUB_RUN_ID']}")
    created = datetime.fromisoformat(parent["created_at"])
    for _ in range(5):
        matches = []
        for run in api(f"runs?{query}&per_page=100")["workflow_runs"]:
            if (run["path"] == WORKFLOW and run["display_title"] == title
                    and run["run_attempt"] == 1 and run["head_sha"] == os.environ["HEAD_SHA"]
                    and run["event"] == os.environ["GITHUB_EVENT_NAME"]
                    and run["head_repository"]["full_name"] == os.environ["GITHUB_REPOSITORY"]
                    and abs((datetime.fromisoformat(run["created_at"]) - created).total_seconds()) < 30):
                matches.append(run["id"])
        if matches:
            return matches[0] if len(matches) == 1 else None
        time.sleep(3)
    return None


def busy(run_id):
    runs = api("runs?status=in_progress&per_page=100")
    for run in runs["workflow_runs"]:
        if run["id"] == run_id:
            continue
        if run["path"] not in RUNNER_SHARERS:
            continue
        jobs = api(f"runs/{run['id']}/jobs?per_page=100")["jobs"]
        if any(j["status"] == "in_progress" and "humans-prox" in j["labels"] for j in jobs):
            return True
    return False


def wait_for_worker(run_id):
    start = idle_since = time.monotonic()
    running_since = None
    while True:
        jobs = api(f"runs/{run_id}/attempts/1/jobs?per_page=100")["jobs"]
        worker = next((j for j in jobs if "humans-prox" in j["labels"]), None)
        now = time.monotonic()
        if worker and worker["status"] == "completed":
            # Never mistake a skipped workflow, a checkout failure or a lost
            # runner for a verdict. The worker explicitly records test failures.
            steps = {step["name"]: step["conclusion"] for step in worker["steps"]}
            # The worker names its EF step after the contexts it planned. A different
            # digest means it judged a different change set: no verdict either way.
            ef_step = f"Verify EF migration chain ({os.environ['EF_DIGEST']})"
            if ef_step not in steps:
                return "hosted"
            if steps.get("Record validation failure") == "success":
                return "failed"
            ef_ok = not os.environ["CONTEXTS"].strip() or steps[ef_step] == "success"
            if (ef_ok and worker["conclusion"] == "success" and steps.get("Build") == "success"
                    and steps.get("Test") == "success"
                    and steps.get("Test section browser modules") == "success"):
                return "passed"
            return "hosted"
        if worker and worker["status"] == "in_progress":
            if running_since is None:
                running_since = now
            if now - running_since >= MAX_BUILD:
                return "hosted"
        elif now - start >= MAX_QUEUE or running_since is not None:
            return "hosted"
        elif now - idle_since >= START_GRACE:
            if not busy(run_id):
                return "hosted"
            print("Proxmox is busy. Keeping our place in the queue.", flush=True)
            idle_since = now
        time.sleep(POLL)


def cancel(run_id):
    try:
        api(f"runs/{run_id}/cancel", {})
    except (OSError, ValueError):
        # Already completed, or the API is unavailable. The worker has its own timeout.
        pass


def main():
    result = "hosted"
    run_id = None
    try:
        run_id = find_worker()
        if run_id:
            print(f"Proxmox worker: {os.environ['GITHUB_SERVER_URL']}/{os.environ['GITHUB_REPOSITORY']}/actions/runs/{run_id}", flush=True)
            result = wait_for_worker(run_id)
    except (OSError, ValueError, KeyError, TypeError) as error:
        print(f"::warning::Proxmox worker unavailable ({type(error).__name__}).")
    finally:
        if result == "hosted" and run_id:
            cancel(run_id)
    with open(os.environ["GITHUB_OUTPUT"], "a") as out:
        print(f"result={result}", file=out)
        print(f"worker={run_id or ''}", file=out)
    print(f"Build route: {result}")


if __name__ == "__main__":
    # GitHub sends SIGINT to the step when a newer push supersedes this one.
    signal.signal(signal.SIGTERM, signal.default_int_handler)
    main()
