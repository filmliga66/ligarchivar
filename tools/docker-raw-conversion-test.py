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


def api(container, method, endpoint, payload=None, expected_status=None):
    status_args = ["-fsS"] if expected_status is None else ["-sS", "-w", "\n%{http_code}"]
    args = ["curl", *status_args, "--max-time", "25", "-b", cookies, "-c", cookies, "-X", method]
    if payload is not None:
        args += ["-H", "Content-Type: application/json", "--data", json.dumps(payload)]
    response = in_container(container, *args, local_url + endpoint)
    if expected_status is not None:
        response, status = response.rsplit(b"\n", 1)
        require(int(status) == expected_status, f"Unexpected HTTP {status.decode()}: {response!r}")
    return json.loads(response) if response else None


def start(archive_volume, audit_volume, exclusive, damage=None, source=None, profile="1.4"):
    converter = ["-e", "RAW_DNG_CONVERTER_PATH=/tmp/test-dng"] if damage else []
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


def change_color_tag(data, tag, field_type, count, number_format):
    endian, entries = tiff_entries(data)
    actual_type, actual_count, field = entries[tag]
    require((actual_type, actual_count) == (field_type, count), f"Unexpected layout for color tag {tag}")
    offset, = struct.unpack_from(endian + "I", data, field)
    numerator, denominator = struct.unpack_from(endian + number_format + "I", data, offset)
    require(denominator > 0, f"Invalid rational for color tag {tag}")
    struct.pack_into(endian + number_format, data, offset, numerator + denominator // 8)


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
        if damage == "pixels":
            swap_tiles(altered)
        elif damage == "matrix":
            change_color_tag(altered, 50721, 10, 9, "i")  # ColorMatrix1, signed rational
        elif damage == "neutral":
            change_color_tag(altered, 50728, 5, 3, "I")  # AsShotNeutral, unsigned rational
        else:
            raise ValueError(f"Unknown converter fault: {damage}")
        docker("exec", "-i", container, "sh", "-ec", 'cat >/tmp/altered.dng', input=altered)
        wrapper += b"""
if [ "$1" = convert ]; then
    cp /tmp/altered.dng "$target"
else
    exec ligarchivar-dng "$@"
fi
"""
    docker("exec", "-i", container, "sh", "-ec",
           'cat >/tmp/test-dng; chmod 755 /tmp/test-dng', input=wrapper)


def fail_audit_write(container, action):
    database = "/audit/rename-audit.sqlite"
    in_container(container, "install", "-d", "-m", "0755", "-o", uid, "-g", uid, directory)
    in_container(container, "touch", f"{directory}/seed.jpg")
    api(container, "POST", "/api/events/rename?" + urlencode({"path": event}), {"startNumber": 1})
    with tempfile.TemporaryDirectory(prefix="ligarchivar-audit-fault-") as work:
        local_database = Path(work) / "audit.sqlite"
        local_database.write_bytes(in_container(container, "cat", database))
        with sqlite3.connect(local_database) as connection:
            connection.execute(f"""
                CREATE TRIGGER reject_removal BEFORE INSERT ON audit_entries
                WHEN NEW.action = '{action}'
                BEGIN SELECT RAISE(ABORT, 'simulated audit failure'); END
                """)
        # This is a disposable volume, with no active archive writes or pooled connection.
        docker("exec", "-i", container, "sh", "-ec", 'cat > "$1"', "sh", database, input=local_database.read_bytes())


def convert(container, source, exclusive, can_replace, damage=None, audit_failure=None,
            expected_version=(1, 4, 0, 0)):
    name = "IMG_bearbeitet.Cr2"
    original = f"{directory}/{name}"
    target = f"{directory}/IMG_bearbeitet.dng"
    in_container(container, "install", "-d", "-m", "0755", "-o", uid, "-g", uid, directory)
    docker("exec", "-i", "--user", f"{uid}:{uid}", container,
           "sh", "-ec", 'cat > "$1"; touch -m -t 202204030605.07 "$1"', "sh", original, input=source.read_bytes())
    unreadable = f"{directory}/zz-unreadable.CR2"
    expected_removal = exclusive and can_replace and not damage and not audit_failure
    check_independent_failure = expected_removal
    if check_independent_failure:
        in_container(container, "install", "-m", "000", "/dev/null", unreadable)
    confirmed_time = in_container(container, "stat", "-c", "%y", original)
    confirmed_identity = in_container(container, "stat", "-c", "%d:%i", original)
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
    expected_state = "interrupted" if audit_failure else "completed"
    require(job["state"] == expected_state, f"Unexpected job result: {job}")
    result = job["files"][0]
    file_state = "failed" if damage else "created"
    require(result["state"] == file_state, f"Unexpected conversion result: {result}")
    mismatch = {"pixels": "Bildwerte", "matrix": "Kamerafarbmatrix", "neutral": "Weißabgleich"}.get(damage)
    if mismatch:
        require(mismatch in result["reason"], f"Expected a {damage} mismatch: {result}")
    if not can_replace:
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
        require(in_container(container, "stat", "-c", "%d:%i", original) == confirmed_identity
                and in_container(container, "stat", "-c", "%y", original) == confirmed_time,
                "The original inode or timestamp was not retained")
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


def rewrite_without_marker(container, path):
    marker = b"\0LigArchivar:VerifiedRawReplacement:1\0"
    original = in_container(container, "cat", path)
    require(original.endswith(marker), "Expected an embedded replacement marker")
    rewritten = original[:-len(marker)]
    inode = in_container(container, "stat", "-c", "%d:%i", path)
    # Emulate an external save via a replacement inode, without altering the TIFF payload.
    docker("exec", "-i", container, "sh", "-ec",
           'file=$(mktemp "$1.rewrite.XXXXXX"); cat >"$file"; chmod 644 "$file"; mv -f "$file" "$1"',
           "sh", path, input=rewritten)
    require(in_container(container, "stat", "-c", "%d:%i", path) != inode, "Expected a new inode after external write")
    return rewritten


def verify_lost_provenance(container, rename_url, copied):
    rename = api(container, "POST", rename_url, {"startNumber": 1})
    require(rename["rename"]["deleted"] == 0, "Restored DNG was eligible for deletion without the old database")
    rewritten = rewrite_without_marker(container, copied)
    response = api(container, "POST", rename_url, {"startNumber": 1}, expected_status=503)
    require("Restore.dng" in json.dumps(response), f"Unmarked DNG was not protected: {response}")
    other_event = event.rsplit("/", 1)[0] + "/A_2022-01-03_Other"
    other_dir = "/archive/" + other_event
    in_container(container, "install", "-d", "-m", "0755", "-o", uid, "-g", uid, other_dir)
    docker("exec", "--user", f"{uid}:{uid}", container, "touch", other_dir + "/new.CR2")
    arguments = "?" + urlencode({"path": other_event})
    preview = api(container, "GET", "/api/events/raw/preview" + arguments)
    api(container, "POST", "/api/events/raw" + arguments, {"confirmationToken": preview["confirmationToken"]},
        expected_status=503)
    api(container, "POST", rename_url, {"startNumber": 1}, expected_status=503)
    require(in_container(container, "cat", copied) == rewritten, "The unmarked replacement was altered")


def test_installation(source, exclusive, can_replace, damage=None, audit_failure=None,
                      profile="1.4", expected_version=(1, 4, 0, 0)):
    archive_volume = docker("volume", "create").decode().strip()
    audit_volume = docker("volume", "create").decode().strip()
    empty_audit_volume = None
    stale_audit_volume = None
    container = None
    try:
        container = start(archive_volume, audit_volume, exclusive, damage, source, profile)
        if audit_failure:
            fail_audit_write(container, audit_failure)
        job_id = convert(container, source, exclusive, can_replace, damage, audit_failure, expected_version)
        original = f"{directory}/IMG_bearbeitet.Cr2"
        if audit_failure == "raw-removed":
            # Live rollback has already been checked. Simulate a crash before that rollback,
            # with the same durable intent and the original inode staged in the workspace.
            workspace = f"{directory}/.ligarchivar-raw-{job_id.replace('-', '')}-0"
            docker("exec", "--user", f"{uid}:{uid}", container, "sh", "-ec",
                   'mkdir -m 700 "$1"; mv "$2" "$1/original.raw"', "sh", workspace, original)
        docker("rm", "-f", container)
        container = None
        container = start(archive_volume, audit_volume, exclusive)
        recovered = api(container, "GET", "/api/events/raw?" + urlencode({"path": event, "id": job_id}))
        expected_state = "interrupted" if audit_failure else "completed"
        require(recovered["state"] == expected_state and recovered["id"] == job_id, "Result did not survive restart")
        audit = api(container, "GET", f"/api/audit/{job_id}")
        if audit_failure:
            expected = "raw-interrupted"
            require(recovered["files"][0]["sourceStatus"] == "retained", "Recovery did not preserve the source")
            actual = in_container(container, "sha256sum", original).decode().split()[0]
            require(actual == fixtures["digest"](source), "Recovery did not restore the original bytes")
        else:
            expected = "raw-failed" if damage else ("raw-removed" if exclusive and can_replace else "raw-retained")
        original_entries = [entry["action"] for entry in audit if entry["sourcePath"].endswith("/IMG_bearbeitet.Cr2")]
        require(original_entries[-1] == expected, "Wrong durable source status")
        if audit_failure:
            require(("raw-removal-pending" in original_entries) == (audit_failure == "raw-removed"),
                    "Wrong removal intent for audit fault")
        if not can_replace:
            require("raw-samples-verified" in original_entries and "raw-removal-pending" not in original_entries,
                    "Partial verification was not recorded separately from removal")
        if exclusive and can_replace and not damage and not audit_failure:
            database = "/audit/rename-audit.sqlite"
            stale_audit = in_container(container, "cat", database)
            verify_rename_protection(container)
            renamed = f"{directory}/A_2022-01-02_001_bearbeitet.dng"
            copied = f"{directory}/Restore.dng"
            in_container(container, "cp", "--no-preserve=all", renamed, copied)
            rename_url = "/api/events/rename?" + urlencode({"path": event})
            rewritten = rewrite_without_marker(container, renamed)
            rename = api(container, "POST", rename_url, {"startNumber": 1})
            require(rename["rename"]["deleted"] == 0 and in_container(container, "cat", renamed) == rewritten,
                    "The known DNG path lost its protection after an external rewrite")
            docker("rm", "-f", container)
            container = None
            empty_audit_volume = docker("volume", "create").decode().strip()
            container = start(archive_volume, empty_audit_volume, exclusive)
            verify_lost_provenance(container, rename_url, copied)
            docker("rm", "-f", container)
            container = None
            stale_audit_volume = docker("volume", "create").decode().strip()
            docker("run", "--rm", "-i", "-v", f"{stale_audit_volume}:/audit", "--entrypoint", "sh", image,
                   "-ec", 'cat >"$1"; chown "$2:$2" /audit "$1"', "sh", database, uid, input=stale_audit)
            container = start(archive_volume, stale_audit_volume, exclusive)
            # This populated backup knows the conversion but predates its rename receipt.
            digest = in_container(container, "sha256sum", copied)
            api(container, "POST", rename_url, {"startNumber": 1}, expected_status=503)
            require(in_container(container, "sha256sum", copied) == digest, "The stale audit made the DNG deletable")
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
        if stale_audit_volume:
            docker("volume", "rm", stale_audit_volume)


def verify_nikon_cfa(source):
    image_data = docker("run", "--rm", "-i", "--entrypoint", "sh", image, "-ec", """
        cat >/tmp/source.NEF
        ligarchivar-dng convert 1.4 /tmp/source.NEF /tmp/output.dng
        ligarchivar-dng verify 1.4 /tmp/source.NEF /tmp/output.dng >&2
        cat /tmp/output.dng
        """, input=source.read_bytes())
    endian, entries = tiff_entries(image_data)
    field_type, count, field = entries[50829]  # ActiveArea
    require((field_type, count) == (4, 4), "Unexpected DNG ActiveArea layout")
    offset, = struct.unpack_from(endian + "I", image_data, field)
    top, left, _, _ = struct.unpack_from(endian + "4I", image_data, offset)
    require((top, left) == (0, 2), f"Unexpected visible origin for Nikon D200: {(top, left)}")
    field_type, count, field = entries[33422]  # CFAPattern
    # The NEF's Exif.SubImage2.CFAPattern is GRBG at the raw image origin.
    # LibRaw rounds the nominal odd margin up to two, retaining the raw phase.
    require((field_type, count) == (1, 4) and image_data[field:field + 4] == bytes((1, 0, 2, 1)),
            "DNG CFA does not match the Nikon D200 visible-area pattern")


with tempfile.TemporaryDirectory(prefix="ligarchivar-raw-fixture-") as work:
    for reference in fixtures["FIXTURES"]:
        original = Path(work) / "source.CR2"
        fixtures["download_fixture"](original, reference)
        can_replace = reference["can_replace"]
        test_installation(original, exclusive=True, can_replace=can_replace)
        print(f'{reference["name"]}: container conversion and audit verified', flush=True)
        if can_replace:
            for damage in ("truncated", "pixels", "matrix", "neutral"):
                test_installation(original, exclusive=True, can_replace=True, damage=damage)
                print(f'{reference["name"]}: source retained for {damage} DNG data', flush=True)
            for action in ("raw-removal-pending", "raw-removed"):
                test_installation(original, exclusive=True, can_replace=True, audit_failure=action)
                print(f'{reference["name"]}: source retained when {action} audit fails', flush=True)
        test_installation(original, exclusive=False, can_replace=can_replace,
                          profile="1.7", expected_version=reference["modern_version"])
        print(f'{reference["name"]}: DNG 1.7 profile read back and verified', flush=True)
    nikon = Path(work) / "source.NEF"
    fixtures["download_fixture"](nikon, {
        "id": 824,
        "file": "Nikon%20-%20D200%20-%2012bit%2012bit%20uncompressed%20%283%3A2%29.nef",
        "sha256": "d468895b0b30a60d05a7f6468d69f2f15830dd49b2d82698b34245072a22e747",
    })
    verify_nikon_cfa(nikon)
    print("Nikon D200: Bayer pattern verified against NEF metadata after LibRaw margin adjustment", flush=True)
