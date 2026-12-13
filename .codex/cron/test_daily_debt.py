"""Exercise the real wrapper with disposable Git repos and fake external tools."""
import json
import importlib.util
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import time
import unittest
from unittest.mock import Mock, patch

SOURCE = Path(__file__).resolve().parents[1]


spec = importlib.util.spec_from_file_location("run_goal", SOURCE / "cron/run-goal.py")
run_goal = importlib.util.module_from_spec(spec)
spec.loader.exec_module(run_goal)


class QuotaPolicyTests(unittest.TestCase):
    def snapshot(self, used, days_left=5.5, secondary=False):
        week = {"usedPercent": used, "windowDurationMins": 10080,
                "resetsAt": 1000000 + days_left * 86400}
        return {"rateLimitsByLimitId": {"codex": {
            "primary": {"usedPercent": 0, "windowDurationMins": 300} if secondary else week,
            "secondary": week if secondary else None}}}

    def test_one_and_half_days_allows_thirty_percent_exactly(self):
        for secondary in (False, True):
            self.assertIsNone(run_goal.quota_stop_reason(self.snapshot(30, secondary=secondary), 1000000))
            self.assertIn("cutoff", run_goal.quota_stop_reason(self.snapshot(31, secondary=secondary), 1000000))

    def test_window_start_and_end_and_reset_rollover(self):
        self.assertIsNone(run_goal.quota_stop_reason(self.snapshot(0, 7), 1000000))
        self.assertIsNone(run_goal.quota_stop_reason(self.snapshot(12, 7), 1000000))
        self.assertIn("cutoff", run_goal.quota_stop_reason(self.snapshot(13, 7), 1000000))
        self.assertIsNone(run_goal.quota_stop_reason(self.snapshot(83, 0.01), 1000000))
        self.assertIn("cutoff", run_goal.quota_stop_reason(self.snapshot(85, 0.01), 1000000))
        self.assertIn("stale", run_goal.quota_stop_reason(self.snapshot(0, 0), 1000000))

    def test_reported_post_reset_stop_gets_daily_allowance(self):
        self.assertIsNone(run_goal.quota_stop_reason(self.snapshot(1, 6.9925), 1000000))

    def test_cutoff_stays_fixed_until_weekly_reset(self):
        policy = {}
        self.assertIsNone(run_goal.quota_stop_reason(self.snapshot(12, 7), 1000000, policy))
        # Advancing half a day must not release more quota during this run.
        self.assertIn("cutoff", run_goal.quota_stop_reason(
            self.snapshot(13, 7), 1000000 + 43200, policy))
        self.assertIsNone(run_goal.quota_stop_reason(
            self.snapshot(12, 7), 1000000 + 43200, policy))

    def test_weekly_reset_replaces_previous_runs_cutoff(self):
        policy = {}
        self.assertIsNone(run_goal.quota_stop_reason(self.snapshot(30), 1000000, policy))
        self.assertIsNone(run_goal.quota_stop_reason(
            self.snapshot(12, 12.5), 1000000 + 5.5 * 86400, policy))
        self.assertIn("cutoff", run_goal.quota_stop_reason(
            self.snapshot(13, 12.5), 1000000 + 5.5 * 86400, policy))

    def test_new_run_releases_next_day_and_keeps_weekly_reserve(self):
        self.assertIsNone(run_goal.quota_stop_reason(self.snapshot(24, 6), 1000000, {}))
        self.assertIn("cutoff", run_goal.quota_stop_reason(self.snapshot(25, 6), 1000000, {}))
        self.assertIsNone(run_goal.quota_stop_reason(self.snapshot(84, 1), 1000000, {}))
        self.assertIn("cutoff", run_goal.quota_stop_reason(self.snapshot(85, 1), 1000000, {}))

    def test_missing_malformed_and_other_exhausted_window(self):
        self.assertIn("unavailable", run_goal.quota_stop_reason({}, 1000000))
        for used in (None, "17", True, -1, 101, float("nan"), 10**400):
            self.assertIn("invalid", run_goal.quota_stop_reason(self.snapshot(used), 1000000))
        snapshot = self.snapshot(0, secondary=True)
        snapshot["rateLimitsByLimitId"]["codex"]["primary"]["usedPercent"] = 100
        self.assertIn("exhausted", run_goal.quota_stop_reason(snapshot, 1000000))

    def test_malformed_other_window_stops_instead_of_aborting_the_runner(self):
        for window in ("unavailable", [1], 7, True, {},
                       *({"usedPercent": used} for used in
                         (None, "17", True, -1, 101, float("nan"), float("inf"), 10**400))):
            with self.subTest(window=window):
                snapshot = self.snapshot(0)
                snapshot["rateLimitsByLimitId"]["codex"]["secondary"] = window
                self.assertIn("invalid", run_goal.quota_stop_reason(snapshot, 1000000))

    def test_malformed_weekly_reset_stops_without_numeric_conversion_errors(self):
        for reset in (None, "tomorrow", True, float("nan"), float("inf"), 10**400):
            with self.subTest(reset=reset):
                snapshot = self.snapshot(0)
                snapshot["rateLimitsByLimitId"]["codex"]["primary"]["resetsAt"] = reset
                self.assertIn("invalid", run_goal.quota_stop_reason(snapshot, 1000000))

    def test_malformed_quota_containers_stop_instead_of_aborting_the_runner(self):
        for snapshot in (None, [], {"rateLimitsByLimitId": "unavailable"}, {"rateLimitsByLimitId": []},
                         {"rateLimitsByLimitId": {"codex": [1]}}, {"rateLimitsByLimitId": {"codex": []}},
                         {"rateLimits": "unavailable"}, {"rateLimits": []}):
            with self.subTest(snapshot=snapshot):
                self.assertIn("invalid", run_goal.quota_stop_reason(snapshot, 1000000))


class GoalFailureTests(unittest.TestCase):
    def event(self, method, **params):
        return {"method": method, "params": {"threadId": "same-thread", **params}}

    def failure(self, message="Selected model is at capacity. Please try a different model.",
                code="serverOverloaded"):
        # Actual server order: blocked notification precedes the failed turn detail.
        return [self.event("turn/started"),
                self.event("thread/goal/updated", goal={"status": "blocked"}),
                self.event("turn/completed", turn={"status": "failed", "error": {
                    "message": message, "codexErrorInfo": code}})]

    def run_events(self, events, deadline=1001000, repair=True, quota=False, tree_status=""):
        initial = [{"id": 1, "result": {}},
                   {"id": 2, "result": {"thread": {"id": "same-thread"}}},
                   {"id": 3, "result": {"goal": {"status": "active"}}}]
        if quota:
            initial.insert(1, {"id": 5, "result": QuotaPolicyTests().snapshot(0)})
        proc = Mock()
        proc.stdout = iter(json.dumps(event) + "\n" for event in initial + events)
        with tempfile.TemporaryDirectory() as directory:
            prompt = Path(directory) / "prompt"
            report = Path(directory) / "report"
            prompt.write_text("Repair only this gate")
            with patch.object(run_goal.subprocess, "Popen", return_value=proc), \
                 patch.object(run_goal.time, "sleep") as sleep, \
                 patch.object(run_goal.time, "time", return_value=1000000), \
                 patch.object(run_goal.subprocess, "check_output", return_value=tree_status), \
                 patch.dict(os.environ, WORK_DIR=directory, IGNORE_QUOTA_CUTOFF="0" if quota else "1"), \
                 patch("builtins.print"):
                result = run_goal.run(prompt, report, deadline, repair)
            requests = [json.loads(call.args[0]) for call in proc.stdin.write.call_args_list]
            return result, report.read_text() if report.exists() else "", requests, sleep.call_args_list

    def test_completed_round_requires_a_clean_tree_in_every_mode(self):
        for repair, quota in ((False, False), (True, False), (False, True)):
            with self.subTest(repair=repair, quota=quota):
                events = [self.event("thread/goal/updated", goal={"status": "complete"}),
                          self.event("item/completed", item={"type": "agentMessage", "phase": "final_answer",
                                                             "text": "Cumulative report"}),
                          self.event("turn/completed", turn={"status": "completed"})]

                with self.assertRaisesRegex(RuntimeError, "Completed round left uncommitted changes"):
                    self.run_events(events, repair=repair, quota=quota, tree_status=" M production.cs\n")

    def test_drained_report_returns_without_reactivating_goal(self):
        events = [self.event("thread/goal/updated", goal={"status": "complete"}),
                  self.event("item/completed", item={"type": "agentMessage", "phase": "final_answer",
                                                     "text": "Report\n\nStop: ledger drained"}),
                  self.event("turn/completed", turn={"status": "completed"})]

        result, report, requests, _ = self.run_events(events, repair=False)

        self.assertEqual(result, 4)
        self.assertIn("Stop: ledger drained", report)
        self.assertEqual(sum(x.get("method") == "thread/goal/set" for x in requests), 1)

    def test_completed_round_requires_a_report_even_with_quota_disabled(self):
        for repair in (False, True):
            with self.subTest(repair=repair):
                events = [self.event("thread/goal/updated", goal={"status": "complete"}),
                          self.event("turn/completed", turn={"status": "completed"})]

                with self.assertRaisesRegex(RuntimeError, "Completed round lacks cumulative report"):
                    self.run_events(events, repair=repair)

    def test_capacity_failure_retries_same_goal_and_recovers(self):
        events = self.failure() + [
            {"id": 5, "result": {"goal": {"status": "active"}}},
            self.event("turn/started"),
            self.event("thread/goal/updated", goal={"status": "complete"}),
            self.event("item/completed", item={"type": "agentMessage", "phase": "final_answer",
                                               "text": "Recovered cumulative report"}),
            self.event("turn/completed", turn={"status": "completed"})]
        result, report, requests, sleeps = self.run_events(events)
        self.assertIsNone(result)
        self.assertEqual([call.args for call in sleeps], [(180,)])
        self.assertIn("Recovered cumulative report", report)
        self.assertIn("Capacity retry 1/3", report)
        self.assertIn("model is at capacity", report)
        self.assertIn("Gate repair completed", report)
        goals = [r["params"] for r in requests if r["method"] == "thread/goal/set"]
        self.assertEqual(len(goals), 2)
        self.assertEqual(goals[0]["objective"], goals[1]["objective"])
        self.assertTrue(all(g["threadId"] == "same-thread" for g in goals))
        self.assertIn("original deadline remains 1001000", requests[-1]["params"]["input"][0]["text"])

    def test_capacity_retries_are_bounded_and_explain_exhaustion(self):
        events = []
        for attempt in range(4):
            events += self.failure()
            if attempt < 3:
                events.append({"id": 5 + attempt * 2, "result": {"goal": {"status": "active"}}})
        result, report, requests, sleeps = self.run_events(events)
        self.assertEqual(result, 2)
        self.assertEqual(len(sleeps), 3)
        self.assertIn("capacity retries exhausted", report)
        self.assertIn("serverOverloaded", report)
        self.assertEqual(sum(r["method"] == "thread/start" for r in requests), 1)

    def test_deadline_prevents_capacity_retry(self):
        result, report, _, sleeps = self.run_events(self.failure(), deadline=1000100)
        self.assertEqual(result, 2)
        self.assertEqual(sleeps, [])
        self.assertIn("insufficient time before original deadline", report)

    def test_capacity_retry_rechecks_quota_before_reactivating_goal(self):
        events = self.failure() + [
            {"id": 6, "result": QuotaPolicyTests().snapshot(100)}]
        result, report, requests, sleeps = self.run_events(events, repair=False, quota=True)
        self.assertEqual(result, 2)
        self.assertEqual(len(sleeps), 1)
        self.assertIn("weekly quota cutoff", report)
        self.assertIn("model is at capacity", report)
        self.assertEqual(sum(r["method"] == "account/rateLimits/read" for r in requests), 2)
        self.assertEqual(sum(r["method"] == "thread/goal/set" for r in requests), 1)

    def test_capacity_retry_recovers_in_nightly_mode(self):
        events = self.failure() + [
            {"id": 6, "result": QuotaPolicyTests().snapshot(0)},
            {"id": 7, "result": {"goal": {"status": "active"}}},
            self.event("turn/started"),
            self.event("thread/goal/updated", goal={"status": "complete"}),
            self.event("item/completed", item={"type": "agentMessage", "phase": "final_answer",
                                               "text": "Recovered nightly report"}),
            self.event("turn/completed", turn={"status": "completed"}),
            {"id": 9, "result": QuotaPolicyTests().snapshot(100)}]
        result, report, requests, _ = self.run_events(events, repair=False, quota=True)
        self.assertEqual(result, 3)
        self.assertIn("Recovered nightly report", report)
        turns = [r for r in requests if r["method"] == "turn/start"]
        self.assertEqual(len(turns), 2)
        self.assertIn("Retry the interrupted batch", turns[-1]["params"]["input"][0]["text"])
        self.assertIn("original deadline remains 1001000", turns[-1]["params"]["input"][0]["text"])

    def test_blocked_later_turn_preserves_previous_cumulative_report(self):
        events = [self.event("item/completed", item={"type": "agentMessage", "phase": "final_answer",
                                                   "text": "Previous cumulative report"}),
                  self.event("turn/completed", turn={"status": "completed"})]
        events += self.failure("Needs maintainer decision", "other")
        result, report, _, _ = self.run_events(events)
        self.assertEqual(result, 2)
        self.assertIn("Previous cumulative report", report)
        self.assertIn("Needs maintainer decision", report)

    def test_recovered_capacity_error_does_not_retry_deliberate_blocker(self):
        events = [
            self.event("turn/started"),
            self.event("error", willRetry=True, error={
                "message": "Selected model is at capacity.", "codexErrorInfo": "serverOverloaded"}),
            self.event("thread/goal/updated", goal={"status": "blocked"}),
            self.event("item/completed", item={"type": "agentMessage", "phase": "final_answer",
                                               "text": "Needs maintainer decision"}),
            self.event("turn/completed", turn={"status": "completed", "error": None})]
        result, report, requests, sleeps = self.run_events(events)
        self.assertEqual(result, 2)
        self.assertEqual(sleeps, [])
        self.assertIn("Needs maintainer decision", report)
        self.assertNotIn("capacity", report)
        self.assertEqual(sum(r["method"] == "thread/goal/set" for r in requests), 1)

    def test_completed_blocker_uses_agent_message_over_error_notification(self):
        events = [
            self.event("turn/started"),
            self.event("error", willRetry=False, error={
                "message": "Old transport error", "codexErrorInfo": "other"}),
            self.event("thread/goal/updated", goal={"status": "blocked"}),
            self.event("item/completed", item={"type": "agentMessage", "phase": "final_answer",
                                               "text": "Needs maintainer decision"}),
            self.event("turn/completed", turn={"status": "completed", "error": None})]
        result, report, _, sleeps = self.run_events(events)
        self.assertEqual(result, 2)
        self.assertEqual(sleeps, [])
        self.assertIn("Needs maintainer decision", report)
        self.assertNotIn("Old transport error", report)

    def test_terminal_capacity_notification_still_retries_failed_turn(self):
        events = [
            self.event("turn/started"),
            self.event("error", willRetry=False, error={
                "message": "Selected model is at capacity.", "codexErrorInfo": "serverOverloaded"}),
            self.event("thread/goal/updated", goal={"status": "blocked"}),
            self.event("turn/completed", turn={"status": "failed", "error": None}),
            {"id": 5, "result": {"goal": {"status": "active"}}},
            self.event("turn/started"),
            self.event("thread/goal/updated", goal={"status": "complete"}),
            self.event("item/completed", item={"type": "agentMessage", "phase": "final_answer",
                                               "text": "Recovered report"}),
            self.event("turn/completed", turn={"status": "completed"})]
        result, report, _, sleeps = self.run_events(events)
        self.assertIsNone(result)
        self.assertEqual([call.args for call in sleeps], [(180,)])
        self.assertIn("Recovered report", report)

    def test_noncapacity_blocker_is_reported_without_retry(self):
        result, report, _, sleeps = self.run_events(self.failure("Authentication expired", "unauthorized"))
        self.assertEqual(result, 2)
        self.assertEqual(sleeps, [])
        self.assertIn("unauthorized: Authentication expired", report)


class LatestRunnerTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix="humans-latest-runner-")
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.seed = self.root / "seed"
        self.seed.mkdir()
        self.git(self.seed, "init", "-qb", "main")
        self.git(self.seed, "config", "user.name", "Runner test")
        self.git(self.seed, "config", "user.email", "runner@example.invalid")
        (self.seed / ".codex/cron").mkdir(parents=True)
        (self.seed / ".codex/prompts").mkdir()
        self.revision("first")
        self.home = self.root / "runner"
        self.home.mkdir()
        self.git(self.root, "clone", str(self.seed), str(self.home / "clone"))
        (self.home / "clone/.codex/cron/debt-runner.env").write_text("fixture")

    @staticmethod
    def git(cwd, *args):
        return subprocess.run(["git", *args], cwd=cwd, check=True,
                              capture_output=True, text=True).stdout.strip()

    def revision(self, value):
        (self.seed / ".codex/prompts/daily-debt.md").write_text(value)
        (self.seed / ".codex/cron/run-daily-debt.sh").write_text(
            'set -eu\ncd "$(dirname "$0")"\n'
            'if flock -n "$DEBT_RUNNER_HOME/.bootstrap.lock" true; then exit 31; fi\n'
            f'printf "{value}:"\ncat ../prompts/daily-debt.md\n'
            'printf ":"\ncat debt-runner.env\n')
        self.git(self.seed, "add", ".")
        self.git(self.seed, "commit", "-qm", value)
        return self.git(self.seed, "rev-parse", "HEAD")

    def launch(self):
        return subprocess.run(["bash", str(SOURCE / "cron/run-latest-debt.sh")],
                              env=dict(os.environ, DEBT_RUNNER_HOME=str(self.home)),
                              capture_output=True, text=True, timeout=20)

    def test_fetches_new_main_and_keeps_matching_runner_and_prompt(self):
        old_head = self.git(self.home / "clone", "rev-parse", "HEAD")
        first = self.launch()
        self.assertEqual(first.returncode, 0, first.stderr)
        self.assertIn("first:first:fixture", first.stdout)
        new_head = self.revision("second")
        second = self.launch()
        self.assertEqual(second.returncode, 0, second.stderr)
        self.assertIn("revision=" + new_head, second.stdout)
        self.assertIn("second:second:fixture", second.stdout)
        self.assertEqual(self.git(self.home / "clone", "rev-parse", "HEAD"), old_head)
        self.assertEqual((self.home / "releases" / old_head / ".codex/prompts/daily-debt.md").read_text(), "first")
        self.assertEqual(self.launch().returncode, 0)

    def test_fetch_failure_does_not_execute_previous_release(self):
        self.assertEqual(self.launch().returncode, 0)
        self.git(self.home / "clone", "remote", "set-url", "origin", str(self.root / "missing"))
        result = self.launch()
        self.assertNotEqual(result.returncode, 0)
        self.assertNotIn("first:first", result.stdout)
        self.assertIn("no stale runner fallback", result.stderr)

    def test_incomplete_release_is_never_published_or_executed(self):
        (self.seed / ".codex/cron/run-daily-debt.sh").unlink()
        self.git(self.seed, "add", "-u")
        self.git(self.seed, "commit", "-qm", "missing runner")
        revision = self.git(self.seed, "rev-parse", "HEAD")
        result = self.launch()
        self.assertNotEqual(result.returncode, 0)
        self.assertFalse((self.home / "releases" / revision).exists())
        self.assertNotIn("Starting debt runner", result.stdout)

    def test_overlapping_launcher_skips_without_starting_worker(self):
        import fcntl
        with (self.home / ".bootstrap.lock").open("w") as lock:
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
            result = self.launch()
        self.assertEqual(result.returncode, 0)
        self.assertIn("bootstrap lock", result.stdout)
        self.assertNotIn("first:first", result.stdout)


class DailyDebtTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix="humans-debt-test-")
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.clone = self.root / "clone"
        self.calls = self.root / "calls.jsonl"
        self.clock = self.root / "clock"
        self.clock.write_text(str(int(time.time()) - 90))
        seed = self.root / "seed"
        seed.mkdir()
        (seed / ".github").mkdir()
        (seed / ".github/pull_request_template.md").write_text("UNFILLED TEMPLATE\n- [ ] placeholder\n")
        (seed / "docs/architecture").mkdir(parents=True)
        (seed / "docs/architecture/debt-ledger.yml").write_text(
            "inbox:\n  - id: CENTRAL-1\n  - id: CENTRAL-2\nthemes:\n  - id: some-theme\n")
        (seed / "tests").mkdir()
        (seed / "tests/FixtureTests.cs").write_text("".join(f"line {i}\n" for i in range(10)))
        shutil.copytree(SOURCE / "cron", seed / ".codex/cron",
                        ignore=shutil.ignore_patterns("debt-runner.env", "__pycache__"))
        shutil.copytree(SOURCE / "prompts", seed / ".codex/prompts")
        self.git(seed, "init", "-b", "main")
        self.git(seed, "config", "user.name", "Runner test")
        self.git(seed, "config", "user.email", "runner@example.invalid")
        self.git(seed, "add", ".")
        self.git(seed, "commit", "-qm", "Fixture")
        self.remote = self.root / "remote.git"
        self.git(self.root, "clone", "--bare", str(seed), str(self.remote))
        self.git(self.root, "clone", str(self.remote), str(self.clone))
        self.git(self.clone, "config", "user.name", "Runner test")
        self.git(self.clone, "config", "user.email", "runner@example.invalid")
        (self.clone / ".codex-runner-clone").touch()
        # The production marker/config are ignored; keep this fixture identical.
        with (self.clone / ".git/info/exclude").open("a") as f:
            f.write("\n.codex-runner-clone\n.codex/cron/debt-runner.env\n")
        binary = self.root / "bin"
        binary.mkdir()
        script = binary / "stub"
        script.write_text('''#!/usr/bin/env python3
import json, os, pathlib, subprocess, sys, time
name = pathlib.Path(sys.argv[0]).name
args = sys.argv[1:]
root = pathlib.Path(os.environ["FIXTURE"])
scenario = os.environ["SCENARIO"]
if name == "date":
    if args == ["-u", "+%s"]:
        print((root / "clock").read_text())
    else:
        os.execv("/bin/date", ["date", *args])
    sys.exit()
if "--version" in args:
    print(name + " fixture")
    sys.exit()
with (root / "calls.jsonl").open("a") as f:
    f.write(json.dumps([name, *args]) + "\\n")
if name == "gh":
    if args[:2] == ["pr", "create"]:
        body = pathlib.Path(args[args.index("--body-file") + 1]).read_text()
        (root / "pr-body").write_text(body)
        assert len(body.encode("utf-8")) <= 65536, "GitHub PR body limit exceeded"
        if scenario == "pr-create-failure":
            sys.exit(1)
        print("https://example.invalid/pull/1")
    if args[:2] == ["pr", "comment"]:
        (root / "pr-comment").write_text(pathlib.Path(args[args.index("--body-file") + 1]).read_text())
        if scenario == "comment-failure":
            sys.exit(1)
    sys.exit()
if name == "reforge":
    if args[0] == "stop":
        if scenario == "score-stop-hangs":
            time.sleep(30)
        sys.exit()
    assert args[:3] == ["surface-score", "--solution", "Humans.slnx"]
    end = "--baseline" in args
    if scenario == "score-litters-then-fails":
        pathlib.Path("reforge-cache.tmp").write_text("left behind")
    if scenario in ("score-failure", "score-litters-then-fails") or (end and scenario == "score-end-failure"):
        sys.exit(2)
    if scenario == "score-slow":
        time.sleep(30)
    if scenario == "score-garbage":
        print("not json")
        sys.exit()
    if scenario == "score-litters" or (end and scenario == "score-end-litters"):
        pathlib.Path("reforge-cache.tmp").write_text("left behind")
    # The score is a function of the checked-out tree: 150 points off per fix file the
    # worker committed. Scoring the same commit twice can never show a drop.
    smell = 100 if scenario == "score-floor" else 2000
    drop = min(smell, 150 * len(list(pathlib.Path("src").glob("Fix*.cs"))))
    report = {"scoringVersion": 6, "total": 80000 - drop, "surfaceTotal": smell - drop,
              "implementationShapeTotal": 80000 - smell,
              "build": {"degraded": scenario == "score-degraded"},
              "byRule": {"methodCount": 80000 - smell, "booleanParameter": smell - drop}}
    if end and scenario != "score-no-comparison":
        base = json.loads(pathlib.Path(args[args.index("--baseline") + 1]).read_text())
        report["baseline"] = {
            "verdict": "improved", "lowConfidence": True if scenario == "score-low-confidence" else None,
            "surface": {"base": base["surfaceTotal"], "now": report["surfaceTotal"],
                        "delta": report["surfaceTotal"] - base["surfaceTotal"]},
            "implementationShape": {"base": base["implementationShapeTotal"],
                                    "now": report["implementationShapeTotal"], "delta": 0}}
        if scenario == "score-suspicious":
            report["suspiciousImprovements"] = [{"scope": "Tickets", "message": "surface fell, shape rose"}]
    if end and scenario == "score-version-changed":
        report["scoringVersion"] = 7
    print(json.dumps(report))
    sys.exit()
if name == "dotnet":
    assert os.environ["VSTestTestCaseFilter"] == "FullyQualifiedName!~Humans.Integration.Tests"
    if args[0] == "test":
        assert args[args.index("--filter") + 1] == os.environ["VSTestTestCaseFilter"]
    failed = scenario == args[0] + "-failure" or (
        scenario == "test-build-regression" and (
            (args[0] == "test" and not (root / "repaired").exists()) or
            (args[0] == "build" and (root / "repaired").exists()))) or (
        args[0] == "build" and (
            (scenario in ("build-repair", "giant-build-repair", "repair-dirty") and not (root / "repaired").exists()) or
            scenario == "giant-build-failure" or
            (scenario == "build-second-repair" and int((root / "sessions-started").read_text()) < 3)))
    if failed:
        print("Fixture.cs(1,1): error CS1234: repair this compilation failure")
        if scenario.startswith("giant-"):
            print("Long diagnostic starts: " + "x" * 1200000 + " :diagnostic ends")
    sys.exit(1 if failed else 0)
if args[:2] == ["login", "status"]:
    sys.exit()
assert args[:2] == ["app-server", "--stdio"]
assert args[args.index("--enable") + 1] == "goals"
helper_config = [args[i + 1] for i, arg in enumerate(args) if arg == "-c"]
assert "agents.enabled=true" in helper_config
assert 'agents.default_subagent_model="gpt-6-luna"' in helper_config
assert 'agents.default_subagent_reasoning_effort="medium"' in helper_config
count_file = root / "sessions-started"
count = int(count_file.read_text()) if count_file.exists() else 0
count_file.write_text(str(count + 1))
thread = "fixture-thread" if count == 0 else "fixture-repair" + (str(count) if count > 1 else "")
started = 0
quota_reads = 0
weekly_reset = time.time() + 5.5 * 86400
objective = None

def emit(method, params):
    print(json.dumps({"method": method, "params": dict(threadId=thread, **params)}), flush=True)

def commit(turn):
    if scenario == "start-file-edited" and turn == 1:
        for start in pathlib.Path(os.environ["LOG_DIR"]).glob("score-start-*.json"):
            start.write_text(start.read_text().replace("80000", "90000"))
    if scenario == "config-changed" and turn == 1:
        pathlib.Path("reforge.surface-score.json").write_text("{}")
        subprocess.run(["git", "add", "reforge.surface-score.json"], check=True, stdout=sys.stderr)
    if scenario in ("drained-tests-shrink", "drained-tests-grow"):
        tests = pathlib.Path("tests/FixtureTests.cs")
        lines = tests.read_text().splitlines(keepends=True)
        tests.write_text("".join(lines[:4] if scenario.endswith("shrink") else lines * 2))
        subprocess.run(["git", "commit", "-qam", "Tests " + str(turn)], check=True, stdout=sys.stderr)
        return
    path = pathlib.Path("src/Sections/Fixture/Docs/debt.yml" if scenario == "ledger" else "src/Fix" + str(turn) + ".cs")
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(str(turn))
    subprocess.run(["git", "add", str(path)], check=True, stdout=sys.stderr)
    if turn == 1 and scenario not in ("ledger", "ledger-grows"):
        ledger = pathlib.Path("docs/architecture/debt-ledger.yml")
        ledger.write_text(ledger.read_text().replace("  - id: CENTRAL-2\\n", ""))
        subprocess.run(["git", "add", str(ledger)], check=True, stdout=sys.stderr)
    subprocess.run(["git", "commit", "-qm", "Fix " + str(turn),
                    *(["-m", "Score: booleanParameter — flag split"] if turn == 2 else [])],
                   check=True, stdout=sys.stderr)
    if scenario in ("dirty", "blocked-dirty"):
        path.write_text("unfinished")

for line in sys.stdin:
    request = json.loads(line)
    method = request.get("method")
    params = request.get("params", {})
    with (root / "requests.jsonl").open("a") as f:
        f.write(json.dumps(request) + "\\n")
    if method == "initialized":
        continue
    if method == "initialize":
        result = {}
    elif method == "account/rateLimits/read":
        quota_reads += 1
        if scenario == "quota-error" or (scenario == "quota-error-after-round" and quota_reads > 1):
            print(json.dumps({"id": request["id"], "error": {"code": -32000, "message": "fixture quota unavailable"}}), flush=True)
            continue
        used = 31 if scenario == "quota-skip" or quota_reads > (2 if scenario == "quota-continue" else 1) else 0
        result = {"rateLimits": {"primary": {"usedPercent": used, "windowDurationMins": 10080,
                  "resetsAt": weekly_reset}}}
    elif method == "thread/start":
        assert params["sandbox"] == "danger-full-access"
        assert params["approvalPolicy"] == "never"
        result = {"thread": {"id": thread}}
    elif method == "thread/goal/set":
        assert "tokenBudget" not in params
        assert ("cap, not a target" in params["objective"]) == (thread.startswith("fixture-repair"))
        assert ("one coherent fix or batch per round" in params["objective"]) == (not thread.startswith("fixture-repair"))
        if objective is None:
            objective = params["objective"]
        else:
            assert params["objective"] == objective
            assert params["status"] == "active"
            assert params["threadId"] == thread
        result = {"goal": {"status": "active"}}
    elif method == "turn/start":
        started += 1
        if scenario.startswith("quota-"):
            print(json.dumps({"id": request["id"], "result": {}}), flush=True)
            emit("turn/started", {"turn": {"id": str(started)}})
            commit(started)
            emit("thread/goal/updated", {"goal": {"status": "complete"}})
            emit("item/completed", {"item": {"type": "agentMessage", "phase": "final_answer", "text": "Cumulative fixes: " + str(started)}})
            emit("turn/completed", {"turn": {"status": "completed"}})
            continue
        if scenario.startswith("drained") and not thread.startswith("fixture-repair"):
            print(json.dumps({"id": request["id"], "result": {}}), flush=True)
            emit("turn/started", {"turn": {"id": "drained"}})
            if scenario != "drained-empty":
                commit(1)
            emit("thread/goal/updated", {"goal": {"status": "complete"}})
            emit("item/completed", {"item": {"type": "agentMessage", "phase": "final_answer",
                                             "text": "Cumulative fixes: 1\\n\\nStop: ledger drained"}})
            emit("turn/completed", {"turn": {"status": "completed"}})
            continue
        if started > 1:
            assert scenario.startswith("early-")
            assert params["threadId"] == thread
            assert "deadline" in params["input"][0]["text"]
            assert not (root / "pr-body").exists()
            print(json.dumps({"id": request["id"], "result": {}}), flush=True)
            emit("turn/started", {"turn": {"id": "resumed"}})
            if scenario == "early-repeated" and started == 2:
                emit("thread/goal/updated", {"goal": {"status": "complete"}})
                emit("item/completed", {"item": {"type": "agentMessage", "phase": "final_answer", "text": "Cumulative fixes: 2"}})
                emit("turn/completed", {"turn": {"status": "completed"}})
                continue
            deadline = int((root / "clock").read_text()) + 3
            time.sleep(max(0, deadline - time.time()) + 0.05)
            commit(3)
            (root / "clock").write_text(str(deadline + 1))
            emit("thread/goal/updated", {"goal": {"status": "complete"}})
            emit("item/completed", {"item": {"type": "agentMessage", "phase": "final_answer", "text": "Cumulative fixes: 3"}})
            emit("turn/completed", {"turn": {"status": "completed"}})
            continue
        prompt = params["input"][0]["text"]
        if thread.startswith("fixture-repair"):
            assert len(prompt.encode("utf-8")) < 30000
            assert "error CS1234: repair this compilation failure" in prompt
            assert "event-payload" not in prompt
            print(json.dumps({"id": request["id"], "result": {}}), flush=True)
            time.sleep(2)
            commit(3 + count)
            if scenario == "repair-dirty":
                pathlib.Path("src/Fix" + str(3 + count) + ".cs").write_text("unfinished repair")
            (root / "repaired").touch()
            (root / "clock").write_text(str(int(time.time()) + 2))
            emit("thread/goal/updated", {"goal": {"status": "complete"}})
            emit("item/completed", {"item": {"type": "agentMessage", "phase": "final_answer", "text": "Gate repaired"}})
            emit("turn/completed", {"turn": {"status": "completed"}})
            continue
        assert "__WORK_" not in prompt
        assert "get_goal" in prompt
        assert "wrapper checks live account quota" in prompt
        result = {}
    else:
        raise AssertionError(method)
    print(json.dumps({"id": request["id"], "result": result}), flush=True)
    if method != "turn/start":
        continue
    commit(1)
    emit("turn/started", {"turn": {"id": "first"}})
    emit("thread/goal/updated", {"goal": {"status": "active"}})
    emit("item/completed", {"item": {"type": "agentMessage", "phase": "final_answer", "text": "First fix done; goal active"}})
    emit("turn/completed", {"turn": {"status": "completed"}})
    # Simulate Codex's own next turn, without reading any new user request.
    assert not (root / "pr-body").exists()
    emit("turn/started", {"turn": {"id": "second"}})
    if scenario == "codex-failure":
        sys.exit(17)
    commit(2)
    if not scenario.startswith("early-"):
        (root / "clock").write_text(str(int((root / "clock").read_text()) + 91))
    emit("thread/goal/updated", {"goal": {"status": "blocked" if scenario.startswith("blocked") else "complete"}})
    if scenario.startswith("giant-"):
        emit("item/completed", {"item": {"type": "commandExecution", "aggregatedOutput": "event-payload" * 100000}})
    if scenario != "missing-report":
        report = "Cumulative fixes: 2"
        if scenario in ("oversized-report", "giant-build-failure"):
            report += "\\n" + "é🐱" * 100000
        emit("item/completed", {"item": {"type": "agentMessage", "phase": "final_answer", "text": report}})
    if scenario == "early-deadline-race":
        time.sleep(max(0, int((root / "clock").read_text()) + 3 - time.time()) + 0.05)
    if scenario.startswith("blocked"):
        emit("turn/completed", {"turn": {"status": "failed", "error": {
            "message": "Fixture dependency unavailable", "codexErrorInfo": "other"}}})
    else:
        emit("turn/completed", {"turn": {"status": "completed"}})
''')
        script.chmod(0o755)
        for name in ("codex", "gh", "dotnet", "date", "reforge"):
            (binary / name).symlink_to(script)
        calculator = self.root / "spend.py"
        calculator.write_text("import sys\nprint('Agent cost for ' + sys.argv[1])\n")
        self.env = dict(os.environ, SPEND_SCRIPT=str(calculator), PATH=f"{binary}:{os.environ['PATH']}",
                        FIXTURE=str(self.root), REPO_URL=str(self.remote),
                        WORK_DIR=str(self.clone), LOG_DIR=str(self.root / "logs"),
                        TIME_BUDGET="90s", CODEX_DANGEROUS="1",
                        GATE_REPAIR_ATTEMPTS="0", IGNORE_QUOTA_CUTOFF="1",
                        # Scoring is opt-in per test: most scenarios run without reforge.
                        REFORGE_BIN=str(self.root / "reforge-not-installed"))

    @staticmethod
    def git(cwd, *args):
        return subprocess.run(["git", *args], cwd=cwd, check=True,
                              capture_output=True, text=True).stdout

    def run_scenario(self, scenario, runner=None):
        result = subprocess.run(["bash", str(runner or self.clone / ".codex/cron/run-daily-debt.sh")],
                                cwd=self.clone, env=dict(self.env, SCENARIO=scenario),
                                capture_output=True, text=True, timeout=20)
        calls = [json.loads(x) for x in self.calls.read_text().splitlines()] if self.calls.exists() else []
        published = [x for x in calls if x[:3] == ["gh", "pr", "create"]]
        return result, calls, published

    def first_prompt(self):
        requests = [json.loads(x) for x in (self.root / "requests.jsonl").read_text().splitlines()]
        return next(x for x in requests if x["method"] == "turn/start")["params"]["input"][0]["text"]

    def test_score_is_measured_from_the_same_base_and_reported(self):
        self.env["REFORGE_BIN"] = "reforge"
        result, calls, published = self.run_scenario("score-hit")
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertEqual(len(published), 1)
        self.assertNotIn("--draft", published[0])
        self.assertIn("tool: reforge ->", result.stdout)
        prompt = self.first_prompt()
        self.assertIn("## Tonight's score target", prompt)
        self.assertIn("total **80,000** points", prompt)
        self.assertIn("Target: **200 points**", prompt)
        self.assertIn("at most **400 points**", prompt)
        self.assertIn("score-start-", prompt)
        body = (self.root / "pr-body").read_text()
        self.assertIn("## Surface score", body)
        self.assertIn("- Total: 80,000 → 79,700 (-300).", body)
        self.assertIn("- Target: −200 (0.25%): **hit**.", body)
        self.assertIn("- Smell rules: 2,000 → 1,700 (floor 750).", body)
        self.assertIn("| booleanParameter | 2,000 | 1,700 | -300 |", body)
        self.assertNotIn("| methodCount |", body)
        self.assertIn("Score-motivated commits (a `Score:` line): 1.", body)
        self.assertIn("- Reforge gate for the whole night: improved (surface -300, implementation shape +0).", body)
        scores = [x for x in calls if x[:2] == ["reforge", "surface-score"]]
        self.assertEqual(["--baseline" in x for x in scores], [False, True])
        self.assertTrue(all("--all" in x for x in scores))
        start = next((self.root / "logs").glob("score-start-*.json"))
        self.assertEqual(scores[1][scores[1].index("--baseline") + 1], str(start))
        # The start score is the base commit's and the end score the pushed commit's.
        self.assertEqual(json.loads(start.read_text())["total"], 80000)
        self.assertEqual(json.loads(next((self.root / "logs").glob("score-end-*.json")).read_text())["total"], 79700)
        self.assertEqual(self.git(self.clone, "status", "--porcelain"), "")
        # Scored before the work window opens and again only after the gate passed.
        self.assertEqual([x[1] for x in calls if x[0] == "dotnet"], ["restore", "build", "test", "restore"])

    def test_missed_target_is_reported_and_still_publishes_ready(self):
        self.env.update(REFORGE_BIN="reforge", SCORE_TARGET_PERCENT="1", SCORE_CEILING_PERCENT="2")
        result, _, published = self.run_scenario("score-hit")
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertEqual(len(published), 1)
        self.assertNotIn("--draft", published[0])
        self.assertIn("Target: **800 points**", self.first_prompt())
        self.assertIn("- Target: −800 (1%): **missed** (reported, not a failure).", (self.root / "pr-body").read_text())

    def test_smell_floor_switches_the_target_off(self):
        self.env["REFORGE_BIN"] = "reforge"
        result, _, published = self.run_scenario("score-floor")
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertEqual(len(published), 1)
        prompt = self.first_prompt()
        self.assertIn("No points target tonight", prompt)
        self.assertNotIn("Target: **", prompt)
        body = (self.root / "pr-body").read_text()
        self.assertIn("- Target: off. Smell rules started at 100, below the floor of 750.", body)
        self.assertNotIn("missed", body)

    def test_no_start_score_means_no_target_and_still_publishes(self):
        for scenario in ("not-installed", "score-failure", "score-degraded", "score-garbage", "score-slow",
                         "score-stop-hangs", "score-litters", "score-litters-then-fails", "restore-failure",
                         "bad-setting", "zero-timeout"):
            with self.subTest(scenario=scenario):
                if scenario != "not-installed":
                    self.setUp()
                    self.env["REFORGE_BIN"] = "reforge"
                if scenario in ("score-slow", "score-stop-hangs"):
                    self.env["SCORE_TIMEOUT"] = "1s"
                if scenario == "bad-setting":
                    self.env["SCORE_SMELL_FLOOR"] = "lots"
                if scenario == "zero-timeout":
                    self.env["SCORE_TIMEOUT"] = "0"
                result, calls, published = self.run_scenario(scenario)
                self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
                self.assertEqual(len(published), 1)
                self.assertNotIn("--draft", published[0])
                self.assertIn("exit_reason=pushed", result.stdout)
                body = (self.root / "pr-body").read_text()
                self.assertIn("## Surface score\n\nNot measured: there is no start score", body)
                self.assertNotIn("Target: −", body)
                self.assertIn("Cumulative fixes: 2", body)
                self.assertIn("Off tonight", self.first_prompt())
                self.assertIn("Skip rung 14", self.first_prompt())
                # No second measurement without a start score to compare against.
                self.assertLessEqual(sum(x[:2] == ["reforge", "surface-score"] for x in calls), 1)
                self.assertEqual(self.git(self.clone, "status", "--porcelain"), "")

    def test_incomparable_end_score_never_claims_a_hit_or_miss(self):
        for scenario, reason in (("score-end-failure", "reforge failed or timed out on the final commit"),
                                 ("score-end-litters", "reforge failed or timed out on the final commit"),
                                 ("score-no-comparison", "did not return a comparison"),
                                 ("score-low-confidence", "did not return a comparison"),
                                 ("score-version-changed", "did not return a comparison"),
                                 ("start-file-edited", "the start score file changed during the run"),
                                 ("config-changed", "this run changed reforge.surface-score.json")):
            with self.subTest(scenario=scenario):
                if scenario != "score-end-failure":
                    self.setUp()
                self.env["REFORGE_BIN"] = "reforge"
                result, _, published = self.run_scenario(scenario)
                self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
                self.assertEqual(len(published), 1)
                self.assertNotIn("--draft", published[0])
                self.assertIn("Target: **200 points**", self.first_prompt())
                body = (self.root / "pr-body").read_text()
                self.assertIn("## Surface score\n\nNot measured: ", body)
                self.assertIn(reason, body)
                self.assertNotIn("**hit**", body)
                self.assertNotIn("**missed**", body)
                self.assertIn("Cumulative fixes: 2", body)

    def test_zero_target_switches_score_work_off_without_blaming_the_floor(self):
        self.env.update(REFORGE_BIN="reforge", SCORE_TARGET_PERCENT="0")
        result, _, published = self.run_scenario("score-hit")
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertEqual(len(published), 1)
        self.assertIn("Off: `SCORE_TARGET_PERCENT` is 0. Skip rung 14.", self.first_prompt())
        body = (self.root / "pr-body").read_text()
        self.assertIn("- Target: off (`SCORE_TARGET_PERCENT` is 0).", body)
        self.assertIn("- Total: 80,000 → 79,700 (-300).", body)
        self.assertNotIn("below the floor", body)

    def test_suspicious_improvements_are_printed_in_the_pr(self):
        self.env["REFORGE_BIN"] = "reforge"
        result, _, _ = self.run_scenario("score-suspicious")
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertIn("**Suspicious improvement**, Tickets: surface fell, shape rose",
                      (self.root / "pr-body").read_text())

    def test_gate_failed_draft_says_why_the_score_is_missing(self):
        self.env["REFORGE_BIN"] = "reforge"
        result, calls, published = self.run_scenario("test-failure")
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("--draft", published[0])
        self.assertIn("## Surface score\n\nNot measured: the final test gate failed.", (self.root / "pr-body").read_text())
        self.assertEqual(sum(x[:2] == ["reforge", "surface-score"] for x in calls), 1)

    def test_quota_stop_publishes_committed_work_before_deadline(self):
        self.env["IGNORE_QUOTA_CUTOFF"] = "0"
        self.clock.write_text(str(int(time.time())))
        result, calls, published = self.run_scenario("quota-stop")
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertEqual(len(published), 1)
        self.assertEqual([x[1] for x in calls if x[0] == "dotnet"], ["build", "test"])
        body = (self.root / "pr-body").read_text()
        self.assertIn("Cumulative fixes: 1", body)
        self.assertIn("weekly quota cutoff", body)
        self.assertNotIn("--draft", published[0])
        self.assertEqual(len(self.git(self.clone, "log", "--oneline", "origin/main..HEAD").splitlines()), 1)

    def test_drained_worker_publishes_committed_fixes_before_deadline(self):
        result, calls, published = self.run_scenario("drained")
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertEqual(len(published), 1)
        self.assertEqual([x[1] for x in calls if x[0] == "dotnet"], ["build", "test"])
        self.assertIn("Stop: ledger drained", (self.root / "pr-body").read_text())
        requests = [json.loads(x) for x in (self.root / "requests.jsonl").read_text().splitlines()]
        self.assertEqual(sum(x["method"] == "turn/start" for x in requests), 1)

    def test_drained_worker_without_commits_exits_cleanly(self):
        result, calls, published = self.run_scenario("drained-empty")
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertEqual(published, [])
        self.assertIn("exit_reason=drained", result.stdout)
        self.assertEqual([x for x in calls if x[0] == "dotnet"], [])

    def test_test_only_work_publishes_only_when_it_shrinks_the_suite(self):
        result, _, published = self.run_scenario("drained-tests-shrink")
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertEqual(len(published), 1)
        self.setUp()
        result, _, published = self.run_scenario("drained-tests-grow")
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertEqual(published, [])
        self.assertIn("exit_reason=drained", result.stdout)

    def test_quota_allows_next_round_in_same_thread_then_stops(self):
        self.env["IGNORE_QUOTA_CUTOFF"] = "0"
        self.clock.write_text(str(int(time.time())))
        result, _, published = self.run_scenario("quota-continue")
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertEqual(len(published), 1)
        requests = [json.loads(x) for x in (self.root / "requests.jsonl").read_text().splitlines()]
        self.assertEqual(sum(x["method"] == "thread/start" for x in requests), 1)
        self.assertEqual(sum(x["method"] == "turn/start" for x in requests), 2)
        self.assertEqual(sum(x["method"] == "account/rateLimits/read" for x in requests), 3)
        self.assertIn("Cumulative fixes: 2", (self.root / "pr-body").read_text())

    def test_quota_unavailable_after_round_still_validates_and_publishes(self):
        self.env["IGNORE_QUOTA_CUTOFF"] = "0"
        self.clock.write_text(str(int(time.time())))
        result, calls, published = self.run_scenario("quota-error-after-round")
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertEqual(len(published), 1)
        self.assertEqual([x[1] for x in calls if x[0] == "dotnet"], ["build", "test"])
        self.assertIn("weekly quota read failed", (self.root / "pr-body").read_text())

    def test_quota_cutoff_or_read_error_before_work_skips_without_publication(self):
        for scenario in ("quota-skip", "quota-error"):
            with self.subTest(scenario=scenario):
                if scenario != "quota-skip":
                    self.setUp()
                self.env["IGNORE_QUOTA_CUTOFF"] = "0"
                result, calls, published = self.run_scenario(scenario)
                self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
                self.assertEqual(published, [])
                self.assertFalse(any(x[0] == "dotnet" for x in calls))
                self.assertIn("exit_reason=skip-quota", result.stdout)
                requests = [json.loads(x) for x in (self.root / "requests.jsonl").read_text().splitlines()]
                self.assertFalse(any(x["method"] == "thread/start" for x in requests))

    def test_manual_override_does_not_query_quota(self):
        result, _, published = self.run_scenario("complete")
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertEqual(len(published), 1)
        requests = [json.loads(x) for x in (self.root / "requests.jsonl").read_text().splitlines()]
        self.assertFalse(any(x["method"] == "account/rateLimits/read" for x in requests))

    def test_manual_environment_overrides_config_file(self):
        (self.clone / ".codex/cron/debt-runner.env").write_text(
            "TIME_BUDGET=13h\nIGNORE_QUOTA_CUTOFF=0\n")
        result, _, published = self.run_scenario("complete")
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertEqual(len(published), 1)
        requests = [json.loads(x) for x in (self.root / "requests.jsonl").read_text().splitlines()]
        self.assertFalse(any(x["method"] == "account/rateLimits/read" for x in requests))

    def test_pinned_release_keeps_matching_client_and_prompt_after_refresh(self):
        release = self.root / "release/.codex"
        shutil.copytree(SOURCE / "cron", release / "cron",
                        ignore=shutil.ignore_patterns("debt-runner.env", "__pycache__"))
        shutil.copytree(SOURCE / "prompts", release / "prompts")
        (self.clone / ".codex/cron/run-goal.py").write_text("raise RuntimeError('stale client')\n")
        (self.clone / ".codex/prompts/daily-debt.md").write_text("stale prompt\n")
        self.git(self.clone, "add", ".codex")
        self.git(self.clone, "commit", "-qm", "Old runner on remote")
        self.git(self.clone, "push", "origin", "main")
        result, _, published = self.run_scenario("complete", release / "cron/run-daily-debt.sh")
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertEqual(len(published), 1)

    def test_time_cap_rejects_overrides_above_twelve_hours(self):
        self.env["TIME_BUDGET"] = "13h"
        result, calls, published = self.run_scenario("complete")
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("cannot exceed 12h", result.stdout)
        self.assertFalse(published)
        self.assertFalse(any(x[:2] == ["codex", "app-server"] for x in calls))

    def test_native_goal_continues_in_one_session_and_publishes_once(self):
        self.env["CODEX_THREAD_ID"] = "unrelated-reporting-chat"
        self.env.pop("CODEX_MODEL", None)
        self.env.pop("CODEX_EFFORT", None)
        result, calls, published = self.run_scenario("complete")
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertEqual(len(published), 1)
        self.assertIn("Agent cost for fixture-thread", (self.root / "pr-comment").read_text())
        self.assertEqual(sum(x[:3] == ["gh", "pr", "comment"] for x in calls), 1)
        requests = [json.loads(x) for x in (self.root / "requests.jsonl").read_text().splitlines()]
        self.assertEqual(sum(x["method"] == "turn/start" for x in requests), 1)
        self.assertEqual(sum(x["method"] == "thread/start" for x in requests), 1)
        thread = next(x["params"] for x in requests if x["method"] == "thread/start")
        self.assertEqual(thread["model"], "gpt-6.1-sol")
        self.assertEqual(thread["config"]["model_reasoning_effort"], "medium")
        self.assertEqual(sum(x[:2] == ["codex", "app-server"] for x in calls), 1)
        body = (self.root / "pr-body").read_text()
        self.assertIn("Cumulative fixes: 2", body)
        self.assertIn("Runner validation:", body)
        self.assertIn("Open rows: 2 → 1 (net -1).", body)
        self.assertNotIn("--draft", published[0])
        self.assertIn("Goal time: 90s; actual worker time: 1m 31s; total run through validation: 1m 31s.", body)
        self.assertNotIn("UNFILLED TEMPLATE", body)
        self.assertNotIn("- [ ]", body)
        self.assertEqual([x[1] for x in calls if x[0] == "dotnet"], ["build", "test"])
        self.assertEqual(len(self.git(self.clone, "log", "--oneline", "origin/main..HEAD").splitlines()), 2)

    def test_giant_events_and_diagnostics_do_not_block_gate_repair(self):
        self.env.update(GATE_REPAIR_ATTEMPTS="1", GATE_REPAIR_BUDGET="30s")
        result, calls, published = self.run_scenario("giant-build-repair")
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertEqual(len(published), 1)
        self.assertNotIn("--draft", published[0])
        self.assertEqual([x[1] for x in calls if x[0] == "dotnet"], ["build", "build", "test"])
        prompt = next((self.root / "logs").glob("repair-prompt-*.md")).read_text()
        self.assertIn("diagnostic ends", prompt)
        self.assertIn("[line shortened]", prompt)
        self.assertNotIn("event-payload", prompt)

    def test_failed_gate_publishes_bounded_draft_even_with_giant_report_and_events(self):
        result, _, published = self.run_scenario("giant-build-failure")
        self.assertNotEqual(result.returncode, 0)
        self.assertEqual(len(published), 1, result.stdout + result.stderr)
        self.assertIn("--draft", published[0])
        body = (self.root / "pr-body").read_text()
        self.assertLessEqual(len(body.encode("utf-8")), 60000)
        self.assertIn("## Automated gate warning", body)
        self.assertIn("- Build gate: fail", body)
        self.assertIn("- Test gate: skipped", body)
        self.assertIn("error CS1234", body)
        self.assertNotIn("event-payload", body)
        self.assertIn("Runner validation: build fail, tests skipped", body)
        self.assertIn("exit_reason=pushed-draft-build-failed", result.stdout)

    def test_oversized_green_report_still_publishes(self):
        result, _, published = self.run_scenario("oversized-report")
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertEqual(len(published), 1)
        self.assertIn("Report shortened for GitHub", (self.root / "pr-body").read_text())
        self.assertIn("Runner validation: build pass, tests pass", (self.root / "pr-body").read_text())

    def test_recovered_oversized_report_preserves_warning_from_omitted_middle(self):
        result, _, _ = self.run_scenario("pr-create-failure")
        self.assertNotEqual(result.returncode, 0)
        report = next((self.root / "logs").glob("last-message-*.md"))
        report.write_text("Report start\n" + "a" * 100000 +
                          "\n## Automated gate warning\n\nThe build gate failed.\n\n- Build gate: fail\n- Test gate: skipped\n\nRelevant failure output:\n" +
                          "b" * 100000 + "\nReport end")
        result, _, published = self.run_scenario("complete")
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertIn("--draft", published[-1])
        body = (self.root / "pr-body").read_text()
        self.assertLessEqual(len(body.encode("utf-8")), 60000)
        self.assertIn("## Automated gate warning", body)
        self.assertIn("The build gate failed.", body)
        self.assertIn("- Build gate: fail", body)
        self.assertIn("- Test gate: skipped", body)
        self.assertIn("Report start", body)
        self.assertIn("Report end", body)

    def test_repair_cap_allows_second_attempt(self):
        self.env.update(GATE_REPAIR_ATTEMPTS="2", GATE_REPAIR_BUDGET="30s")
        result, calls, published = self.run_scenario("build-second-repair")
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertEqual(len(published), 1)
        self.assertNotIn("--draft", published[0])
        self.assertEqual(sum(x[:2] == ["codex", "app-server"] for x in calls), 3)
        body = (self.root / "pr-body").read_text()
        self.assertIn("## Gate repair 1", body)
        self.assertIn("## Gate repair 2", body)

    def test_repair_attempts_stop_at_cap_and_publish_failed_draft(self):
        self.env.update(GATE_REPAIR_ATTEMPTS="2", GATE_REPAIR_BUDGET="30s")
        result, calls, published = self.run_scenario("build-failure")
        self.assertNotEqual(result.returncode, 0)
        self.assertEqual(len(published), 1, result.stdout + result.stderr)
        self.assertIn("--draft", published[0])
        self.assertEqual(sum(x[:2] == ["codex", "app-server"] for x in calls), 3)
        self.assertIn("exit_reason=pushed-draft-build-failed", result.stdout)

    def test_test_repair_that_breaks_build_reports_latest_gate_results(self):
        self.env.update(GATE_REPAIR_ATTEMPTS="1", GATE_REPAIR_BUDGET="30s")
        result, calls, published = self.run_scenario("test-build-regression")
        self.assertNotEqual(result.returncode, 0)
        self.assertEqual(len(published), 1, result.stdout + result.stderr)
        self.assertIn("--draft", published[0])
        self.assertEqual([x[1] for x in calls if x[0] == "dotnet"], ["build", "test", "build"])
        body = (self.root / "pr-body").read_text()
        self.assertIn("final build gate failed", body)
        self.assertIn("Runner validation: build fail, tests skipped", body)

    def test_dirty_repair_never_publishes(self):
        self.env.update(GATE_REPAIR_ATTEMPTS="2", GATE_REPAIR_BUDGET="30s")
        result, _, published = self.run_scenario("repair-dirty")
        self.assertNotEqual(result.returncode, 0)
        self.assertEqual(published, [])
        self.assertIn("exit_reason=invalid-tree-after-gate-repair", result.stdout)

    def test_spend_includes_separate_repair_root(self):
        self.env.update(GATE_REPAIR_ATTEMPTS="1", GATE_REPAIR_BUDGET="30s")  # repair finishes early; must not be forced to the cap
        result, _, published = self.run_scenario("build-repair")
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertEqual(len(published), 1)
        comment = (self.root / "pr-comment").read_text()
        self.assertIn("Cleanup — `fixture-thread`", comment)
        self.assertIn("Gate repair 1 — `fixture-repair`", comment)
        self.assertIn("Agent cost for fixture-repair", comment)

    def test_spend_failures_do_not_block_publication(self):
        for scenario in ("comment-failure", "missing-calculator", "calculator-failure"):
            with self.subTest(scenario=scenario):
                if scenario != "comment-failure":
                    self.setUp()
                if scenario == "missing-calculator":
                    self.env["SPEND_SCRIPT"] = str(self.root / "absent.py")
                elif scenario == "calculator-failure":
                    Path(self.env["SPEND_SCRIPT"]).write_text("raise RuntimeError('usage unavailable')")
                result, _, published = self.run_scenario(scenario)
                self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
                self.assertEqual(len(published), 1)
                if scenario != "comment-failure":
                    self.assertIn("Spend unavailable", (self.root / "pr-comment").read_text())
                else:
                    self.assertIn("WARNING: spend comment failed", result.stdout)

    def test_recovered_publication_uses_original_session_manifest(self):
        result, _, _ = self.run_scenario("pr-create-failure")
        self.assertNotEqual(result.returncode, 0)
        self.assertFalse((self.root / "pr-comment").exists())
        result, calls, _ = self.run_scenario("complete")
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertEqual(sum(x[:2] == ["codex", "app-server"] for x in calls), 1)
        self.assertIn("Agent cost for fixture-thread", (self.root / "pr-comment").read_text())

    def test_explicit_model_and_effort_override_reach_the_session(self):
        (self.clone / ".codex/cron/debt-runner.env").write_text(
            "CODEX_MODEL=gpt-6-luna\nCODEX_EFFORT=low\n")
        result, _, _ = self.run_scenario("complete")
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        requests = [json.loads(x) for x in (self.root / "requests.jsonl").read_text().splitlines()]
        thread = next(x["params"] for x in requests if x["method"] == "thread/start")
        self.assertEqual(thread["model"], "gpt-6-luna")
        self.assertEqual(thread["config"]["model_reasoning_effort"], "low")

    def test_early_completion_resumes_same_goal_until_deadline(self):
        for scenario in ("early-complete", "early-repeated", "early-deadline-race"):
            with self.subTest(scenario=scenario):
                if scenario != "early-complete":
                    self.setUp()
                self.clock.write_text(str(int(time.time())))
                self.env["TIME_BUDGET"] = "3s"
                result, calls, published = self.run_scenario(scenario)
                self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
                self.assertEqual(len(published), 1)
                requests = [json.loads(x) for x in (self.root / "requests.jsonl").read_text().splitlines()]
                self.assertEqual(sum(x["method"] == "thread/start" for x in requests), 1)
                self.assertEqual(sum(x[:2] == ["codex", "app-server"] for x in calls), 1)
                goals = [x["params"] for x in requests if x["method"] == "thread/goal/set"]
                self.assertEqual(len(goals), 3 if scenario == "early-repeated" else 2)
                self.assertTrue(all(g["objective"] == goals[0]["objective"] for g in goals))
                ids = [x["id"] for x in requests if "id" in x]
                self.assertEqual(len(ids), len(set(ids)))
                self.assertIn("Cumulative fixes: 3", (self.root / "pr-body").read_text())
                self.assertEqual(len(self.git(self.clone, "log", "--oneline", "origin/main..HEAD").splitlines()), 3)

    def test_ledger_that_did_not_shrink_still_publishes(self):
        result, _, published = self.run_scenario("ledger-grows")
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertEqual(len(published), 1)
        self.assertNotIn("--draft", published[0])
        body = (self.root / "pr-body").read_text()
        self.assertIn("Open rows: 2 → 2 (net +0).", body)

    def test_ledger_only_does_not_publish_or_run_dotnet(self):
        result, calls, published = self.run_scenario("ledger")
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("exit_reason=no-substantive-fixes", result.stdout)
        self.assertEqual(published, [])
        self.assertFalse(any(x[0] == "dotnet" for x in calls))

    def test_blocked_goal_validates_commits_and_publishes_a_failed_draft(self):
        result, calls, published = self.run_scenario("blocked")
        self.assertNotEqual(result.returncode, 0)
        self.assertEqual(len(published), 1)
        self.assertIn("--draft", published[0])
        self.assertEqual([x[1] for x in calls if x[0] == "dotnet"], ["build", "test"])
        self.assertIn("exit_reason=pushed-draft-goal-blocked commits=2 build=pass test=pass", result.stdout)
        body = (self.root / "pr-body").read_text()
        self.assertIn("The Codex goal stopped blocked", body)
        self.assertIn("other: Fixture dependency unavailable", body)
        self.assertIn("Worker outcome: other: Fixture dependency unavailable", result.stdout)
        self.assertIn("worker_reason=other: Fixture dependency unavailable", result.stdout)
        self.assertIn("Fix 1", body)
        self.assertIn("Fix 2", body)
        self.assertNotIn("Cumulative fixes: 2", body)
        self.assertIn("Agent cost for fixture-thread", (self.root / "pr-comment").read_text())

    def test_blocked_publication_retry_preserves_draft_warning(self):
        result, _, _ = self.run_scenario("blocked")
        self.assertNotEqual(result.returncode, 0)
        # The fake GitHub list returns no PR: exercise pushed-branch recovery.
        result, calls, published = self.run_scenario("complete")
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertEqual(len(published), 2)
        self.assertTrue(all("--draft" in pr for pr in published))
        self.assertEqual(sum(x[:2] == ["codex", "app-server"] for x in calls), 1)
        self.assertIn("## Automated goal warning", (self.root / "pr-body").read_text())

    def test_failures_never_publish(self):
        for scenario in ("codex-failure", "missing-report", "blocked-dirty", "dirty", "build-failure", "test-failure"):
            with self.subTest(scenario=scenario):
                # Each scenario needs a fresh clone and log history.
                if scenario != "codex-failure":
                    self.setUp()
                result, _, published = self.run_scenario(scenario)
                self.assertNotEqual(result.returncode, 0, result.stdout + result.stderr)
                if scenario in ("build-failure", "test-failure"):
                    self.assertEqual(len(published), 1)
                    self.assertIn("--draft", published[0])
                    self.assertNotIn("passed", (self.root / "pr-body").read_text())
                    self.assertIn("Open rows: 2 → 1 (net -1).", (self.root / "pr-body").read_text())
                    self.assertIn("Agent cost for fixture-thread", (self.root / "pr-comment").read_text())
                else:
                    self.assertEqual(published, [])
                if scenario == "codex-failure":
                    self.assertIn("exit_reason=codex-failed commits=1", result.stdout)
                if scenario == "blocked-dirty":
                    self.assertIn("exit_reason=dirty-tree-after-codex commits=2", result.stdout)


if __name__ == "__main__":
    unittest.main()
