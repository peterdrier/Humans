"""Offline checks for verify-qa.py. Run with: python3 -m unittest discover -s .github/scripts"""
import importlib.util
import os
import unittest
from pathlib import Path
from unittest.mock import patch

spec = importlib.util.spec_from_file_location("verify", Path(__file__).with_name("verify-qa.py"))
verify = importlib.util.module_from_spec(spec)
spec.loader.exec_module(verify)

A, B, C = "a" * 40, "b" * 40, "c" * 40


def run(id_, sha, created, conclusion="success", status="completed", event="push", branch="main"):
    return {"id": id_, "head_sha": sha, "created_at": created, "conclusion": conclusion,
            "status": status, "event": event, "head_branch": branch, "run_attempt": 1}


class QaRunTests(unittest.TestCase):
    def fake(self, runs, jobs):
        def get(path):
            return {"workflow_runs": runs} if "/runs?" in path else {"jobs": jobs[int(path.split("/")[2])]}
        return get

    def test_latest_run_decides(self):
        runs = [run(1, A, "2026-12-01T00:00:00Z"), run(2, A, "2026-12-02T00:00:00Z", "failure")]
        jobs = {1: [{"name": "Deploy QA", "conclusion": "success"}], 2: [{"name": "Deploy QA", "conclusion": "success"}]}
        self.assertFalse(verify.qa_passed(A, self.fake(runs, jobs)))
        self.assertTrue(verify.qa_passed(A, self.fake(runs[:1], jobs)))

    def test_deploy_job_must_succeed(self):
        runs = [run(1, A, "2026-12-01T00:00:00Z")]
        for jobs, expected in [([{"name": "Deploy QA", "conclusion": "skipped"}], False),
                               ([{"name": "Unit Tests", "conclusion": "success"}], False),
                               ([{"name": "Deploy QA", "conclusion": "success"}], True)]:
            self.assertEqual(verify.qa_passed(A, self.fake(runs, {1: jobs})), expected)

    def test_ignores_other_events_and_branches(self):
        runs = [run(1, A, "2026-12-03T00:00:00Z", event="workflow_dispatch"),
                run(2, A, "2026-12-03T00:00:00Z", branch="feature"), run(3, B, "2026-12-03T00:00:00Z")]
        self.assertIsNone(verify.latest_qa_run(A, self.fake(runs, {})))

    def test_in_progress_is_not_passed(self):
        runs = [run(1, A, "2026-12-01T00:00:00Z", conclusion=None, status="in_progress")]
        self.assertFalse(verify.qa_passed(A, self.fake(runs, {1: []})))


class ImageWalkTests(unittest.TestCase):
    def walk(self, digests, passed, changed=False):
        return verify.find_image_sha(
            C, passed=lambda s: s in passed, digest_of=lambda tag: digests.get(tag),
            changed=lambda base, head: changed, history=[C, B, A])

    def test_target_with_own_image(self):
        self.assertEqual(self.walk({f"sha-{C}": "sha256:c"}, {C}), (C, "sha256:c"))

    def test_walks_back_over_imageless_commits(self):
        self.assertEqual(self.walk({f"sha-{A}": "sha256:a"}, {A, B, C}), (A, "sha256:a"))

    def test_skips_image_whose_qa_failed(self):
        self.assertEqual(self.walk({f"sha-{B}": "sha256:b", f"sha-{A}": "sha256:a"}, {A, C}), (A, "sha256:a"))

    def test_refuses_when_image_inputs_changed(self):
        with self.assertRaises(SystemExit):
            self.walk({f"sha-{A}": "sha256:a"}, {A, C}, changed=True)

    def test_refuses_without_any_image(self):
        with self.assertRaises(SystemExit):
            self.walk({}, {A, B, C})


class RecheckTests(unittest.TestCase):
    def setUp(self):
        self.enterContext(patch.dict(os.environ, {"IMAGE": "ghcr.io/o/humans", "GITHUB_REPOSITORY": "o/Humans"}))
        self.attest = self.enterContext(patch.object(verify, "attest"))

    def test_moved_tag_fails(self):
        with patch.object(verify, "manifest_digest", return_value="sha256:new"):
            with self.assertRaises(SystemExit):
                verify.recheck(A, "sha256:old")
        self.attest.assert_not_called()

    def test_same_digest_reattests_exact_commit(self):
        with patch.object(verify, "manifest_digest", return_value="sha256:old"):
            verify.recheck(A, "sha256:old")
        self.attest.assert_called_once_with("ghcr.io/o/humans", "sha256:old", A)


class LatestImageTests(unittest.TestCase):
    """Deploy QA's fallback for a commit that built no image."""

    def setUp(self):
        self.enterContext(patch.dict(os.environ, {"IMAGE": "ghcr.io/o/humans", "GITHUB_REPOSITORY": "o/Humans"}))
        self.attest = self.enterContext(patch.object(verify, "attest"))
        self.write = self.enterContext(patch.object(verify, "write"))

    def latest(self, passed):
        digests = {f"sha-{B}": "sha256:b", f"sha-{A}": "sha256:a"}
        verify.latest_image(C, passed=lambda sha: sha in passed, digest_of=digests.get,
                            changed=lambda base, head: False, history=[C, B, A])

    def test_skips_image_whose_qa_failed(self):
        self.latest(passed={A})
        self.attest.assert_called_once_with("ghcr.io/o/humans", "sha256:a", A)
        self.write.assert_called_once_with({"image_sha": A, "image_tag": f"sha-{A}", "image_digest": "sha256:a"})

    def test_unattested_image_is_refused(self):
        self.attest.side_effect = verify.subprocess.CalledProcessError(1, "gh")
        with self.assertRaises(verify.subprocess.CalledProcessError):
            self.latest(passed={A, B})
        self.attest.assert_called_once_with("ghcr.io/o/humans", "sha256:b", B)
        self.write.assert_not_called()

    def test_refuses_without_qa_passed_image(self):
        with self.assertRaises(SystemExit):
            self.latest(passed=set())
        self.attest.assert_not_called()
        self.write.assert_not_called()

    def test_keeps_the_qa_pass_requirement(self):
        with patch.object(verify, "find_image_sha", return_value=(A, "sha256:a")) as find:
            verify.latest_image(C)
        find.assert_called_once_with(C)


class AttestTests(unittest.TestCase):
    def test_pins_signer_ref_and_source_digest(self):
        with patch.dict(os.environ, {"GITHUB_REPOSITORY": "o/Humans"}), \
                patch.object(verify.subprocess, "run") as sub:
            verify.attest("ghcr.io/o/humans", "sha256:d", A)
        args = sub.call_args.args[0]
        self.assertEqual(args[:4], ["gh", "attestation", "verify", "oci://ghcr.io/o/humans@sha256:d"])
        for flag, value in [("--signer-workflow", "o/Humans/.github/workflows/deploy-qa.yml"),
                            ("--source-ref", "refs/heads/main"), ("--source-digest", A), ("--repo", "o/Humans")]:
            self.assertEqual(args[args.index(flag) + 1], value)


if __name__ == "__main__":
    unittest.main()
