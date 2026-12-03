#!/usr/bin/env python3
"""Exercise confirmed conversion and RAW retention on disposable Docker volumes."""

import json
import runpy
import sqlite3
import struct
import subprocess
import sys
import tempfile
import time
from pathlib import Path
from urllib.parse import urlencode

fixtures = runpy.run_path(str(Path(__file__).with_name("raw-conversion-fixtures.py")))
require = fixtures["require"]

image = sys.argv[1]
event = "Digitalfoto/2022/A-Albverein/A_2022-01-02_Raw"
directory = "/archive/" + event
local_url = "http://localhost:8080"
account = {"username": "smoke", "password": "smoke-raw-test"}
cookies = "/tmp/ligarchivar-raw-cookies"
uid = "1234"


def docker(*args, input=None):
    return subprocess.check_output(("docker", *args), input=input, timeout=60)


def in_container(container, *args):
    return docker("exec", container, *args)


def api(container, method, endpoint, payload=None):
    args = ["curl", "-fsS", "--max-time", "25", "-b", cookies, "-c", cookies, "-X", method]
    if payload is not None:
        args += ["-H", "Content-Type: application/json", "--data", json.dumps(payload)]
    response = in_container(container, *args, local_url + endpoint)
    return json.loads(response) if response else None


def start(archive_volume, audit_volume, exclusive, damage=None, source=None, profile="1.4"):
    converter = ["-e", "RAW_DNG_CONVERTER_PATH=/tmp/test-dng"] if damage in ("truncated", "pixels") else []
    container = docker("run", "--detach",
                       "--mount", f"type=volume,source={archive_volume},target=/archive",
                       "--mount", f"type=volume,source={audit_volume},target=/audit",
                       "-e", f"AUTH_USERNAME={account['username']}", "-e", f"AUTH_PASSWORD={account['password']}",
                       "-e", f"PUID={uid}", "-e", f"PGID={uid}",
                       "-e", f"RAW_EXCLUSIVE_ARCHIVE={str(exclusive).lower()}", "-e", f"RAW_DNG_VERSION={profile}",
                       *converter, image).decode().strip()
    try:
        in_container(container, "curl", "-fsS", "--max-time", "2", "--retry", "25",
                     "--retry-connrefused", "--retry-max-time", "25", local_url + "/health")
        if converter:
            install_damaging_converter(container, damage, source)
        api(container, "POST", "/api/auth/login", account)
        return container
    except Exception:
        subprocess.run(["docker", "logs", container], check=False)
        docker("rm", "-f", container)
        raise


def tiff_entries(data):
    endian = {b"II": "<", b"MM": ">"}[bytes(data[:2])]
    signature, offset = struct.unpack_from(endian + "HI", data, 2)
    require(signature == 42, "Expected classic TIFF")
    count, = struct.unpack_from(endian + "H", data, offset)
    entries = {}
    for entry in range(offset + 2, offset + 2 + count * 12, 12):
        tag, field_type, size = struct.unpack_from(endian + "HHI", data, entry)
        entries[tag] = (field_type, size, entry + 8)
    return endian, entries


def swap_tiles(data):
    endian, entries = tiff_entries(data)
    for tag in (324, 325):  # TileOffsets and TileByteCounts
        field_type, size, field = entries[tag]
        require(size > 1 and field_type in (3, 4), "Expected at least two tiles")
        element_size = 2 if field_type == 3 else 4
        offset = struct.unpack_from(endian + "I", data, field)[0] if size * element_size > 4 else field
        middle = offset + element_size
        end = middle + element_size
        data[offset:end] = data[middle:end] + data[offset:middle]


def install_damaging_converter(container, damage, source):
    wrapper = b"""#!/bin/sh
set -eu
target=${4:-}
"""
    if damage == "truncated":
        wrapper += b"""
ligarchivar-dng "$@"
if [ "$1" = convert ]; then
    truncate -s 512 "$target"
fi
"""
    else:
        docker("exec", "-i", container, "sh", "-ec", 'cat >/tmp/check-source.CR2', input=source.read_bytes())
        in_container(container, "ligarchivar-dng", "convert", "1.4", "/tmp/check-source.CR2", "/tmp/reference.dng")
        altered = bytearray(in_container(container, "cat", "/tmp/reference.dng"))
        swap_tiles(altered)
        docker("exec", "-i", container, "sh", "-ec", 'cat >/tmp/different-pixels.dng', input=altered)
        wrapper += b"""
if [ "$1" = convert ]; then
    cp /tmp/different-pixels.dng "$target"
else
    exec ligarchivar-dng "$@"
fi
"""
    docker("exec", "-i", container, "sh", "-ec",
           'cat >/tmp/test-dng; chmod 755 /tmp/test-dng', input=wrapper)


def fail_removal_intent_write(container):
    database = "/audit/rename-audit.sqlite"
    in_container(container, "install", "-d", "-m", "0755", "-o", uid, "-g", uid, directory)
    in_container(container, "touch", f"{directory}/seed.jpg")
    api(container, "POST", "/api/events/rename?" + urlencode({"path": event}), {"startNumber": 1})
    with tempfile.TemporaryDirectory(prefix="ligarchivar-audit-fault-") as work:
        local_database = Path(work) / "audit.sqlite"
        local_database.write_bytes(in_container(container, "cat", database))
        with sqlite3.connect(local_database) as connection:
            connection.execute("""
                CREATE TRIGGER reject_removal BEFORE INSERT ON audit_entries
                WHEN NEW.action = 'raw-removal-pending'
                BEGIN SELECT RAISE(ABORT, 'simulated audit failure'); END
                """)
        # This is a disposable volume, with no active archive writes or pooled connection.
        docker("exec", "-i", container, "sh", "-ec", 'cat > "$1"', "sh", database, input=local_database.read_bytes())


def convert(container, source, exclusive, damage=None, keep_unreleased_profile=False,
            expected_version=(1, 4, 0, 0)):
    name = "IMG_bearbeitet.Cr2"
    original = f"{directory}/{name}"
    target = f"{directory}/IMG_bearbeitet.dng"
    in_container(container, "install", "-d", "-m", "0755", "-o", uid, "-g", uid, directory)
    docker("exec", "-i", "--user", f"{uid}:{uid}", container,
           "sh", "-ec", 'cat > "$1"; touch -m -t 202204030605.07 "$1"', "sh", original, input=source.read_bytes())
    unreadable = f"{directory}/zz-unreadable.CR2"
    expected_removal = exclusive and not keep_unreleased_profile and damage is None
    check_independent_failure = expected_removal
    if check_independent_failure:
        in_container(container, "install", "-m", "000", "/dev/null", unreadable)
    confirmed_time = in_container(container, "stat", "-c", "%y", original)
    arguments = "?" + urlencode({"path": event})
    preview = api(container, "GET", "/api/events/raw/preview" + arguments)
    require(preview["candidates"][0] == {
        "sourceName": name, "targetName": "IMG_bearbeitet.dng", "exclusionReason": None,
        "removeOriginal": exclusive,
    }, f"Unexpected preview: {preview}")
    if check_independent_failure:
        require(len(preview["candidates"]) == 2 and "nicht lesbar" in preview["candidates"][1]["exclusionReason"],
                f"The unreadable source was not excluded independently: {preview}")
    job = api(container, "POST", "/api/events/raw" + arguments, {"confirmationToken": preview["confirmationToken"]})
    for _ in range(60):
        job = api(container, "GET", "/api/events/raw" + arguments)
        if job["state"] != "running":
            break
        time.sleep(0.25)
    expected_state = "interrupted" if damage == "audit-failure" else "completed"
    require(job["state"] == expected_state, f"Unexpected job result: {job}")
    result = job["files"][0]
    file_state = "failed" if damage in ("truncated", "pixels") else "created"
    require(result["state"] == file_state, f"Unexpected conversion result: {result}")
    if damage == "pixels":
        require("Bildwerte" in result["reason"], f"Expected a sample mismatch: {result}")
    if keep_unreleased_profile:
        require(result["verification"] == "samples" and "Sensorlayout" in result["reason"],
                f"Expected a clear partial verification result: {result}")
    require(result["sourceStatus"] == ("removed" if expected_removal else "retained"),
            f"Unexpected source state: {result}")
    if file_state == "failed":
        in_container(container, "sh", "-ec", 'test ! -e "$1"', "sh", target)
    else:
        require(in_container(container, "stat", "-c", "%y", target) == confirmed_time, "DNG timestamp differs")
        image_data = in_container(container, "cat", target)
        _, entries = tiff_entries(image_data)
        field_type, size, field = entries[50706]
        require(field_type == 1 and size == 4 and image_data[field:field + 4] == bytes(expected_version)
                and 50828 not in entries, "DNGVersion or embedded RAW differs from the intended profile")
    if expected_removal:
        in_container(container, "sh", "-ec", 'test ! -e "$1"', "sh", original)
    else:
        expected = fixtures["digest"](source)
        actual = in_container(container, "sha256sum", original).decode().split()[0]
        require(actual == expected, "Original was changed")
    if check_independent_failure:
        require(job["files"][1]["state"] == "skipped", f"The unreadable source was not skipped: {job}")
        in_container(container, "test", "-f", unreadable)
        in_container(container, "rm", unreadable)
    return job["id"]


def verify_rename_protection(container):
    arguments = "?" + urlencode({"path": event})
    in_container(container, "touch", f"{directory}/IMG.jpg", f"{directory}/ordinary.DNG")
    url = "/api/events/rename" + arguments
    preview = api(container, "POST", url, {"startNumber": 1})
    require(preview["filesToDelete"] == ["ordinary.DNG"], f"Wrong deletion preview: {preview}")
    # The companion joins IMG_bearbeitet.dng through the existing DataFile grouping.
    rename = api(container, "POST", url, {"startNumber": 1, "confirmationToken": preview["confirmationToken"]})
    require(rename["rename"]["renamed"] == 2 and rename["rename"]["deleted"] == 1, f"Wrong rename: {rename}")
    in_container(container, "rm", f"{directory}/A_2022-01-02_001.jpg")
    renamed_dng = f"{directory}/A_2022-01-02_001_bearbeitet.dng"
    in_container(container, "test", "-f", renamed_dng)
    subsequent = api(container, "POST", url, {"startNumber": 1})
    require(subsequent["rename"]["deleted"] == 0, f"Renamed replacement became deletable: {subsequent}")
    in_container(container, "test", "-f", renamed_dng)


def test_installation(source, exclusive, damage=None, keep_unreleased_profile=False,
                      profile="1.4", expected_version=(1, 4, 0, 0)):
    archive_volume = docker("volume", "create").decode().strip()
    audit_volume = docker("volume", "create").decode().strip()
    empty_audit_volume = None
    container = None
    try:
        container = start(archive_volume, audit_volume, exclusive, damage, source, profile)
        if damage == "audit-failure":
            fail_removal_intent_write(container)
        job_id = convert(container, source, exclusive, damage=damage, keep_unreleased_profile=keep_unreleased_profile,
                         expected_version=expected_version)
        docker("rm", "-f", container)
        container = None
        container = start(archive_volume, audit_volume, exclusive)
        recovered = api(container, "GET", "/api/events/raw?" + urlencode({"path": event, "id": job_id}))
        expected_state = "interrupted" if damage == "audit-failure" else "completed"
        require(recovered["state"] == expected_state and recovered["id"] == job_id, "Result did not survive restart")
        audit = api(container, "GET", f"/api/audit/{job_id}")
        if damage == "audit-failure":
            expected = "raw-interrupted"
            require(recovered["files"][0]["sourceStatus"] == "retained", "Recovery did not preserve the source")
            in_container(container, "test", "-f", f"{directory}/IMG_bearbeitet.Cr2")
        else:
            expected = "raw-failed" if damage else (
                "raw-removed" if exclusive and not keep_unreleased_profile else "raw-retained")
        original_entries = [entry["action"] for entry in audit if entry["sourcePath"].endswith("/IMG_bearbeitet.Cr2")]
        require(original_entries[-1] == expected, "Wrong durable source status")
        if keep_unreleased_profile:
            require("raw-samples-verified" in original_entries and "raw-removal-pending" not in original_entries,
                    "Partial verification was not recorded separately from removal")
        if exclusive and not damage and not keep_unreleased_profile:
            verify_rename_protection(container)
            renamed = f"{directory}/A_2022-01-02_001_bearbeitet.dng"
            copied = f"{directory}/Restore.dng"
            in_container(container, "cp", "--no-preserve=all", renamed, copied)
            docker("rm", "-f", container)
            container = None
            empty_audit_volume = docker("volume", "create").decode().strip()
            container = start(archive_volume, empty_audit_volume, exclusive)
            rename = api(container, "POST", "/api/events/rename?" + urlencode({"path": event}), {"startNumber": 1})
            require(rename["rename"]["deleted"] == 0, "Restored DNG was eligible for deletion without the old database")
            in_container(container, "test", "-f", copied)
    except Exception:
        if container:
            subprocess.run(["docker", "logs", container], check=False)
        raise
    finally:
        if container:
            docker("rm", "-f", container)
        docker("volume", "rm", audit_volume, archive_volume)
        if empty_audit_volume:
            docker("volume", "rm", empty_audit_volume)


with tempfile.TemporaryDirectory(prefix="ligarchivar-raw-fixture-") as work:
    for reference, can_replace in zip(fixtures["FIXTURES"], [True, False], strict=True):
        original = Path(work) / "source.CR2"
        fixtures["download_fixture"](original, reference)
        test_installation(original, exclusive=True, keep_unreleased_profile=not can_replace)
        print(f'{reference["name"]}: container conversion and audit verified', flush=True)
        if can_replace:
            for damage in ("truncated", "pixels", "audit-failure"):
                test_installation(original, exclusive=True, damage=damage)
                print(f'{reference["name"]}: source retained for {damage} DNG data', flush=True)
        modern_version = (1, 7, 1, 0) if can_replace else (1, 7, 0, 0)
        test_installation(original, exclusive=False, keep_unreleased_profile=not can_replace,
                          profile="1.7", expected_version=modern_version)
        print(f'{reference["name"]}: DNG 1.7 profile read back and verified', flush=True)
    # CC0 full CR2 from a Canon model outside the replacement profiles.
    fixtures["download_fixture"](original, {
        "id": 1018,
        "file": "Canon%20-%20EOS%2020D%20-%20RAW%20%283%3A2%29.CR2",
        "sha256": "db78660d48589130d99e0bc621424851eb0f84df052634fb5bc89c7a02fe7033",
    })
    test_installation(original, exclusive=True, keep_unreleased_profile=True)
    print("EOS 20D: DNG published; RAW retained without an approved sensor layout", flush=True)
