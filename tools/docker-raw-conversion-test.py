#!/usr/bin/env python3
"""Exercise confirmed conversion and RAW retention on disposable Docker volumes."""

import json
import runpy
import subprocess
import sys
import tempfile
import time
from pathlib import Path
from urllib.parse import urlencode

fixtures = runpy.run_path(str(Path(__file__).with_name("check-dnglab-fixtures.py")))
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


def start(archive_volume, audit_volume, exclusive, damage=None):
    converter = ["-e", "DNGLAB_PATH=/tmp/test-dnglab"] if damage else []
    container = docker("run", "--detach",
                       "--mount", f"type=volume,source={archive_volume},target=/archive",
                       "--mount", f"type=volume,source={audit_volume},target=/audit",
                       "-e", f"AUTH_USERNAME={account['username']}", "-e", f"AUTH_PASSWORD={account['password']}",
                       "-e", f"PUID={uid}", "-e", f"PGID={uid}",
                       "-e", f"RAW_EXCLUSIVE_ARCHIVE={str(exclusive).lower()}", *converter, image).decode().strip()
    try:
        in_container(container, "curl", "-fsS", "--max-time", "2", "--retry", "25",
                     "--retry-connrefused", "--retry-max-time", "25", local_url + "/health")
        if damage:
            install_damaging_converter(container, damage)
        api(container, "POST", "/api/auth/login", account)
        return container
    except Exception:
        subprocess.run(["docker", "logs", container], check=False)
        docker("rm", "-f", container)
        raise


def install_damaging_converter(container, damage):
    wrapper = b"""#!/bin/sh
set -eu
for target do :; done
"""
    if damage == "truncated":
        wrapper += b"""
/usr/bin/dnglab "$@"
if [ "${3:-}" = convert ]; then
    truncate -s 512 "$target"
fi
"""
    else:
        wrapper += b"""
if [ "${4:-}" = --raw-pixel ] && [ "${target##*.}" = dng ]; then
    samples=$(mktemp)
    trap 'rm -f -- "$samples"' EXIT
    /usr/bin/dnglab "$@" > "$samples"
    head -c 19 "$samples"
    printf '\\377'
    tail -c +21 "$samples"
else
    exec /usr/bin/dnglab "$@"
fi
"""
    docker("exec", "-i", container, "sh", "-ec",
           'cat >/tmp/test-dnglab; chmod 755 /tmp/test-dnglab', input=wrapper)


def convert(container, source, expected_removal, damage=None):
    name = "IMG_bearbeitet.Cr2"
    original = f"{directory}/{name}"
    target = f"{directory}/IMG_bearbeitet.dng"
    in_container(container, "install", "-d", "-m", "0755", "-o", uid, "-g", uid, directory)
    docker("exec", "-i", "--user", f"{uid}:{uid}", container,
           "sh", "-ec", 'cat > "$1"; touch -m -t 202204030605.07 "$1"', "sh", original, input=source.read_bytes())
    confirmed_time = in_container(container, "stat", "-c", "%y", original)
    arguments = "?" + urlencode({"path": event})
    preview = api(container, "GET", "/api/events/raw/preview" + arguments)
    require(preview["candidates"] == [{
        "sourceName": name, "targetName": "IMG_bearbeitet.dng", "exclusionReason": None,
        "removeOriginal": expected_removal,
    }], f"Unexpected preview: {preview}")
    job = api(container, "POST", "/api/events/raw" + arguments, {"confirmationToken": preview["confirmationToken"]})
    for _ in range(60):
        job = api(container, "GET", "/api/events/raw" + arguments)
        if job["state"] != "running":
            break
        time.sleep(0.25)
    require(job["state"] == "completed", f"Unexpected job result: {job}")
    result = job["files"][0]
    require(result["state"] == ("failed" if damage else "created"), f"Unexpected conversion result: {result}")
    if damage == "pixels":
        require("Bildwerte" in result["reason"], f"Expected a sample mismatch: {result}")
    require(result["sourceStatus"] == ("removed" if expected_removal and not damage else "retained"),
            f"Unexpected source state: {result}")
    if damage:
        in_container(container, "sh", "-ec", 'test ! -e "$1"', "sh", target)
    else:
        require(in_container(container, "stat", "-c", "%y", target) == confirmed_time, "DNG timestamp differs")
    if expected_removal and not damage:
        in_container(container, "sh", "-ec", 'test ! -e "$1"', "sh", original)
    else:
        expected = fixtures["digest"](source)
        actual = in_container(container, "sha256sum", original).decode().split()[0]
        require(actual == expected, "Original was changed")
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


def test_installation(source, exclusive, damage=None):
    archive_volume = docker("volume", "create").decode().strip()
    audit_volume = docker("volume", "create").decode().strip()
    container = None
    try:
        container = start(archive_volume, audit_volume, exclusive, damage)
        job_id = convert(container, source, expected_removal=exclusive, damage=damage)
        docker("rm", "-f", container)
        container = None
        container = start(archive_volume, audit_volume, exclusive)
        recovered = api(container, "GET", "/api/events/raw?" + urlencode({"path": event, "id": job_id}))
        require(recovered["state"] == "completed" and recovered["id"] == job_id, "Result did not survive restart")
        audit = api(container, "GET", f"/api/audit/{job_id}")
        expected = "raw-failed" if damage else ("raw-removed" if exclusive else "raw-retained")
        require([entry["action"] for entry in audit][-1] == expected, "Wrong durable source status")
        if exclusive and not damage:
            verify_rename_protection(container)
    except Exception:
        if container:
            subprocess.run(["docker", "logs", container], check=False)
        raise
    finally:
        if container:
            docker("rm", "-f", container)
        docker("volume", "rm", audit_volume, archive_volume)


with tempfile.TemporaryDirectory(prefix="ligarchivar-raw-fixture-") as work:
    for reference, exclusive in zip(fixtures["FIXTURES"], [True, False], strict=True):
        original = Path(work) / "source.CR2"
        fixtures["download_fixture"](original, reference)
        test_installation(original, exclusive)
        print(f'{reference["name"]}: container conversion and audit verified', flush=True)
        if exclusive:
            for damage in ("truncated", "pixels"):
                test_installation(original, exclusive, damage=damage)
                print(f'{reference["name"]}: source retained for {damage} DNG data', flush=True)
