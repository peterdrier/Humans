#!/usr/bin/env python3
"""Nightly score target: turn reforge surface-score JSON into the worker's brief and the PR section.

  score-target.py brief  START_JSON REFORGE_VERSION       -> section appended to the worker prompt
  score-target.py report START_JSON END_JSON REFORGE_VERSION -> section appended to the PR body

The wrapper measures; the worker never reports its own score.
"""
import json
import os
import sys

# The rules that price a smell. Every rule not listed here or named as a hotspot in
# debt-ladder.md (rung 14) is structural floor: never a reason for a change.
SMELL_RULES = (
    "internalWiderThanUse", "mutualSectionDependency", "exportedUnusedExternally",
    "actionDispatcher", "crossSectionFullService", "methodParameterOverflow",
    "mutationModeParameter", "writeCapableInterfaceUsedReadOnly", "parameterBagInput",
    "booleanParameter",
)


def setting(name):
    """A named setting; run-daily-debt.sh's CONFIG block holds the defaults."""
    value = float(os.environ[name])
    if not 0 <= value < float("inf"):
        raise ValueError(f"{name} must be a non-negative number")
    return value


def load(path):
    with open(path, encoding="utf-8-sig") as source:
        score = json.load(source)
    if score["build"]["degraded"] is not False:
        raise ValueError(f"{path}: reforge scored a degraded build")
    if not isinstance(score["total"], int) or not isinstance(score["byRule"], dict):
        raise ValueError(f"{path}: not a surface-score report")
    return score


def smell(score):
    return sum(score["byRule"].get(rule, 0) for rule in SMELL_RULES)


def plan(start):
    """Tonight's numbers, all derived from the start score and the named settings."""
    target_percent = setting("SCORE_TARGET_PERCENT")
    ceiling_percent = setting("SCORE_CEILING_PERCENT")
    floor = setting("SCORE_SMELL_FLOOR")
    return {
        "target_percent": target_percent, "ceiling_percent": ceiling_percent, "floor": floor,
        "target": round(start["total"] * target_percent / 100),
        "ceiling": round(start["total"] * ceiling_percent / 100),
        "smell": smell(start),
        "active": smell(start) >= floor and target_percent > 0,
    }


def brief(start_path, version):
    start = load(start_path)
    p = plan(start)
    reforge = os.environ["REFORGE_BIN"]
    rules = ", ".join(f"`{rule}` {start['byRule'].get(rule, 0):,}" for rule in SMELL_RULES)
    lines = [
        "## Tonight's score target", "",
        f"Measured by the wrapper on the base commit with reforge {version} "
        f"(scoringVersion {start.get('scoringVersion')}): total **{start['total']:,}** points.", "",
    ]
    if p["active"]:
        lines += [
            f"- Target: **{p['target']:,} points** off the total ({p['target_percent']:g}%). "
            "A target, never a quota: a miss is reported, not repaired with made-up work.",
            f"- Smell rules: {p['smell']:,} points (floor {p['floor']:g}): {rules}.",
        ]
    else:
        lines += [
            f"- **No points target tonight.** The smell rules hold {p['smell']:,} points, below the "
            f"floor of {p['floor']:g}: what is left of them is floor, so they are no longer a source.",
            "- Rung 14 may still take a `classSize` or CC 20+ hotspot under its bar. When none is "
            "workable the rung is drained and the night is ledger-only.",
        ]
    lines += [
        f"- Ceiling: rung 14's own commits move at most **{p['ceiling']:,} points** "
        f"({p['ceiling_percent']:g}%) tonight.",
        f"- Start baseline: `{start_path}`. Keep your own score files beside it, never in the checkout.",
        f"- Measure: `{reforge} stop; {reforge} surface-score --solution Humans.slnx --config "
        "reforge.surface-score.json --baseline <previous JSON> --format Json > <new JSON>` "
        "(a few minutes; once per rung-14 batch, not per file).",
    ]
    print("\n".join(lines))


def report(start_path, end_path, version):
    start, end = load(start_path), load(end_path)
    p = plan(start)
    delta = end["total"] - start["total"]
    lines = [
        "## Surface score", "",
        f"Measured by the wrapper with reforge {version} (scoringVersion {end.get('scoringVersion')}), "
        "base commit → final commit, so growth on `main` is not counted.", "",
        f"- Total: {start['total']:,} → {end['total']:,} ({delta:+,}).",
    ]
    if p["active"]:
        outcome = "**hit**" if -delta >= p["target"] else "**missed** (reported, not a failure)"
        lines.append(f"- Target: −{p['target']:,} ({p['target_percent']:g}%): {outcome}. "
                     f"Ceiling for score-motivated commits: −{p['ceiling']:,} ({p['ceiling_percent']:g}%).")
    else:
        lines.append(f"- Target: off. Smell rules started at {p['smell']:,}, below the floor of {p['floor']:g}.")
    lines.append(f"- Smell rules: {p['smell']:,} → {smell(end):,} (floor {p['floor']:g}).")
    gate = end.get("baseline") or {}
    if gate.get("verdict"):
        suspicious = len(end.get("suspiciousImprovements") or [])
        lines.append(f"- Reforge gate: {gate['verdict']} (surface {gate['surface']['delta']:+,}, "
                     f"implementation shape {gate['implementationShape']['delta']:+,})"
                     + (f"; **{suspicious} suspicious improvement(s)**, see the runner's score file." if suspicious else "."))
    changed = sorted(
        ((rule, start["byRule"].get(rule, 0), end["byRule"].get(rule, 0))
         for rule in set(start["byRule"]) | set(end["byRule"])),
        key=lambda row: (row[2] - row[1], row[0]))
    changed = [row for row in changed if row[1] != row[2]]
    if changed:
        lines += ["", "| Rule | Start | End | Δ |", "|---|---:|---:|---:|"]
        lines += [f"| {rule} | {before:,} | {after:,} | {after - before:+,} |" for rule, before, after in changed]
    else:
        lines += ["", "No rule changed."]
    print("\n".join(lines))


if __name__ == "__main__":
    try:
        {"brief": brief, "report": report}[sys.argv[1]](*sys.argv[2:])
    except (OSError, ValueError, KeyError, TypeError, IndexError) as error:
        print(f"score-target: {error}", file=sys.stderr)
        sys.exit(1)
