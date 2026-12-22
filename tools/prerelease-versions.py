"""Match releases to the first-parent history of main."""

import argparse
import json
from pathlib import Path
import re
import subprocess
import sys

SERIES_FILE = Path(".github/prerelease-series")


def git(*args: str) -> str:
    return subprocess.check_output(["git", *args], text=True).strip()


def versions() -> list[dict[str, str]]:
    series = SERIES_FILE.read_text().strip()
    if not re.fullmatch(r"(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)", series):
        raise SystemExit(f"Invalid release series in {SERIES_FILE}: {series!r}")

    start = git("log", "-1", "--first-parent", "--format=%H", "--", str(SERIES_FILE))
    commits = git("rev-list", "--first-parent", "--reverse", "HEAD").splitlines()
    if start not in commits:
        raise SystemExit(f"Release series file is missing from the first-parent history: {SERIES_FILE}")

    return [
        {"commit": commit, "version": f"{series}.{patch}-pre"}
        for patch, commit in enumerate(commits[commits.index(start):], start=1)
    ]


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("selection", choices=["pending", "latest"])
    args = parser.parse_args()
    published_tags = set(sys.stdin.read().splitlines())
    releases = versions()

    if args.selection == "pending":
        pending = [release for release in releases if f"v{release['version']}" not in published_tags]
        # Bound the GitHub Actions matrix size. Further batches are picked up by scheduled runs.
        print(json.dumps(pending[:32]))
    else:
        latest = next(
            (release["version"] for release in reversed(releases) if f"v{release['version']}" in published_tags),
            "",
        )
        print(latest)


if __name__ == "__main__":
    main()
