#!/usr/bin/env python3
"""Check process restart and the persistent inbox against the temporary API."""
import json
import os
from pathlib import Path
import shutil
import tempfile
import time
import urllib.request
import uuid

from run_native_gallery import DEVICE, MOBILE, NATIVE, run, synthetic_photo


def main():
    base = os.environ["SAWFLAW_API_BASE_URL"]
    password = os.environ["SAWFLAW_TEST_PASSWORD"]
    email = f"lifecycle-{uuid.uuid4().hex}@example.test"

    def request(path, data=None, headers=None):
        req = urllib.request.Request(base + path, data=data, headers=headers or {})
        with urllib.request.urlopen(req, timeout=15) as response:
            return json.load(response)

    def json_post(path, body):
        return request(path, json.dumps(body).encode(), {"Content-Type": "application/json"})

    json_post("/api/auth/register", {"email": email, "password": password})
    token = json_post("/api/auth/login", {"email": email, "password": password})["accessToken"]
    with tempfile.TemporaryDirectory(prefix="sawflaw-lifecycle-") as tmp:
        directory = Path(tmp)
        photo = synthetic_photo(directory).read_bytes()
        boundary = "sawflaw-" + uuid.uuid4().hex
        fields = {"captureSource": "gallery", "locationSource": "pin",
                  "latitude": "40.5", "longitude": "30.5"}
        body = bytearray()
        for key, value in fields.items():
            body.extend(f"--{boundary}\r\nContent-Disposition: form-data; name=\"{key}\"\r\n\r\n{value}\r\n".encode())
        body.extend(f"--{boundary}\r\nContent-Disposition: form-data; name=\"file\"; filename=\"synthetic.jpg\"\r\nContent-Type: image/jpeg\r\n\r\n".encode())
        body.extend(photo)
        body.extend(f"\r\n--{boundary}--\r\n".encode())
        request("/api/submissions", bytes(body), {
            "Authorization": f"Bearer {token}", "Idempotency-Key": uuid.uuid4().hex,
            "Content-Type": f"multipart/form-data; boundary={boundary}"})
        for _ in range(150):
            inbox = request("/api/notifications", headers={"Authorization": f"Bearer {token}"})
            if any(item["kind"] == "analysis-result" for item in inbox):
                break
            time.sleep(.4)
        else:
            raise RuntimeError("Analysis notification did not arrive")

        for file in NATIVE.iterdir():
            shutil.copy(file, directory / file.name)
        (directory / "TestConfig.swift").write_text(
            "enum TestConfig { static let email = " + json.dumps(email) + " }\n")
        env = os.environ.copy()
        env["SAWFLAW_NATIVE_CHECK_DIR"] = tmp
        env["GEM_HOME"] = str(Path(run("brew", "--prefix", "cocoapods")) / "libexec")
        ruby = str(Path(run("brew", "--prefix", "ruby")) / "bin/ruby")
        run(ruby, str(directory / "create_project.rb"), env=env)
        run("flutter", "build", "ios", "--simulator", "--debug",
            "-t", "integration_test/native_session_bootstrap.dart",
            f"--dart-define=SAWFLAW_API_BASE_URL={base}",
            f"--dart-define=SAWFLAW_LIFECYCLE_EMAIL={email}",
            f"--dart-define=SAWFLAW_TEST_PASSWORD={password}",
            f"--dart-define=SAWFLAW_LIFECYCLE_RUN={uuid.uuid4().hex}", cwd=MOBILE)
        run("xcrun", "simctl", "install", DEVICE, str(MOBILE / "build/ios/iphonesimulator/Runner.app"))
        result = directory / "result.xcresult"
        run("xcodebuild", "-project", str(directory / "NativeCheck.xcodeproj"), "-scheme", "NativeCheck",
            "-destination", f"platform=iOS Simulator,id={DEVICE}", "-derivedDataPath", str(directory / "build"),
            "-resultBundlePath", str(result), "-only-testing:NativeCheckTests/LifecycleTests",
            "CODE_SIGNING_ALLOWED=NO", "test")
        attachments = directory / "attachments"
        run("xcrun", "xcresulttool", "export", "attachments", "--path", str(result), "--output-path", str(attachments))
        if os.environ.get("SAWFLAW_EVIDENCE_DIR"):
            manifest = json.loads((attachments / "manifest.json").read_text())
            item = next(a for test in manifest for a in test["attachments"]
                        if a["suggestedHumanReadableName"].startswith("process-reopened-inbox"))
            target = Path(os.environ["SAWFLAW_EVIDENCE_DIR"])
            target.mkdir(parents=True, exist_ok=True)
            shutil.copy(attachments / item["exportedFileName"], target / "process-reopened-inbox.png")
    print("Process restart and inbox test passed.")


if __name__ == "__main__":
    main()
