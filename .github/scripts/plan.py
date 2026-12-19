"""Decide what a CI run must build, test and deploy from the files it changed.

Usage:
  plan.py pr                 diff HEAD^1..HEAD (the PR merge commit against its base)
  plan.py main               every commit's paths since the nearest green Deploy QA run on main (Runs API)
  plan.py full               no diff: everything runs (nightly, manual dispatch)

Writes code, image, integration, ci_scripts, contexts, contexts_digest, checkpoint_sha,
shard_count and shards to $GITHUB_OUTPUT (stdout when unset). Every caller of the EF
check must compute contexts_digest with this file, so the Proxmox worker and the hosted
fallback agree on which contexts were verified.
"""
import glob
import hashlib
import json
import os
import re
import subprocess
import sys
import urllib.request

# Skip only a nonempty diff made entirely of editorial text (#3157, #3177).
EDITORIAL = re.compile(r"^([^/]+\.md|memory/.*\.md|docs/.*\.md)$")
NOT_EDITORIAL = re.compile(r"^(docs/(guide|features|scripts|maintenance)/.*|docs/design/screen-rules\.md)$")

# Paths that can change the app image (Dockerfile COPY inputs and the workflows that build it).
IMAGE = re.compile(
    r"^(src/.*|docs/design/screen-rules\.md|CultureInsensitiveTypes\.cs|\.editorconfig"
    r"|Directory\.Build\.props|Directory\.Packages\.props|global\.json|Dockerfile|\.dockerignore"
    r"|docker-entrypoint\.sh|\.github/actions/(dotnet|build-image)/.*"
    r"|\.github/workflows/(pr|deploy-qa|_unit-tests)\.yml)$")

INTEGRATION = re.compile(
    r"^(tests/Humans\.Integration\.Tests/.*|\.github/scripts/integration-shard\.py"
    r"|\.github/actions/integration-shard/.*|\.github/workflows/integration\.yml)$")

CI_SCRIPTS = re.compile(r"^\.github/scripts/.*")

# A change here can affect any context's model: shared enums, EF/Npgsql package bumps, the check itself.
ALL_CONTEXTS = re.compile(
    r"^(src/Humans\.Base/.*|Directory\.Packages\.props|\.github/actions/dotnet/.*|\.github/scripts/plan\.py"
    r"|\.github/workflows/(pr|deploy-qa|_unit-tests|prox-worker)\.yml)$")
SECTION_MODEL = re.compile(r"^src/Sections/([^/]+?)(\.Contracts/.*|/(Data|Domain|Contracts)/.*)$")
WEB_MODEL = re.compile(r"^src/Humans\.Web/(Data|Migrations)/.*")

WORKFLOW = "deploy-qa.yml"
HOSTED_SHARDS = 4


def is_code(paths):
    """False only for a nonempty, entirely editorial diff; anything unrecognised runs."""
    if not paths:
        return True
    return not all(EDITORIAL.match(p) and not NOT_EDITORIAL.match(p) for p in paths)


def discover_contexts(root="."):
    """Every `Ctx:project` pair, derived from Data/*DbContext.cs so no inventory can drift."""
    pairs = []
    files = sorted(glob.glob("src/Sections/*/Data/*DbContext.cs", root_dir=root)
                   + glob.glob("src/Humans.Web/Data/*DbContext.cs", root_dir=root))
    for ctx in files:
        ctx = ctx.replace(os.sep, "/")
        factory = ctx[:-3] + "Factory.cs"
        if not os.path.isfile(os.path.join(root, factory)):
            raise SystemExit(f"::error file={ctx}::{os.path.basename(ctx)[:-3]} has no design-time factory beside it ({factory})")
        pairs.append(f"{os.path.basename(ctx)[:-3]}:{ctx.split('/Data/')[0]}")
    return pairs


def affected_contexts(paths, pairs):
    if any(ALL_CONTEXTS.match(p) for p in paths):
        return list(pairs)
    hit = set()
    for p in paths:
        if m := SECTION_MODEL.match(p):
            hit.add(f"src/Sections/{m.group(1)}")
        elif WEB_MODEL.match(p):
            hit.add("src/Humans.Web")
    return [pair for pair in pairs if pair.split(":", 1)[1] in hit]


def digest(contexts):
    return hashlib.sha256(contexts.encode()).hexdigest() if contexts else ""


def is_hosted(runs_on):
    return all(re.match(r"^(ubuntu|windows|macos)-", label) for label in runs_on)


def shard_count(runs_on_json, configured):
    """Hosted runners use 4 shards; a self-hosted BUILD_RUNS_ON uses INTEGRATION_SHARD_COUNT (default 2)."""
    runs_on = json.loads(runs_on_json or '["ubuntu-latest"]')
    if isinstance(runs_on, str):
        runs_on = [runs_on]
    if is_hosted(runs_on):
        return HOSTED_SHARDS
    try:
        return max(1, min(8, int(configured)))
    except (TypeError, ValueError):
        return 2


def classify(paths, pairs, full=False):
    contexts = list(pairs) if full else affected_contexts(paths, pairs)
    image = full or any(IMAGE.match(p) for p in paths)
    joined = " ".join(contexts)
    return {
        "code": full or is_code(paths),
        "image": image,
        "integration": image or any(INTEGRATION.match(p) for p in paths),
        "ci_scripts": any(CI_SCRIPTS.match(p) for p in paths),
        "contexts": joined,
        "contexts_digest": digest(joined),
    }


def git(*args):
    return subprocess.run(["git", *args], check=True, capture_output=True, text=True).stdout


def changed_files(base, head="HEAD"):
    # --no-renames lists both ends of a rename.
    out = git("diff", "--name-only", "--no-renames", "-z", base, head)
    return [p for p in out.split("\0") if p]


def changed_since(base, head="HEAD"):
    """Every path a first-parent commit in base..head touched, plus the net diff.

    A red merge and its revert leave no net diff, yet nothing green was ever built from
    the reverted tree: counting each commit's own paths rebuilds it.
    """
    out = git("log", "--first-parent", "-m", "--no-renames", "--name-only", "--format=", "-z", f"{base}..{head}")
    paths = set(changed_files(base, head))
    paths.update(p.strip("\n") for p in out.split("\0"))
    return sorted(p for p in paths if p)


def is_ancestor(sha, head="HEAD"):
    return subprocess.run(["git", "merge-base", "--is-ancestor", sha, head], capture_output=True).returncode == 0


def distance(sha, head="HEAD"):
    return int(git("rev-list", "--count", f"{sha}..{head}").strip())


def api(path):
    request = urllib.request.Request(
        f"{os.environ.get('GITHUB_API_URL', 'https://api.github.com')}/repos/{os.environ['GITHUB_REPOSITORY']}/{path}",
        headers={"Authorization": f"Bearer {os.environ['GH_TOKEN']}", "Accept": "application/vnd.github+json"})
    with urllib.request.urlopen(request, timeout=20) as response:
        return json.loads(response.read() or b"{}")


def find_checkpoint(runs, current, ancestor=is_ancestor, dist=distance):
    """The nearest ancestor of HEAD whose Deploy QA push run on main succeeded."""
    candidates = {run["head_sha"] for run in runs
                  if run.get("conclusion") == "success" and run.get("event") == "push"
                  and run.get("head_branch") == "main" and run["head_sha"] != current}
    ancestors = [sha for sha in candidates if ancestor(sha)]
    return min(ancestors, key=dist) if ancestors else None


def successful_runs(pages=3):
    runs = []
    for page in range(1, pages + 1):
        batch = api(f"actions/workflows/{WORKFLOW}/runs?event=push&branch=main&status=success"
                    f"&per_page=100&page={page}")["workflow_runs"]
        runs += batch
        if len(batch) < 100:
            break
    return runs


def write(outputs):
    lines = [f"{k}={str(v).lower() if isinstance(v, bool) else v}" for k, v in outputs.items()]
    target = os.environ.get("GITHUB_OUTPUT")
    if target:
        with open(target, "a", encoding="utf-8") as out:
            out.write("\n".join(lines) + "\n")
    print("\n".join(lines))


def main(argv):
    mode = argv[1] if len(argv) > 1 else "pr"
    pairs = discover_contexts()
    checkpoint = ""
    if mode == "full":
        paths, full = [], True
    elif mode == "pr":
        paths, full = changed_files("HEAD^1"), False
    elif mode == "main":
        checkpoint = find_checkpoint(successful_runs(), os.environ["GITHUB_SHA"]) or ""
        full = not checkpoint
        paths = changed_since(checkpoint) if checkpoint else []
        print(f"Changes counted since {checkpoint or 'the beginning (no green Deploy QA ancestor)'}")
    else:
        raise SystemExit(f"Unknown mode {mode}")
    outputs = classify(paths, pairs, full)
    count = shard_count(os.environ.get("RUNS_ON", ""), os.environ.get("INTEGRATION_SHARD_COUNT"))
    outputs.update(checkpoint_sha=checkpoint, shard_count=count, shards=json.dumps(list(range(1, count + 1))))
    print(f"{len(paths)} changed file(s); affected contexts: {outputs['contexts'] or '(none)'}")
    write(outputs)


if __name__ == "__main__":
    main(sys.argv)
