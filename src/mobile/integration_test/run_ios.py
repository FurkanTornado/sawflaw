#!/usr/bin/env python3
"""Run the iOS API integration test with disposable local services (macOS)."""
import importlib.util
import json
import os
from pathlib import Path
import secrets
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


def run(*args, **kwargs):
    return subprocess.run(args, check=True, text=True, capture_output=True, **kwargs).stdout.strip()


def free_port():
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        return sock.getsockname()[1]


def main():
    db = "sawflaw_mobile_" + uuid.uuid4().hex
    api_port, fixture_port = free_port(), free_port()
    base = f"http://127.0.0.1:{api_port}"
    spec = importlib.util.spec_from_file_location("fixture", FIXTURE)
    fixture = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(fixture)
    processes = []
    server = None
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
            server = ThreadingHTTPServer(("127.0.0.1", fixture_port), fixture.Handler)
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
                subprocess.run(["flutter", "test", "integration_test/ios_api_test.dart", "-d", DEVICE,
                    f"--dart-define=SAWFLAW_API_BASE_URL={base}",
                    f"--dart-define=SAWFLAW_TEST_PASSWORD={password}"], cwd=MOBILE, check=True)
    finally:
        for process in reversed(processes):
            if process.poll() is None:
                process.terminate()
                try:
                    process.wait(timeout=10)
                except subprocess.TimeoutExpired:
                    process.kill()
                    process.wait()
        if server:
            server.shutdown()
            server.server_close()
        if created:
            run("dropdb", "-h", "localhost", db)


if __name__ == "__main__":
    main()
