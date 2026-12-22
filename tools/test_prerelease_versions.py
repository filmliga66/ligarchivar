import json
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory
import unittest

SCRIPT = Path(__file__).with_name("prerelease-versions.py").resolve()


class PrereleaseVersionsTests(unittest.TestCase):
    def setUp(self):
        directory = TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.repo = Path(directory.name)
        self.git("init", "--initial-branch=main")
        self.git("config", "user.name", "Release tests")
        self.git("config", "user.email", "release-test@example.invalid")
        self.commit("Before versioning")

        series = self.repo / ".github/prerelease-series"
        series.parent.mkdir()
        series.write_text("0.1\n")
        self.git("add", str(series))
        self.first = self.commit("Start 0.1 prereleases")
        self.second = self.commit("Next merge")

    def git(self, *args):
        return subprocess.check_output(["git", *args], cwd=self.repo, text=True).strip()

    def commit(self, title):
        self.git("commit", "--allow-empty", "-m", title)
        return self.git("rev-parse", "HEAD")

    def select(self, selection, *tags):
        return subprocess.check_output(
            ["python3", str(SCRIPT), selection],
            cwd=self.repo,
            input="\n".join(tags),
            text=True,
        ).strip()

    def test_patch_increments_from_the_start_of_the_series(self):
        self.assertEqual(json.loads(self.select("pending")), [
            {"commit": self.first, "version": "0.1.1-pre"},
            {"commit": self.second, "version": "0.1.2-pre"},
        ])

    def test_a_missing_older_release_keeps_its_patch_number(self):
        self.assertEqual(json.loads(self.select("pending", "v0.1.2-pre")), [
            {"commit": self.first, "version": "0.1.1-pre"},
        ])
        self.assertEqual(json.loads(self.select("pending", "v0.1.1-pre", "v0.1.2-pre")), [])

    def test_latest_uses_commit_order_and_requires_a_published_candidate(self):
        self.assertEqual(self.select("latest", "v0.1.1-pre"), "0.1.1-pre")
        self.assertEqual(self.select("latest", "v0.1.2-pre", "v0.1.1-pre"), "0.1.2-pre")
        self.assertEqual(self.select("latest", "v0.1.90-pre", "v0.1.2"), "")


if __name__ == "__main__":
    unittest.main()
