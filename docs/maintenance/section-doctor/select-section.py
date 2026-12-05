#!/usr/bin/env python3
"""Section selection for a section-doctor run (Phase 2).

Usage: python select-section.py --prs <open-prs.json> [--blocked-only]

Computes everything mechanical about selection: blocked set, pool, feature-active
penalty, and the changed-since-last-run ranking. Prints SECTION:/BASE:/RATIONALE:.
Exit 2 = NOTHING CHANGED (every eligible section is untouched or sweep-only since
its last run); exit 3 = ALL BLOCKED. No build and no reforge: the ranking needs
only git and a line count.

<open-prs.json> is the open-PR list as JSON: [{number, headRefName, title}, ...].
Locally that is one `gh pr list --repo peterdrier/Humans --state open --limit 200
--json number,headRefName,title` call; a cloud session without gh writes the same
shape from its GitHub MCP tools. Each PR's changed files come from git, never the
API: `refs/pull/<n>/head` is fetched and diffed against origin/main (the API's file
list carries patch bodies and silently caps at 100 files). A fetch that fails stops
the selector: it cannot see in-flight work, so it must not pick.

Ranking:
- Age of the last doctor run in days plus the non-sweep share of the section
  rewritten since it (`CHURN_DAYS_PER_PERCENT` days per percent of code LOC
  changed, with denominator floored at `LOC_FLOOR` so small sections do not
  out-rank large rewrites on a handful of lines).
- Commits touching more than `SWEEP_COMMIT_MAX_SECTIONS` sections are treated as
  repo-wide sweeps and excluded from churn. A previously doctored section whose
  non-sweep code churn is below `MIN_REDOCTOR_CODE_CHURN` is deferred until it
  reaches `SWEEP_ONLY_MAX_AGE_DAYS` old.
- Open non-doctor PRs touching at most `FEATURE_ACTIVE_MAX_SECTIONS` sections
  apply a `-FEATURE_ACTIVE_PENALTY_DAYS` down-rank rather than a hard cliff; wider
  open PRs (sweeps, debt batches) do not mark sections feature-active.
- A section with no run yet ranks from the commit that created it with a full
  100% churn bonus once it is `NEW_SECTION_COOLDOWN_DAYS` old.

The blocked set also reads `origin`'s `section-doctor/*` branches directly (git,
not gh): a run that has pushed its Phase 2 marker but not yet opened its PR is
visible only there. Branches whose tip is older than BRANCH_MAX_AGE_DAYS are
ignored as strays (a maintainer deletes them).
"""
import argparse
import json
import os
import re
import subprocess
import sys
import time

REPO_ROOT = os.path.normpath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", ".."))
SECTIONS_DIR = os.path.join(REPO_ROOT, "src", "Sections")
BRANCH_MAX_AGE_DAYS = 3
CHURN_DAYS_PER_PERCENT = 1.0   # one percent of (floored) section LOC changed since its last run == one day of age
LOC_FLOOR = 2000               # floor on the churn denominator so tiny sections don't jump ahead of large rewrites
SWEEP_COMMIT_MAX_SECTIONS = 8  # commits touching more sections than this are repo-wide sweeps, not section churn
MIN_REDOCTOR_CODE_CHURN = 20   # re-doctors below this non-sweep code churn wait until SWEEP_ONLY_MAX_AGE_DAYS
SWEEP_ONLY_MAX_AGE_DAYS = 60   # quiet or sweep-only sections still cycle once they reach this age
FEATURE_ACTIVE_MAX_SECTIONS = 5  # open PRs wider than this are cross-cutting sweeps, not section feature work
FEATURE_ACTIVE_PENALTY_DAYS = 30.0  # soft down-rank for feature-active sections (replaces hard cliff)
NEW_SECTION_COOLDOWN_DAYS = 7
RUN_FILE_RE = re.compile(r"docs/health/runs/\d{4}-\d{2}-\d{2}-([A-Za-z0-9]+)")
CSPROJ_RE = re.compile(r"^src/Sections/Humans\.([A-Za-z0-9]+)/Humans\.\1\.csproj$")
DOCTOR_SUBJECT_RE = re.compile(r"^doctor\(", re.IGNORECASE)


def pr_files(pr):
    """Changed files of an open PR, from origin/pr/<n> (fetched by fetch_pr_heads)."""
    rc, out = run(["git", "diff", "--name-only", "origin/main...origin/pr/%s" % pr.get("number")])
    if rc != 0:
        sys.exit("cannot diff origin/pr/%s -- selection would be blind to in-flight work; stop" % pr.get("number"))
    return out.split()


def fetch_pr_heads(prs):
    """A selector that cannot see the open PRs' files cannot build the blocked set or the
    feature-active down-rank, so a failed fetch stops the run rather than selecting blind."""
    if not prs:
        return
    refs = ["+refs/pull/%s/head:refs/remotes/origin/pr/%s" % (pr["number"], pr["number"]) for pr in prs]
    rc, out = run(["git", "fetch", "--quiet", "origin"] + refs)
    if rc != 0:
        sys.exit("fetching refs/pull/*/head failed -- selection would be blind to in-flight work; stop\n" + out.strip())


def path_section(path):
    p = path.replace("\\", "/")
    m = re.match(r"src/Sections/Humans\.([A-Za-z0-9]+?)(?:\.Contracts)?/", p)
    if m:
        return m.group(1)
    m = re.match(r"tests/Humans\.([A-Za-z0-9]+)\.Tests/", p)
    if m:
        return m.group(1)
    m = re.match(r"docs/guide/([A-Za-z0-9]+)\.md$", p)
    return m.group(1) if m else None


def is_section_code_path(path, s):
    p = path.replace("\\", "/")
    roots = ("src/Sections/Humans.%s/" % s, "src/Sections/Humans.%s.Contracts/" % s)
    return p.startswith(roots) and p.endswith((".cs", ".cshtml"))


def run(cmd):
    try:
        p = subprocess.run(cmd, cwd=REPO_ROOT, capture_output=True, text=True, encoding="utf-8", errors="replace")
    except OSError as e:
        return 127, str(e)
    return p.returncode, p.stdout + p.stderr


def section_pool():
    """Active non-Contracts sections tracked on origin/main (ignores leftover local bin/obj dirs)."""
    rc, out = run(["git", "ls-tree", "-r", "--name-only", "origin/main", "--", "src/Sections"])
    if rc != 0:
        sys.exit("cannot list sections from origin/main: " + out.strip())
    return sorted({m.group(1) for line in out.splitlines() if (m := CSPROJ_RE.match(line))})


def section_loc(s):
    """Non-blank .cs/.cshtml lines of the section and its Contracts leaf -- the churn ratio's denominator."""
    loc = 0
    for suffix in ("", ".Contracts"):
        root_dir = os.path.join(SECTIONS_DIR, "Humans." + s + suffix)
        if not os.path.isdir(root_dir):
            continue
        for root, dirs, files in os.walk(root_dir):
            dirs[:] = [d for d in dirs if d not in ("bin", "obj")]
            for f in files:
                if f.endswith((".cs", ".cshtml")):
                    with open(os.path.join(root, f), encoding="utf-8", errors="ignore") as fh:
                        loc += sum(1 for line in fh if line.strip())
    return loc


def branch_blocked(pr_heads, warnings):
    """{section: 'branch <name>'} for origin's recent section-doctor/* branches that have no open PR."""
    blocked = {}
    rc, out = run(["git", "ls-remote", "--heads", "origin", "refs/heads/section-doctor/*"])
    if rc != 0:
        warnings.append("git ls-remote failed -- blocked set built from open PRs only")
        return blocked
    stray = [line.split()[1][len("refs/heads/"):] for line in out.splitlines() if line.strip()]
    stray = [b for b in stray if b not in pr_heads]
    if not stray:
        return blocked
    run(["git", "fetch", "--quiet", "origin"] + ["+refs/heads/%s:refs/remotes/origin/%s" % (b, b) for b in stray])
    cutoff = time.time() - BRANCH_MAX_AGE_DAYS * 86400
    for b in stray:
        rc, when = run(["git", "log", "-1", "--format=%ct", "origin/" + b])
        if rc != 0 or not when.strip() or int(when.strip()) < cutoff:
            continue
        rc, diff = run(["git", "diff", "--name-only", "origin/main...origin/" + b])
        sections = set()
        for path in diff.splitlines():
            m = RUN_FILE_RE.match(path)
            if m:
                sections.add(m.group(1))
            s = path_section(path)
            if s:
                sections.add(s)
        for s in sorted(sections):
            blocked.setdefault(s, "branch " + b)
    return blocked


def last_doctored(s):
    """(unix-time, sha, new?) of the origin/main commit that added the section's newest run file.
    Falls back to the latest `doctor(...)` commit touching `Docs/health.md` with `--follow`
    (so renamed sections keep their doctor clock without non-doctor sweeps resetting it),
    then (new=True) to the parent of the commit that created the section."""
    rc, out = run(["git", "log", "-1", "--diff-filter=A", "--format=%ct %H", "origin/main", "--",
                   "docs/health/runs/????-??-??-%s.md" % s, "docs/health/runs/????-??-??-%s-*.md" % s])
    if rc == 0 and out.strip():
        t, sha = out.strip().splitlines()[0].split()
        return int(t), sha, False

    rc, out = run(["git", "log", "--follow", "--format=%ct %H %s", "origin/main", "--",
                   "src/Sections/Humans.%s/Docs/health.md" % s])
    if rc == 0 and out.strip():
        for line in out.splitlines():
            parts = line.split(" ", 2)
            if len(parts) == 3 and DOCTOR_SUBJECT_RE.match(parts[2]):
                return int(parts[0]), parts[1], False

    rc, out = run(["git", "log", "--reverse", "--diff-filter=A", "--format=%ct %H", "origin/main", "--",
                   "src/Sections/Humans.%s" % s])
    if rc == 0 and out.strip():
        t, sha = out.strip().splitlines()[0].split()
        return int(t), sha + "^", True
    return None


def section_paths(s):
    """Everything Phase 3a inventories for the section."""
    return ["src/Sections/Humans." + s, "src/Sections/Humans." + s + ".Contracts",
            "tests/Humans." + s + ".Tests", "docs/guide/" + s + ".md"]


def compute_churn(doctored, ranked_pool):
    """{section: (total_any, total_code, nonsweep_any, nonsweep_code)} across non-merge
    commits in BASE..origin/main for each section. Commits touching more than
    SWEEP_COMMIT_MAX_SECTIONS sections are counted in total_* but excluded from nonsweep_*."""
    result = {s: [0, 0, 0, 0] for s in ranked_pool}
    existing = [s for s in ranked_pool if not doctored[s][2]]
    if not existing:
        return {s: tuple(v) for s, v in result.items()}

    # 1. Exact DAG-reachable non-merge commits per section since its last doctor commit.
    sec_shas = {}
    all_shas = set()
    for s in existing:
        rc, out = run(["git", "rev-list", "--no-merges", doctored[s][1] + "..origin/main", "--"] + section_paths(s))
        shas = out.split() if rc == 0 else []
        sec_shas[s] = shas
        all_shas.update(shas)

    if not all_shas:
        return {s: tuple(v) for s, v in result.items()}

    # 2. Score every referenced commit once to classify sweeps (>SWEEP_COMMIT_MAX_SECTIONS) and lines per section.
    commit_info = {}  # sha -> (is_sweep, {section: (any_lines, code_lines)})
    sha_list = sorted(all_shas)
    # Chunk to stay well under Windows command-line length limits.
    for i in range(0, len(sha_list), 200):
        chunk = sha_list[i:i + 200]
        rc, out = run(["git", "show", "--no-patch", "--numstat", "--format=COMMIT %H"] + chunk + [
            "--", "src/Sections", "tests", "docs/guide",
        ])
        if rc != 0:
            sys.exit("cannot inspect commit churn on origin/main: " + out.strip())
        cur_sha, per_sec = None, {}

        def flush():
            if cur_sha is not None:
                commit_info[cur_sha] = (len(per_sec) > SWEEP_COMMIT_MAX_SECTIONS, per_sec)

        for line in out.splitlines():
            if line.startswith("COMMIT "):
                flush()
                cur_sha, per_sec = line.split()[1], {}
            elif "\t" in line and cur_sha is not None:
                parts = line.split("\t")
                if len(parts) != 3:
                    continue
                n = int(parts[0]) + int(parts[1]) if parts[0].isdigit() and parts[1].isdigit() else 1
                path = parts[2]
                sec = path_section(path)
                if not sec:
                    continue
                a, c = per_sec.get(sec, (0, 0))
                per_sec[sec] = (a + n, c + (n if is_section_code_path(path, sec) else 0))
        flush()

    # 3. Aggregate per section.
    for s, shas in sec_shas.items():
        row = result[s]
        for sha in shas:
            info = commit_info.get(sha)
            if not info:
                continue
            is_sweep, per_sec = info
            a, c = per_sec.get(s, (0, 0))
            row[0] += a
            row[1] += c
            if not is_sweep:
                row[2] += a
                row[3] += c

    return {s: tuple(v) for s, v in result.items()}


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--prs", required=True)
    ap.add_argument("--blocked-only", action="store_true", help="print the blocked set and exit (for --section runs)")
    args = ap.parse_args()

    with open(args.prs, encoding="utf-8") as f:
        prs = json.load(f)

    # Every rank below is a git log over origin/main; a shallow clone (cloud containers) sees the
    # boundary commit as the birth of every file and would cool-down or drop the oldest sections.
    rc, out = run(["git", "rev-parse", "--is-shallow-repository"])
    if out.strip() == "true":
        rc, out = run(["git", "fetch", "--quiet", "--unshallow", "origin", "main"])
        if rc != 0:
            sys.exit("shallow clone and `git fetch --unshallow origin main` failed -- ranking would be wrong; stop\n" + out.strip())

    pool = section_pool()

    # PR titles spell the section however the run wrote it (`doctor(expenses)`); the pool is
    # spelled from the directory (`Expenses`). Map titles onto the pool's spelling so the
    # membership test below actually excludes the section.
    canonical = {s.casefold(): s for s in pool}

    blocked, warnings = {}, []
    fetch_pr_heads(prs)
    for pr in prs:
        if not (pr.get("headRefName") or "").startswith("section-doctor/"):
            continue
        m = re.match(r"doctor\(([^)]+)\)", pr.get("title") or "")
        if m:
            named = m.group(1).strip()
            section = canonical.get(named.casefold())
            if section is None:
                warnings.append("open run PR #%s names section %r, which is not a src/Sections project "
                                "-- blocking nothing" % (pr.get("number"), named))
                continue
            blocked[section] = "#%s" % pr["number"]
        else:
            touched = sorted({s for s in map(path_section, pr_files(pr)) if s and s in canonical.values()})
            for s in touched:
                blocked.setdefault(s, "#%s" % pr["number"])
            warnings.append("cannot parse section from open run PR #%s title %r -- blocked %s from its changed files"
                            % (pr.get("number"), pr.get("title"), ", ".join(touched) or "nothing"))
    for s, why in branch_blocked({pr.get("headRefName") for pr in prs}, warnings).items():
        if s in canonical.values():
            blocked.setdefault(s, why)

    def blocked_text():
        return ", ".join("%s (%s)" % kv for kv in sorted(blocked.items())) or "none"

    if args.blocked_only:
        print("blocked: " + blocked_text())
        for w in warnings:
            print("WARNING: " + w)
        return 0

    active_set = set()
    for pr in prs:
        if (pr.get("headRefName") or "").startswith("section-doctor/"):
            continue
        touched = {s for s in map(path_section, pr_files(pr)) if s in canonical.values()}
        if 0 < len(touched) <= FEATURE_ACTIVE_MAX_SECTIONS:
            active_set.update(touched)
    active = sorted(active_set)

    eligible = [s for s in pool if s not in blocked]
    if not eligible:
        print("ALL BLOCKED: every section has an open section-doctor PR or branch.")
        for s, n in sorted(blocked.items()):
            print("  %s -- %s" % (s, n))
        return 3

    doctored = {s: last_doctored(s) for s in eligible}
    now_t = time.time()
    cooling = sorted(s for s in eligible if doctored[s] and doctored[s][2]
                     and now_t - doctored[s][0] < NEW_SECTION_COOLDOWN_DAYS * 86400)
    ranked_pool = [s for s in eligible if doctored[s] and s not in cooling]

    churn_map = compute_churn(doctored, ranked_pool)
    loc = {s: section_loc(s) for s in ranked_pool}

    def age_days(s):
        return (now_t - doctored[s][0]) / 86400.0

    def is_candidate(s):
        if doctored[s][2]:
            return True
        total_any, _, _, nonsweep_code = churn_map[s]
        if total_any == 0:
            return False
        return nonsweep_code >= MIN_REDOCTOR_CODE_CHURN or age_days(s) >= SWEEP_ONLY_MAX_AGE_DAYS

    def priority(s):
        age = age_days(s)
        if doctored[s][2]:
            churn_pct = 100.0
        else:
            _, _, _, nonsweep_code = churn_map[s]
            churn_pct = 100.0 * nonsweep_code / max(loc[s], LOC_FLOOR)
        penalty = FEATURE_ACTIVE_PENALTY_DAYS if s in active_set else 0.0
        return age + CHURN_DAYS_PER_PERCENT * churn_pct - penalty

    stale = sorted((s for s in ranked_pool if is_candidate(s)), key=lambda s: -priority(s))

    for w in warnings:
        print("WARNING: " + w)
    print("pool=%d blocked=%s feature-active=%s cooling-down=%s"
          % (len(pool), blocked_text(), ", ".join(active) or "none", ", ".join(cooling) or "none"))
    for s in sorted(ranked_pool, key=lambda s: (s not in stale, -priority(s) if s in stale else -age_days(s))):
        total_any, _, _, nonsweep_code = churn_map[s]
        if s in stale:
            status = " churn=%d(all=%d) priority=%.0f" % (
                loc[s] if doctored[s][2] else nonsweep_code,
                loc[s] if doctored[s][2] else total_any,
                priority(s),
            )
        elif total_any == 0:
            status = " unchanged"
        else:
            status = " sweep-only/trivial(churn=%d,all=%d)" % (nonsweep_code, total_any)
        print("  %-24s loc=%-7d%s last-run=%s%s%s" % (
            s, loc[s], " [feature-active]" if s in active_set else "",
            "new " if doctored[s][2] else "", time.strftime("%Y-%m-%d", time.gmtime(doctored[s][0])),
            status))

    if stale:
        pick = stale[0]
        total_any, _, _, nonsweep_code = churn_map[pick]
        print("\nSECTION: %s" % pick)
        print("BASE: %s" % doctored[pick][1])
        print("RATIONALE: highest age-plus-churn priority among sections changed since their last run "
              "merged (%s %s, %d non-sweep code lines / %d total churn); Phase 3 diffs against BASE."
              % ("landed" if doctored[pick][2] else "last run",
                 time.strftime("%Y-%m-%d", time.gmtime(doctored[pick][0])),
                 loc[pick] if doctored[pick][2] else nonsweep_code,
                 loc[pick] if doctored[pick][2] else total_any))
    else:
        print("\nNOTHING CHANGED: every eligible section is unchanged or sweep-only since its last run.")
        return 2

    # Non-binding forecast: the next 4 picks if nothing else changes (each pick blocks itself).
    # Purely informational for the PR body; never stored, and later runs recompute from scratch.
    upcoming = [s for s in stale if s != pick][:4]
    print("UPCOMING: %s" % (", ".join(upcoming) or "none -- nothing else changed since its last run"))
    return 0


if __name__ == "__main__":
    sys.exit(main())
