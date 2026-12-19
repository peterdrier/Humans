"""Offline checks for the QA runner handoff. Run this file with Python 3.11+."""
import importlib.util
import os
import unittest
from pathlib import Path
from unittest.mock import patch

spec = importlib.util.spec_from_file_location("route", Path(__file__).with_name("prox-build.py"))
route = importlib.util.module_from_spec(spec)
spec.loader.exec_module(route)


class RoutingTests(unittest.TestCase):
    def setUp(self):
        self.enterContext(patch.dict(os.environ, {
            "GITHUB_REPOSITORY": "peterdrier/Humans", "GITHUB_EVENT_NAME": "pull_request",
            "EVENT_ACTION": "synchronize", "GITHUB_RUN_ID": "7", "GITHUB_SHA": "a" * 40,
            "HEAD_SHA": "b" * 40, "GITHUB_REF": "refs/pull/23/merge",
            "CONTEXTS": "Context:src/Project", "EF_DIGEST": "abc",
        }))
        self.api = self.enterContext(patch.object(route, "api"))
        self.clock = 0
        self.enterContext(patch.object(route.time, "monotonic", lambda: self.clock))
        self.enterContext(patch.object(route.time, "sleep", self.advance))

    def advance(self, seconds):
        self.clock += seconds

    def test_only_one_matching_event_and_merge_commit(self):
        run = dict(id=9, path=route.WORKFLOW, event="pull_request", run_attempt=1,
                   head_sha="b" * 40, head_repository={"full_name": "peterdrier/Humans"},
                   display_title="Proxmox synchronize refs/pull/23/merge " + "a" * 40,
                   created_at="2026-12-13T20:01:01Z")
        others = [dict(run, id=1, path=".github/workflows/pr.yml"),
                  dict(run, id=2, display_title=run["display_title"].replace("synchronize", "opened")),
                  dict(run, id=3, display_title=run["display_title"][:-1] + "c"),
                  dict(run, id=4, head_repository={"full_name": "fork/Humans"}),
                  dict(run, id=5, run_attempt=2), dict(run, id=6, created_at="2026-12-13T20:00:00Z")]
        for candidates, expected in [(others, None), (others + [run], 9), ([run, dict(run, id=8)], None)]:
            self.api.side_effect = lambda path: ({"created_at": run["created_at"]} if path == "runs/7"
                                                 else {"workflow_runs": candidates})
            self.assertEqual(route.find_worker(), expected)

    def test_offline_or_lost(self):
        for jobs, budget in [([], route.START_GRACE),
                             ([{"status": "in_progress", "labels": ["humans-prox"]}], route.MAX_BUILD)]:
            self.clock = 0
            self.api.return_value = {"jobs": jobs, "workflow_runs": []}
            self.assertEqual(route.wait_for_worker(9), "hosted")
            self.assertEqual(self.clock, budget)

    def test_main_builds_on_the_runner_count_as_busy(self):
        for path, expected in [(".github/workflows/deploy-qa.yml", True),
                               (".github/workflows/integration.yml", True),
                               (".github/workflows/localization.yml", True),
                               (".github/workflows/pr.yml", False)]:
            self.api.side_effect = lambda p, path=path: (
                {"workflow_runs": [{"id": 8, "path": path}]} if "status=in_progress" in p
                else {"jobs": [{"status": "in_progress", "labels": ["humans-prox"]}]})
            self.assertEqual(route.busy(9), expected, path)

    def test_no_contexts_still_needs_matching_empty_digest(self):
        self.enterContext(patch.dict(os.environ, {"CONTEXTS": "", "EF_DIGEST": ""}))
        self.api.return_value = self.completed(ef="")
        self.assertEqual(route.wait_for_worker(9), "passed")
        self.api.return_value = self.completed(ef="abc")
        self.assertEqual(route.wait_for_worker(9), "hosted")

    def test_busy_runner_keeps_its_queue_position(self):
        def responses(path):
            if "status=in_progress" in path:
                return {"workflow_runs": [{"id": 8, "path": route.WORKFLOW}]}
            if path.startswith("runs/8/"):
                return {"jobs": [{"status": "in_progress", "labels": ["humans-prox"]}]}
            return {"jobs": []} if self.clock < 130 else self.completed()

        self.api.side_effect = responses
        self.assertEqual(route.wait_for_worker(9), "passed")
        self.assertEqual(self.clock, 130)

    @staticmethod
    def completed(conclusion="success", ef="abc", validation_failed=False):
        names = ["Build", "Test section browser modules", "Test", f"Verify EF migration chain ({ef})"]
        if validation_failed:
            names.append("Record validation failure")
        return {"jobs": [{"labels": ["humans-prox"], "status": "completed", "conclusion": conclusion,
                          "steps": [{"name": name, "conclusion": "success"} for name in names]}]}

    def test_only_matching_validation_is_authoritative(self):
        for job, result in [(self.completed(), "passed"), (self.completed(ef="different"), "hosted"),
                            (self.completed("failure"), "hosted"), (self.completed("cancelled"), "hosted"),
                            (self.completed("failure", validation_failed=True), "failed"),
                            (self.completed("failure", ef="different", validation_failed=True), "hosted")]:
            self.api.return_value = job
            self.assertEqual(route.wait_for_worker(9), result)
            self.api.assert_called_with("runs/9/attempts/1/jobs?per_page=100")


if __name__ == "__main__":
    unittest.main()
