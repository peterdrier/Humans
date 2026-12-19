"""Offline checks for plan.py. Run with: python3 -m unittest discover -s .github/scripts"""
import contextlib
import importlib.util
import os
import subprocess
import tempfile
import unittest
from pathlib import Path

spec = importlib.util.spec_from_file_location("plan", Path(__file__).with_name("plan.py"))
plan = importlib.util.module_from_spec(spec)
spec.loader.exec_module(plan)

PAIRS = ["TeamsDbContext:src/Sections/Humans.Teams", "UsersDbContext:src/Sections/Humans.Users",
         "SystemDbContext:src/Humans.Web"]


class EditorialTests(unittest.TestCase):
    def test_editorial_only_skips(self):
        self.assertFalse(plan.is_code(["README.md", "memory/process/x.md", "docs/architecture/a.md"]))

    def test_runtime_docs_build(self):
        for path in ["docs/guide/a.md", "docs/features/b.md", "docs/scripts/c.md",
                     "docs/maintenance/d.md", "docs/design/screen-rules.md"]:
            self.assertTrue(plan.is_code([path]), path)

    def test_empty_or_mixed_diff_builds(self):
        self.assertTrue(plan.is_code([]))
        self.assertTrue(plan.is_code(["README.md", "src/Humans.Web/Program.cs"]))
        self.assertTrue(plan.is_code(["memory/notes.txt"]))


class ClassifyTests(unittest.TestCase):
    def test_image_inputs(self):
        for path in ["src/Humans.Web/Program.cs", "CultureInsensitiveTypes.cs", ".editorconfig",
                     "docs/design/screen-rules.md", "Dockerfile", "docker-entrypoint.sh",
                     ".github/actions/build-image/action.yml", ".github/workflows/_unit-tests.yml"]:
            self.assertTrue(plan.classify([path], PAIRS)["image"], path)
        self.assertFalse(plan.classify(["tests/Humans.Teams.Tests/A.cs"], PAIRS)["image"])

    def test_integration_follows_image_or_its_inputs(self):
        self.assertTrue(plan.classify(["src/Humans.Web/A.cs"], PAIRS)["integration"])
        self.assertTrue(plan.classify(["tests/Humans.Integration.Tests/A.cs"], PAIRS)["integration"])
        self.assertTrue(plan.classify([".github/scripts/integration-shard.py"], PAIRS)["integration"])
        self.assertFalse(plan.classify(["tests/Humans.Teams.Tests/A.cs"], PAIRS)["integration"])

    def test_ci_scripts(self):
        self.assertTrue(plan.classify([".github/scripts/prox-build.py"], PAIRS)["ci_scripts"])
        self.assertFalse(plan.classify(["src/A.cs"], PAIRS)["ci_scripts"])

    def test_contexts_map_to_owner(self):
        cases = {
            "src/Sections/Humans.Teams/Data/Migrations/1_X.cs": ["TeamsDbContext:src/Sections/Humans.Teams"],
            "src/Sections/Humans.Teams/Domain/Team.cs": ["TeamsDbContext:src/Sections/Humans.Teams"],
            "src/Sections/Humans.Users.Contracts/User.cs": ["UsersDbContext:src/Sections/Humans.Users"],
            "src/Sections/Humans.Users/Contracts/Role.cs": ["UsersDbContext:src/Sections/Humans.Users"],
            "src/Humans.Web/Migrations/1_X.cs": ["SystemDbContext:src/Humans.Web"],
            "src/Sections/Humans.Teams/Controllers/A.cs": [],
            "src/Humans.Web/Program.cs": [],
        }
        for path, expected in cases.items():
            self.assertEqual(plan.affected_contexts([path], PAIRS), expected, path)

    def test_shared_inputs_map_to_all(self):
        for path in ["src/Humans.Base/Enums.cs", "Directory.Packages.props", ".github/workflows/pr.yml",
                     ".github/workflows/prox-worker.yml", ".github/scripts/plan.py"]:
            self.assertEqual(plan.affected_contexts([path], PAIRS), PAIRS, path)

    def test_digest_is_stable_and_empty_for_none(self):
        result = plan.classify(["src/Humans.Web/Data/A.cs"], PAIRS)
        self.assertEqual(result["contexts"], "SystemDbContext:src/Humans.Web")
        self.assertEqual(result["contexts_digest"], plan.digest("SystemDbContext:src/Humans.Web"))
        self.assertEqual(len(result["contexts_digest"]), 64)
        self.assertEqual(plan.classify(["README.md"], PAIRS)["contexts_digest"], "")

    def test_full_runs_everything(self):
        result = plan.classify([], PAIRS, full=True)
        self.assertTrue(result["code"] and result["image"] and result["integration"])
        self.assertEqual(result["contexts"], " ".join(PAIRS))


class DiscoveryTests(unittest.TestCase):
    def test_requires_factory(self):
        with tempfile.TemporaryDirectory() as root:
            data = Path(root, "src/Sections/Humans.Teams/Data")
            data.mkdir(parents=True)
            (data / "TeamsDbContext.cs").write_text("")
            with self.assertRaises(SystemExit):
                plan.discover_contexts(root)
            (data / "TeamsDbContextFactory.cs").write_text("")
            web = Path(root, "src/Humans.Web/Data")
            web.mkdir(parents=True)
            (web / "SystemDbContext.cs").write_text("")
            (web / "SystemDbContextFactory.cs").write_text("")
            self.assertEqual(plan.discover_contexts(root),
                             ["SystemDbContext:src/Humans.Web", "TeamsDbContext:src/Sections/Humans.Teams"])


class CheckpointTests(unittest.TestCase):
    @staticmethod
    def run_(sha, conclusion="success", event="push", branch="main"):
        return {"head_sha": sha, "conclusion": conclusion, "event": event, "head_branch": branch}

    def test_nearest_green_ancestor(self):
        runs = [self.run_("far"), self.run_("near"), self.run_("other-branch-tip"),
                self.run_("failed", "failure"), self.run_("pr", event="pull_request"),
                self.run_("head")]
        ancestors = {"far": 9, "near": 2, "failed": 1, "pr": 1, "head": 0}
        found = plan.find_checkpoint(runs, "head", ancestor=lambda s: s in ancestors,
                                     dist=lambda s: ancestors[s])
        self.assertEqual(found, "near")

    def test_none_without_green_ancestor(self):
        runs = [self.run_("x", "failure"), self.run_("y", "cancelled")]
        self.assertIsNone(plan.find_checkpoint(runs, "head", ancestor=lambda s: True, dist=lambda s: 1))


class ChangedSinceTests(unittest.TestCase):
    def setUp(self):
        root = self.enterContext(tempfile.TemporaryDirectory(ignore_cleanup_errors=True))
        self.enterContext(contextlib.chdir(root))
        self.git("init", "-q", "-b", "main")
        self.green = self.commit("src/Humans.Web/A.cs", "green")

    @staticmethod
    def git(*args):
        subprocess.run(["git", "-c", "user.name=ci", "-c", "user.email=ci@example.invalid",
                        "-c", "commit.gpgsign=false", "-c", "core.hooksPath=.no-hooks", *args],
                       check=True, capture_output=True)

    def commit(self, path, text):
        Path(path).parent.mkdir(parents=True, exist_ok=True)
        Path(path).write_text(text)
        self.git("add", "-A")
        self.git("commit", "-q", "-m", f"{path} = {text}")
        return plan.git("rev-parse", "HEAD").strip()

    def test_reverted_red_merge_still_builds_image(self):
        # C (green) -> M (merge that changes src, red) -> M' (revert): no net diff since C.
        self.git("checkout", "-q", "-b", "feature")
        self.commit("src/Humans.Web/A.cs", "red")
        self.git("checkout", "-q", "main")
        self.git("merge", "-q", "--no-ff", "-m", "M", "feature")
        self.commit("src/Humans.Web/A.cs", "green")
        self.assertEqual(plan.changed_files(self.green), [])
        paths = plan.changed_since(self.green)
        self.assertEqual(paths, ["src/Humans.Web/A.cs"])
        self.assertTrue(plan.classify(paths, PAIRS)["image"])

    def test_rename_counts_both_paths(self):
        self.git("mv", "src/Humans.Web/A.cs", "README.md")
        self.git("commit", "-q", "-m", "rename")
        self.assertEqual(plan.changed_since(self.green), ["README.md", "src/Humans.Web/A.cs"])


class ShardTests(unittest.TestCase):
    def test_hosted_always_four(self):
        self.assertEqual(plan.shard_count('["ubuntu-latest"]', "1"), 4)
        self.assertEqual(plan.shard_count("", None), 4)

    def test_self_hosted_uses_variable(self):
        self.assertEqual(plan.shard_count('["humans-prox"]', "1"), 1)
        self.assertEqual(plan.shard_count('["humans-prox"]', None), 2)
        self.assertEqual(plan.shard_count('"humans-prox"', "3"), 3)


if __name__ == "__main__":
    unittest.main()
