#!/usr/bin/env python3
"""Run the iOS API integration test with disposable local services (macOS)."""
import importlib.util
import io
import json
import os
from pathlib import Path
import secrets
import re
from http.server import BaseHTTPRequestHandler
import socket
import subprocess
import tempfile
import threading
import time
from http.server import ThreadingHTTPServer
import urllib.request
import uuid

ROOT = Path(__file__).resolve().parents[3]
MOBILE = ROOT / "src/mobile"
FIXTURE = ROOT / "tests/backend/integration/M01-W04-G08-P01-mock-services.py"
DEVICE = os.environ["SAWFLAW_SIMULATOR_ID"]
hold_next = threading.Event()
hold_entered = threading.Event()
release_hold = threading.Event()


def run(*args, **kwargs):
    return subprocess.run(args, check=True, text=True, capture_output=True, **kwargs).stdout.strip()


def free_port():
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        return sock.getsockname()[1]


class CaptureHandler(BaseHTTPRequestHandler):
    def log_message(self, *_):
        pass

    def do_GET(self):
        name = self.path.removeprefix("/")
        if name in ("_hold-next", "_hold-state", "_release"):
            if name == "_hold-next":
                hold_entered.clear()
                release_hold.clear()
                hold_next.set()
            elif name == "_release":
                release_hold.set()
            self.send_response(200 if name != "_hold-state" or hold_entered.is_set() else 409)
            self.end_headers()
            return
        if name.startswith("_check-waiting/"):
            try:
                submission = str(uuid.UUID(name.split("/", 1)[1]))
            except ValueError:
                self.send_error(400)
                return
            query = (
                "SELECT EXISTS(SELECT 1 FROM submissions WHERE id = '%s' "
                "AND match_status = 'AwaitingUser' AND publication_status = 'Pending') "
                "AND NOT EXISTS(SELECT 1 FROM jobs WHERE submission_id = '%s' "
                "AND status IN ('Queued','Processing'))" % (submission, submission)
            )
            result = run("psql", "-h", "localhost", "-d", self.database, "-Atqc", query)
            self.send_response(200 if result == "t" else 409)
            self.end_headers()
            return
        if name == "_grant-location":
            result = subprocess.run(["xcrun", "simctl", "privacy", DEVICE, "grant", "location", "com.sawflaw.sawflaw"], capture_output=True)
            self.send_response(200 if result.returncode == 0 else 500)
            self.end_headers()
            return
        self.send_error(404)

    def do_POST(self):
        name = self.path.removeprefix("/")
        length = int(self.headers.get("Content-Length", "0"))
        if not re.fullmatch(r"[a-z0-9-]{1,60}", name) or not 0 < length <= 12 * 1024 * 1024:
            self.send_error(400)
            return
        data = self.rfile.read(length)
        if not data.startswith(b"\x89PNG\r\n\x1a\n"):
            self.send_error(400)
            return
        if os.environ.get("SAWFLAW_EVIDENCE_DIR"):
            target = Path(os.environ["SAWFLAW_EVIDENCE_DIR"])
            target.mkdir(parents=True, exist_ok=True)
            (target / (name + ".png")).write_bytes(data)
        self.send_response(200)
        self.end_headers()


def delayed_fixture_handler(handler):
    class DelayedHandler(handler):
        def do_POST(self):
            if self.path == "/internal/v1/analyze" and hold_next.is_set():
                hold_next.clear()
                data = self.rfile.read(int(self.headers["Content-Length"]))
                self.rfile = io.BytesIO(data)
                hold_entered.set()
                release_hold.wait(timeout=15)
            super().do_POST()
    return DelayedHandler


def main():
    db = "sawflaw_mobile_" + uuid.uuid4().hex
    api_port, fixture_port = free_port(), free_port()
    base = f"http://127.0.0.1:{api_port}"
    spec = importlib.util.spec_from_file_location("fixture", FIXTURE)
    fixture = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(fixture)
    processes = []
    server = None
    capture = None
    created = False
    try:
        run("createdb", "-h", "localhost", db)
        created = True
        user = run("psql", "-h", "localhost", "-d", "postgres", "-Atqc", "select current_user")
        with tempfile.TemporaryDirectory(prefix="sawflaw-mobile-") as tmp:
            env = os.environ.copy()
            env.update({
                "ConnectionStrings__SawFlaw": f"Host=localhost;Database={db};Username={user}",
                "Authentication__SigningKey": secrets.token_hex(32),
                "Media__RootPath": str(Path(tmp) / "media"),
                "Inference__BaseUrl": f"http://127.0.0.1:{fixture_port}",
                "Inference__InternalToken": fixture.INTERNAL_TOKEN,
                "ASPNETCORE_URLS": base, "DOTNET_ENVIRONMENT": "Development",
            })
            api = ROOT / "src/backend/SawFlaw.Api/bin/Debug/net10.0/SawFlaw.Api.dll"
            worker = ROOT / "src/backend/SawFlaw.Worker/bin/Debug/net10.0/SawFlaw.Worker.dll"
            run("dotnet", str(api), "--migrate", env=env)
            server = ThreadingHTTPServer(("127.0.0.1", fixture_port), delayed_fixture_handler(fixture.Handler))
            threading.Thread(target=server.serve_forever, daemon=True).start()
            with open(Path(tmp) / "services.log", "w+") as log:
                for dll in (api, worker):
                    processes.append(subprocess.Popen(["dotnet", str(dll)], env=env, stdout=log, stderr=log))
                for _ in range(150):
                    try:
                        with urllib.request.urlopen(base + "/healthz", timeout=1):
                            break
                    except OSError:
                        time.sleep(.2)
                else:
                    raise RuntimeError("API did not start")
                password = secrets.token_urlsafe(24)
                req = urllib.request.Request(base + "/api/auth/register",
                    data=json.dumps({"email": "ios-admin@example.test", "password": password}).encode(),
                    headers={"Content-Type": "application/json"}, method="POST")
                with urllib.request.urlopen(req) as response:
                    if response.status != 201:
                        raise RuntimeError("Admin registration failed")
                run("psql", "-h", "localhost", "-d", db, "-v", "ON_ERROR_STOP=1", "-c",
                    "INSERT INTO user_roles(user_id,role_name) SELECT id,'admin' FROM users WHERE email_normalized='IOS-ADMIN@EXAMPLE.TEST'")
                run("xcrun", "simctl", "location", DEVICE, "set", "41.0082,28.9784")
                # A permission can only be granted to an installed app; otherwise the test waits on the iOS dialog.
                run("flutter", "build", "ios", "--simulator", "--debug", cwd=MOBILE)
                run("xcrun", "simctl", "install", DEVICE, str(MOBILE / "build/ios/iphonesimulator/Runner.app"))
                run("xcrun", "simctl", "privacy", DEVICE, "grant", "location", "com.sawflaw.sawflaw")
                CaptureHandler.database = db
                capture = ThreadingHTTPServer(("127.0.0.1", 0), CaptureHandler)
                threading.Thread(target=capture.serve_forever, daemon=True).start()
                capture_url = f"http://127.0.0.1:{capture.server_port}"
                if not os.environ.get("SAWFLAW_LIFECYCLE_ONLY"):
                    subprocess.run(["flutter", "test", "integration_test/ios_api_test.dart", "-d", DEVICE,
                        f"--dart-define=SAWFLAW_API_BASE_URL={base}",
                        f"--dart-define=SAWFLAW_CHECK_URL={capture_url}",
                        f"--dart-define=SAWFLAW_TEST_PASSWORD={password}"], cwd=MOBILE, check=True)
                    run("xcrun", "simctl", "location", DEVICE, "set", "41.02,29.04")
                    result = subprocess.run(["flutter", "test", "integration_test/ios_ui_test.dart", "-d", DEVICE,
                        f"--dart-define=SAWFLAW_API_BASE_URL={base}",
                        f"--dart-define=SAWFLAW_TEST_PASSWORD={password}",
                        f"--dart-define=SAWFLAW_CAPTURE_URL={capture_url}"], cwd=MOBILE, check=False)
                    if result.returncode:
                        raise RuntimeError("iOS UI integration test failed")
                native_env = env.copy()
                native_env.update({"SAWFLAW_API_BASE_URL": base, "SAWFLAW_TEST_PASSWORD": password})
                subprocess.run(["python3", str(MOBILE / "integration_test/run_native_lifecycle.py")],
                               cwd=MOBILE, env=native_env, check=True)
    finally:
        for process in reversed(processes):
            if process.poll() is None:
                process.terminate()
                try:
                    process.wait(timeout=10)
                except subprocess.TimeoutExpired:
                    process.kill()
                    process.wait()
        if capture:
            capture.shutdown()
            capture.server_close()
        if server:
            server.shutdown()
            server.server_close()
        if created:
            run("dropdb", "-h", "localhost", db)


if __name__ == "__main__":
    main()
