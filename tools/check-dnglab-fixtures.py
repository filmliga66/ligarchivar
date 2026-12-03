#!/usr/bin/env python3
"""Verify dnglab lossless conversion against two CC0 Canon captures."""

import hashlib
import json
import shutil
import subprocess
import tempfile
from pathlib import Path


FIXTURES = (
    {
        "name": "EOS 350D",
        "file": "Canon%20-%20EOS%20350D%20-%20RAW%20%283%3A2%29.CR2",
        "id": 758,
        "sha256": "8cbb84e04d93b005fe082da9c954122a612b5281af00aa088d767850f343fd38",
        "width": 3516,
        "height": 2328,
        "channels": 1,
        "photometric": 32803,  # CFA mosaic
        "active_area": [14, 42, 2328, 3516],
        "cfa": [0, 1, 1, 2],  # RGGB; active area starts on even row and column
    },
    {
        "name": "EOS 40D",
        "file": "Canon%20-%20EOS%2040D%20-%20sRAW2%20%28sRAW%29%20%283%3A2%29.CR2",
        "id": 2102,
        "sha256": "ba644e7dd2abe74eca260e67f0206ff113bf0f62e710f8130611e964d6be5bf1",
        "width": 1944,
        "height": 1296,
        "channels": 3,
        "photometric": 34892,  # LinearRaw, not rendered RGB
        "active_area": [3, 4, 1291, 1940],
        "cfa": None,
    },
)


def require(condition, message):
    if not condition:
        raise ValueError(message)


def dnglab(*arguments, **options):
    return subprocess.check_output(("dnglab", "-d", "error", *arguments), timeout=60, **options)


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def validate_pixels(raw, dng, fixture):
    source_pixels = dnglab("analyze", "--raw-pixel", raw)
    target_pixels = dnglab("analyze", "--raw-pixel", dng)
    magic = "P5" if fixture["channels"] == 1 else "P6"
    header = f'{magic} {fixture["width"]} {fixture["height"]} 65535\n'.encode()
    size = fixture["width"] * fixture["height"] * fixture["channels"] * 2
    require(source_pixels.startswith(header) and len(source_pixels) == len(header) + size,
            "Source must decode to one complete 16-bit image")
    require(source_pixels == target_pixels, "Decoded pixels differ")


def image_directories(directory):
    yield directory["entries"]
    for subdirectories in directory["sub"].values():
        for child in subdirectories:
            yield from image_directories(child)
    for child in directory["chain"]:
        yield from image_directories(child)


def tag(entries, number, field_type):
    return entries.get(str(number), {}).get("value", {}).get(field_type)


def validate_structure(dng, fixture):
    structure = json.loads(dnglab("analyze", "--structure", "--json", dng))
    root = structure["data"]["fileStructure"]["dng"]["tiff"]["file"]["chain"][0]
    require(tag(root["entries"], 50706, "Byte") is not None, "DNG version is missing")
    directories = list(image_directories(root))
    require(all("50828" not in entries for entries in directories), "Original RAW data is embedded")
    main_images = [entries for entries in directories if tag(entries, 254, "Long") == [0]]
    require(len(main_images) == 1, "Expected exactly one main image")
    main = main_images[0]
    require(tag(main, 262, "Short") == [fixture["photometric"]], "RAW image type differs")
    require(tag(main, 258, "Short") == [16] * fixture["channels"], "Sample precision differs")
    require(tag(main, 277, "Short") == [fixture["channels"]], "Sample count differs")
    require(tag(main, 284, "Short") == [1], "Samples must be in pixel order")
    require(tag(main, 50829, "Short") == fixture["active_area"], "Active area differs")
    if fixture["cfa"] is not None:
        require(tag(main, 33421, "Short") == [2, 2], "CFA repeat dimensions differ")
        require(tag(main, 33422, "Byte") == fixture["cfa"], "CFA pattern differs")
        require(tag(main, 50710, "Byte") == [0, 1, 2], "CFA color order differs")
        require(tag(main, 50711, "Short") == [1], "CFA layout is not rectangular")


def validate_metadata(raw, dng, fixture):
    source, target = (
        json.loads(dnglab("analyze", "--meta", "--json", path))["data"]["metadata"]
        for path in (raw, dng)
    )
    for field in ("rawWidth", "rawHeight", "bitDepth", "activeArea", "cropArea"):
        require(source["rawParams"][field] == target["rawParams"][field], f"{field} differs")
    for metadata in (source, target):
        require(metadata["rawMetadata"]["make"] == "Canon", "Camera make differs")
        require(metadata["rawMetadata"]["model"] == fixture["name"], "Camera model differs")
    for field in ("date_time_original", "offset_time_original", "sub_sec_time_original"):
        value = source["rawMetadata"]["exif"][field]
        require(value == target["rawMetadata"]["exif"][field], f"{field} differs")
    require(source["rawMetadata"]["exif"]["date_time_original"], "Fixture has no capture timestamp")


def validate_truncation(dng):
    truncated = dng.with_stem("truncated")
    shutil.copyfile(dng, truncated)
    with truncated.open("r+b") as stream:
        stream.truncate(truncated.stat().st_size // 2)
    try:
        dnglab("analyze", "--raw-pixel", truncated, stderr=subprocess.DEVNULL)
    except subprocess.CalledProcessError:
        return
    raise ValueError("Decoder accepted a DNG truncated to half its length")


def download_fixture(raw, fixture):
    url = f'https://raw.pixls.us/getfile.php/{fixture["id"]}/nice/{fixture["file"]}'
    subprocess.run(("curl", "--fail", "--location", "--silent", "--show-error", "--retry", "3",
                    "--max-time", "60", "--output", raw, url), check=True)
    require(digest(raw) == fixture["sha256"], "Reference download checksum differs")


def check_fixture(directory, fixture):
    raw = directory / (fixture["name"] + ".Cr2")
    dng = raw.with_suffix(".dng")
    download_fixture(raw, fixture)
    dnglab("convert", "-c", "lossless", "--embed-raw", "false", raw, dng)
    validate_structure(dng, fixture)
    validate_pixels(raw, dng, fixture)
    validate_metadata(raw, dng, fixture)
    validate_truncation(dng)
    require(digest(raw) == fixture["sha256"], "Conversion modified the original")
    print(f'{fixture["name"]}: RAW and DNG match', flush=True)


if __name__ == "__main__":
    for reference in FIXTURES:
        with tempfile.TemporaryDirectory(prefix="ligarchivar-dnglab-") as directory:
            check_fixture(Path(directory), reference)
