#!/usr/bin/env python3
"""Verify native gallery EXIF on the explicitly selected test simulator."""
import json
import os
from pathlib import Path
import shutil
import struct
import subprocess
import tempfile
import zlib

MOBILE = Path(__file__).resolve().parents[1]
NATIVE = Path(__file__).resolve().parent / "native"
DEVICE = os.environ["SAWFLAW_SIMULATOR_ID"]


def run(*args, **kwargs):
    result = subprocess.run(args, text=True, capture_output=True, **kwargs)
    if result.returncode:
        raise RuntimeError(f"{args[0]} failed:\n{result.stdout[-6000:]}\n{result.stderr[-2000:]}")
    return result.stdout.strip()


def synthetic_photo(directory):
    width, height = 640, 480
    rows = bytearray()
    for y in range(height):
        rows.append(0)
        for x in range(width):
            dark = ((x - 320) / 160) ** 2 + ((y - 240) / 110) ** 2 < 1
            rows.extend((40, 45, 50) if dark else (110, 115, 120))

    def chunk(tag, data):
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data))

    png = directory / "synthetic.png"
    png.write_bytes(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0))
                    + chunk(b"IDAT", zlib.compress(rows)) + chunk(b"IEND", b""))
    jpg = directory / "synthetic.jpg"
    # Larger than the picker's 2560 px limit, so the check covers the shrinking path.
    run("sips", "-z", "3024", "4032", "-s", "format", "jpeg", str(png), "--out", str(jpg))

    def entry(tag, kind, count, value):
        return struct.pack("<HHI", tag, kind, count) + value

    def integer(value):
        return struct.pack("<I", value)

    tiff = b"II" + struct.pack("<H", 42) + integer(8)
    tiff += struct.pack("<H", 1) + entry(0x8825, 4, 1, integer(26)) + integer(0)
    tiff += (struct.pack("<H", 4) + entry(1, 2, 2, b"N\0\0\0") + entry(2, 5, 3, integer(80))
             + entry(3, 2, 2, b"E\0\0\0") + entry(4, 5, 3, integer(104)) + integer(0))
    tiff += b"\0" * (80 - len(tiff))
    for number in (41, 1, 12, 29, 2, 24):
        tiff += struct.pack("<II", number, 1)
    exif = b"Exif\0\0" + tiff
    original = jpg.read_bytes()
    jpg.write_bytes(original[:2] + b"\xff\xe1" + struct.pack(">H", len(exif) + 2) + exif + original[2:])
    return jpg


def main():
    with tempfile.TemporaryDirectory(prefix="sawflaw-native-") as tmp:
        directory = Path(tmp)
        for file in NATIVE.iterdir():
            shutil.copy(file, directory / file.name)
        env = os.environ.copy()
        env["SAWFLAW_NATIVE_CHECK_DIR"] = tmp
        env["GEM_HOME"] = str(Path(run("brew", "--prefix", "cocoapods")) / "libexec")
        ruby = str(Path(run("brew", "--prefix", "ruby")) / "bin/ruby")
        run(ruby, str(directory / "create_project.rb"), env=env)
        run("flutter", "build", "ios", "--simulator", "--debug", "-t", "lib/main.dart", cwd=MOBILE)
        run("xcrun", "simctl", "install", DEVICE, str(MOBILE / "build/ios/iphonesimulator/Runner.app"))
        run("xcrun", "simctl", "addmedia", DEVICE, str(synthetic_photo(directory)))
        result = directory / "result.xcresult"
        run("xcodebuild", "-project", str(directory / "NativeCheck.xcodeproj"), "-scheme", "NativeCheck",
            "-destination", f"platform=iOS Simulator,id={DEVICE}", "-derivedDataPath", str(directory / "build"),
            "-resultBundlePath", str(result), "-only-testing:NativeCheckTests/GalleryTests",
            "CODE_SIGNING_ALLOWED=NO", "test")
        attachments = directory / "attachments"
        run("xcrun", "xcresulttool", "export", "attachments", "--path", str(result), "--output-path", str(attachments))
        manifest = json.loads((attachments / "manifest.json").read_text())
        if os.environ.get("SAWFLAW_EVIDENCE_DIR"):
            target = Path(os.environ["SAWFLAW_EVIDENCE_DIR"])
            target.mkdir(parents=True, exist_ok=True)
            item = next(a for test in manifest for a in test["attachments"]
                        if a["suggestedHumanReadableName"].startswith("native-gallery-exif"))
            shutil.copy(attachments / item["exportedFileName"], target / "native-gallery-exif.png")
        print("Native gallery EXIF test passed.")


if __name__ == "__main__":
    main()
