#!/usr/bin/env python3
"""Pinned CC0 camera captures from raw.pixls.us for Docker conversion checks."""

import hashlib
import subprocess


FIXTURES = (
    {
        "name": "EOS 350D",
        "file": "Canon%20-%20EOS%20350D%20-%20RAW%20%283%3A2%29.CR2",
        "id": 758,
        "sha256": "8cbb84e04d93b005fe082da9c954122a612b5281af00aa088d767850f343fd38",
        "can_replace": True,
        "modern_version": (1, 7, 1, 0),
    },
    {
        "name": "EOS 40D",
        "file": "Canon%20-%20EOS%2040D%20-%20sRAW2%20%28sRAW%29%20%283%3A2%29.CR2",
        "id": 2102,
        "sha256": "ba644e7dd2abe74eca260e67f0206ff113bf0f62e710f8130611e964d6be5bf1",
        "can_replace": False,
        "modern_version": (1, 7, 0, 0),
    },
    {
        "name": "EOS 20D",
        "id": 1018,
        "file": "Canon%20-%20EOS%2020D%20-%20RAW%20%283%3A2%29.CR2",
        "sha256": "db78660d48589130d99e0bc621424851eb0f84df052634fb5bc89c7a02fe7033",
        "can_replace": False,
        "modern_version": (1, 7, 1, 0),
    },
)


def require(condition, message):
    if not condition:
        raise ValueError(message)


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def download_fixture(raw, fixture):
    url = f'https://raw.pixls.us/getfile.php/{fixture["id"]}/nice/{fixture["file"]}'
    subprocess.run(("curl", "--fail", "--location", "--silent", "--show-error", "--retry", "3",
                    "--max-time", "60", "--output", raw, url), check=True)
    require(digest(raw) == fixture["sha256"], "Reference download checksum differs")
