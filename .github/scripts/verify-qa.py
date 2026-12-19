"""Prove a release candidate passed QA and find the attested image to run in production.

Usage:
  verify-qa.py verify <ref>                    resolve ref, verify QA, write target_sha/image_* outputs
  verify-qa.py recheck <image_sha> <digest>    after approval: same digest still live, attestation still valid
  verify-qa.py latest-image <sha>              the QA-passed, attested image QA should run for a commit that built none

Needs GITHUB_REPOSITORY, GH_TOKEN (actions: read, attestations: read), IMAGE
(ghcr.io/<owner>/<name>) and optionally GHCR_TOKEN for a private package.
"""
import base64
import importlib.util
import json
import os
import subprocess
import sys
import urllib.error
import urllib.request
from pathlib import Path

WORKFLOW = "deploy-qa.yml"
DEPLOY_JOB = "Deploy QA"
MAX_WALK = 200
MANIFEST_TYPES = ", ".join([
    "application/vnd.oci.image.index.v1+json", "application/vnd.oci.image.manifest.v1+json",
    "application/vnd.docker.distribution.manifest.v2+json", "application/vnd.docker.distribution.manifest.list.v2+json"])

_spec = importlib.util.spec_from_file_location("plan", Path(__file__).with_name("plan.py"))
plan = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(plan)


def fail(message):
    print(f"::error::{message}")
    raise SystemExit(1)


def git(*args):
    return subprocess.run(["git", *args], check=True, capture_output=True, text=True).stdout.strip()


def api(path):
    request = urllib.request.Request(
        f"{os.environ.get('GITHUB_API_URL', 'https://api.github.com')}/repos/{os.environ['GITHUB_REPOSITORY']}/{path}",
        headers={"Authorization": f"Bearer {os.environ['GH_TOKEN']}", "Accept": "application/vnd.github+json"})
    with urllib.request.urlopen(request, timeout=20) as response:
        return json.loads(response.read() or b"{}")


def resolve_target(ref):
    """Peel a tag or branch to its commit. A branch name means its origin copy."""
    for candidate in (f"refs/tags/{ref}", f"origin/{ref}", ref):
        try:
            return git("rev-parse", "--verify", "--quiet", f"{candidate}^{{commit}}")
        except subprocess.CalledProcessError:
            continue
    fail(f"Cannot resolve {ref} to a commit.")


def on_main(sha):
    return subprocess.run(["git", "merge-base", "--is-ancestor", sha, "origin/main"]).returncode == 0


def latest_qa_run(sha, get=api):
    runs = get(f"actions/workflows/{WORKFLOW}/runs?event=push&branch=main&head_sha={sha}&per_page=100")["workflow_runs"]
    runs = [r for r in runs if r["head_sha"] == sha and r["event"] == "push" and r["head_branch"] == "main"]
    return max(runs, key=lambda r: (r["created_at"], r.get("run_attempt", 1)), default=None)


def qa_passed(sha, get=api):
    """The commit's latest Deploy QA run succeeded, including the QA deploy itself."""
    run = latest_qa_run(sha, get)
    if not run or run.get("status") != "completed" or run.get("conclusion") != "success":
        return False
    jobs = get(f"actions/runs/{run['id']}/jobs?per_page=100")["jobs"]
    return any(j["name"] == DEPLOY_JOB and j["conclusion"] == "success" for j in jobs)


def registry_token(repo):
    url = f"https://ghcr.io/token?service=ghcr.io&scope=repository:{repo}:pull"
    headers = {}
    if os.environ.get("GHCR_TOKEN"):
        creds = base64.b64encode(f"x:{os.environ['GHCR_TOKEN']}".encode()).decode()
        headers["Authorization"] = f"Basic {creds}"
    with urllib.request.urlopen(urllib.request.Request(url, headers=headers), timeout=20) as response:
        return json.loads(response.read())["token"]


def manifest_digest(tag, image=None):
    """The live digest behind image:tag, or None when the tag does not exist."""
    repo = (image or os.environ["IMAGE"]).removeprefix("ghcr.io/")
    request = urllib.request.Request(
        f"https://ghcr.io/v2/{repo}/manifests/{tag}", method="HEAD",
        headers={"Authorization": f"Bearer {registry_token(repo)}", "Accept": MANIFEST_TYPES})
    try:
        with urllib.request.urlopen(request, timeout=20) as response:
            return response.headers["Docker-Content-Digest"]
    except urllib.error.HTTPError as error:
        if error.code == 404:
            return None
        raise


def image_changed(base, head):
    files = [p for p in git("diff", "--name-only", "--no-renames", "-z", base, head).split("\0") if p]
    return plan.classify(files, [])["image"]


def find_image_sha(target, passed=qa_passed, digest_of=manifest_digest, changed=image_changed, history=None):
    """The nearest commit at or before target that QA deployed from its own image, and that image's digest."""
    commits = history if history is not None else git(
        "rev-list", "--first-parent", f"--max-count={MAX_WALK}", target).split()
    for sha in commits:
        digest = digest_of(f"sha-{sha}")
        # An image whose own QA run failed is skipped; the range check below still
        # refuses an older image if the skipped commit changed image inputs.
        if not digest or not passed(sha):
            continue
        if sha != target and changed(sha, target):
            fail(f"Image inputs changed between {sha[:7]} and {target[:7]}, but {target[:7]} has no image.")
        return sha, digest
    fail(f"No QA-verified image within {MAX_WALK} commits of {target[:7]}.")


def attest(image, digest, image_sha):
    repo = os.environ["GITHUB_REPOSITORY"]
    subprocess.run(["gh", "attestation", "verify", f"oci://{image}@{digest}", "--repo", repo,
                    "--signer-workflow", f"{repo}/.github/workflows/{WORKFLOW}",
                    "--source-ref", "refs/heads/main", "--source-digest", image_sha], check=True)


def write(outputs):
    lines = [f"{k}={v}" for k, v in outputs.items()]
    if os.environ.get("GITHUB_OUTPUT"):
        with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as out:
            out.write("\n".join(lines) + "\n")
    print("\n".join(lines))


def verify(ref):
    target = resolve_target(ref)
    if not on_main(target):
        fail(f"{target[:7]} is not on main.")
    if not qa_passed(target):
        fail(f"The latest Deploy QA run for {target[:7]} did not succeed (or never deployed QA).")
    image_sha, digest = find_image_sha(target)
    attest(os.environ["IMAGE"], digest, image_sha)
    print(f"Release {target[:7]} runs image sha-{image_sha} ({digest}), attested by {WORKFLOW} on main.")
    write({"target_sha": target, "image_sha": image_sha, "image_tag": f"sha-{image_sha}", "image_digest": digest})


def recheck(image_sha, digest):
    live = manifest_digest(f"sha-{image_sha}")
    if live != digest:
        fail(f"sha-{image_sha} now points at {live}, not the verified {digest}.")
    attest(os.environ["IMAGE"], digest, image_sha)
    print(f"sha-{image_sha} still points at the attested {digest}.")


def latest_image(target, **lookup):
    """For Deploy QA: the same proof production needs, so QA never falls back to an image that failed QA."""
    image_sha, digest = find_image_sha(target, **lookup)
    attest(os.environ["IMAGE"], digest, image_sha)
    write({"image_sha": image_sha, "image_tag": f"sha-{image_sha}", "image_digest": digest})


if __name__ == "__main__":
    if len(sys.argv) == 3 and sys.argv[1] == "verify":
        verify(sys.argv[2])
    elif len(sys.argv) == 3 and sys.argv[1] == "latest-image":
        latest_image(sys.argv[2])
    elif len(sys.argv) == 4 and sys.argv[1] == "recheck":
        recheck(sys.argv[2], sys.argv[3])
    else:
        raise SystemExit(__doc__)
