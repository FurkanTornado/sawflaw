#!/usr/bin/env python3
"""Safe, loopback-only regression for G04 F-02 timeout/retry serialization.

Requires a fresh isolated G04 API, mock AI, PostgreSQL/PostGIS database, private
media volume, and built worker supplied through the G04_* environment variables.
The only media generated here is a valid synthetic PNG.
"""

import hashlib
import json
import os
import secrets
import signal
import socket
import struct
import subprocess
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
import uuid
import zlib
from datetime import datetime
from pathlib import Path


REPO_ROOT = Path(os.environ["G04_WORKSPACE_ROOT"]).resolve()
RUN_ROOT = Path(os.environ["G04_RUN_ROOT"]).resolve()
API_BASE = os.environ["G04_API_BASE_URL"].rstrip("/")
MOCK_BASE = os.environ["G04_MOCK_AI_BASE_URL"].rstrip("/")
DATABASE = os.environ["G04_DATABASE"]
PGHOST = os.environ.get("PGHOST", "127.0.0.1")
PGPORT = int(os.environ["PGPORT"])
PGDATA = Path(os.environ["G04_PGDATA"]).resolve()
MEDIA_ROOT = Path(os.environ["G04_MEDIA_ROOT"]).resolve()
DATA_PROTECTION_KEY_ROOT = Path(os.environ["G04_DATA_PROTECTION_KEY_ROOT"]).resolve()
WORKER_DLL = Path(os.environ["G04_WORKER_DLL"]).resolve()
API_DLL = Path(os.environ["G04_API_DLL"]).resolve()
MOCK_AI_SCRIPT = Path(os.environ["G04_MOCK_AI_SCRIPT"]).resolve()
WORKER_CONN = f"Host=127.0.0.1;Port={PGPORT};Database={DATABASE};Username=postgres;Pooling=false"
INTERNAL_TOKEN = secrets.token_urlsafe(32)
LOG_DIR = Path(os.environ["G04_LOG_DIR"]).resolve()
OUTPUT_ROOT = (REPO_ROOT / ".test-output/M01-W02-G04-P01").resolve()


def require(condition: bool, message: str) -> None:
    if not condition:
        raise RuntimeError(message)


def require_loopback(base_url: str, name: str) -> None:
    parsed = urllib.parse.urlparse(base_url)
    require(parsed.scheme == "http" and parsed.hostname == "127.0.0.1", f"{name} must use http://127.0.0.1")
    require(parsed.username is None and parsed.password is None, f"{name} must not include user information")
    require(parsed.path in ("", "/") and not parsed.query and not parsed.fragment,
            f"{name} must be a loopback origin without a path, query, or fragment")
    require(parsed.port is not None, f"{name} must specify its isolated loopback port")


require(RUN_ROOT.is_relative_to(REPO_ROOT) and RUN_ROOT.name.startswith(".g04-f02-isolated-"),
        "G04_RUN_ROOT must be a fresh .g04-f02-isolated-* directory inside SawFlaw")
require((REPO_ROOT / "AGENTS.md").is_file() and (REPO_ROOT / "src/backend").is_dir(),
        "G04_WORKSPACE_ROOT must be the SawFlaw root")
require_loopback(API_BASE, "G04_API_BASE_URL")
require_loopback(MOCK_BASE, "G04_MOCK_AI_BASE_URL")
require(PGHOST == "127.0.0.1", "PGHOST must be 127.0.0.1")
require(DATABASE.startswith("sawflaw_g04_f02_"), "G04_DATABASE must be a dedicated synthetic F-02 database")
require(PGPORT >= 49152 and PGDATA.is_relative_to(RUN_ROOT),
        "G04 PostgreSQL must use a private high port and PGDATA inside G04_RUN_ROOT")
require(MEDIA_ROOT.is_relative_to(RUN_ROOT) and MEDIA_ROOT.name == "private-media-volume",
        "G04_MEDIA_ROOT must be a new private volume under G04_RUN_ROOT")
require(DATA_PROTECTION_KEY_ROOT.is_relative_to(RUN_ROOT),
        "G04_DATA_PROTECTION_KEY_ROOT must be inside G04_RUN_ROOT")
MOCK_SLOT_FILE = RUN_ROOT / "mock-ai-analysis-slot.lock"
require(LOG_DIR.is_relative_to(OUTPUT_ROOT) and LOG_DIR != OUTPUT_ROOT,
        "G04_LOG_DIR must point to a run directory under .test-output/M01-W02-G04-P01")
require(WORKER_DLL.is_relative_to(RUN_ROOT) and WORKER_DLL.is_file(),
        "G04_WORKER_DLL must be built inside G04_RUN_ROOT")
require(API_DLL.is_relative_to(RUN_ROOT) and API_DLL.is_file(),
        "G04_API_DLL must be built inside G04_RUN_ROOT")
require(MOCK_AI_SCRIPT.is_relative_to(RUN_ROOT) and MOCK_AI_SCRIPT.is_file(),
        "G04_MOCK_AI_SCRIPT must be inside G04_RUN_ROOT")
require(not MOCK_SLOT_FILE.exists(), "G04 mock slot file must be new and isolated")
for variable in ("DOTNET_CLI_HOME", "NUGET_PACKAGES", "NUGET_HTTP_CACHE_PATH", "NUGET_PLUGINS_CACHE_PATH",
                 "TMPDIR", "XDG_CACHE_HOME", "XDG_CONFIG_HOME", "XDG_DATA_HOME"):
    value = os.environ.get(variable)
    require(value is not None and Path(value).resolve().is_relative_to(RUN_ROOT),
            f"{variable} must point inside G04_RUN_ROOT")

LOG_DIR.mkdir(parents=True, exist_ok=True)
WORKER_LOG = LOG_DIR / "f02-timeout-serialization-worker.log"


def http_json(method: str, url: str, body=None, token: str | None = None):
    headers = {"Accept": "application/json"}
    data = None
    if body is not None:
        headers["Content-Type"] = "application/json"
        data = json.dumps(body).encode("utf-8")
    if token:
        headers["Authorization"] = f"Bearer {token}"
    req = urllib.request.Request(url, data=data, headers=headers, method=method)
    try:
        with urllib.request.urlopen(req, timeout=15) as response:
            raw = response.read()
            return response.status, json.loads(raw.decode("utf-8")) if raw else None
    except urllib.error.HTTPError as error:
        raw = error.read()
        return error.code, json.loads(raw.decode("utf-8")) if raw else None


def psql(sql: str) -> str:
    env = os.environ.copy()
    env.pop("PGPASSWORD", None)
    env.update({"PGHOST": PGHOST, "PGPORT": str(PGPORT), "PGDATABASE": DATABASE, "PGUSER": "postgres"})
    result = subprocess.run(
        ["psql", "-X", "-h", PGHOST, "-p", str(PGPORT), "-d", DATABASE,
         "-v", "ON_ERROR_STOP=1", "-Atqc", sql],
        check=True, capture_output=True, text=True, env=env, timeout=30,
    )
    return result.stdout.strip()


def wait_until(predicate, timeout_seconds: float, description: str) -> None:
    deadline = time.monotonic() + timeout_seconds
    while time.monotonic() < deadline:
        if predicate():
            return
        time.sleep(0.08)
    raise TimeoutError(f"Timed out waiting for {description}")


def stop_local_services(processes, logs) -> None:
    for process, shutdown_signal in reversed(processes):
        if process.poll() is None:
            try:
                process.send_signal(shutdown_signal)
                process.wait(timeout=15)
            except ProcessLookupError:
                pass
            except subprocess.TimeoutExpired:
                process.kill()
                process.wait(timeout=10)
    for log in logs:
        log.close()


def start_local_services():
    require((PGDATA / "PG_VERSION").is_file(), "isolated PostgreSQL PGDATA must be initialized")
    server_data_directory = Path(psql("SELECT current_setting('data_directory')")).resolve()
    require(server_data_directory == PGDATA, "loopback database is not served from the isolated G04_PGDATA")
    require(bool(psql("SELECT postgis_full_version()")), "isolated synthetic database must have PostGIS enabled")
    if MEDIA_ROOT.exists():
        require(not any(path.is_file() for path in MEDIA_ROOT.rglob("*")), "private media volume must contain no prior files")
    if DATA_PROTECTION_KEY_ROOT.exists():
        require(not any(path.is_file() for path in DATA_PROTECTION_KEY_ROOT.rglob("*")),
                "Data Protection key directory must contain no prior keys")

    api_port = urllib.parse.urlparse(API_BASE).port
    mock_port = urllib.parse.urlparse(MOCK_BASE).port
    require(api_port is not None and mock_port is not None and api_port != mock_port,
            "API and mock AI need distinct explicit loopback ports")
    for port, name in ((api_port, "API"), (mock_port, "mock AI")):
        try:
            with socket.socket() as listener:
                listener.bind(("127.0.0.1", port))
        except OSError as error:
            raise RuntimeError(f"isolated {name} port is already occupied") from error

    logs = []
    processes = []
    try:
        mock_log = (LOG_DIR / "f02-timeout-serialization-mock-ai.log").open("w", encoding="utf-8")
        logs.append(mock_log)
        mock_env = os.environ.copy()
        mock_env.update({
            "MOCK_AI_HOST": "127.0.0.1",
            "MOCK_AI_PORT": str(mock_port),
            "MOCK_AI_INTERNAL_TOKEN": INTERNAL_TOKEN,
            "MOCK_AI_SLOT_FILE": str(MOCK_SLOT_FILE),
        })
        mock = subprocess.Popen([sys.executable, str(MOCK_AI_SCRIPT)], stdout=mock_log, stderr=subprocess.STDOUT, env=mock_env)
        processes.append((mock, signal.SIGINT))
        wait_until(
            lambda: service_healthy(mock, MOCK_BASE + "/healthz"),
            10, "isolated localhost mock AI readiness",
        )

        api_log = (LOG_DIR / "f02-timeout-serialization-api.log").open("w", encoding="utf-8")
        logs.append(api_log)
        api_env = os.environ.copy()
        api_env.update({
            "ASPNETCORE_URLS": API_BASE,
            "ConnectionStrings__SawFlaw": WORKER_CONN,
            "Authentication__SigningKey": secrets.token_urlsafe(64),
            "Authentication__Issuer": "sawflaw-g04-f02-isolated",
            "Authentication__Audience": "sawflaw-g04-f02-synthetic",
            "DataProtection__KeyDirectory": str(DATA_PROTECTION_KEY_ROOT),
            "Media__RootPath": str(MEDIA_ROOT),
            "Media__MaxUploadBytes": "524288",
            "Media__MinWidth": "32",
            "Media__MinHeight": "32",
            "DOTNET_NOLOGO": "1",
            "DOTNET_CLI_TELEMETRY_OPTOUT": "1",
        })
        api_env.pop("PGPASSWORD", None)
        api = subprocess.Popen(["dotnet", str(API_DLL)], stdout=api_log, stderr=subprocess.STDOUT, env=api_env)
        processes.append((api, signal.SIGTERM))
        wait_until(
            lambda: service_healthy(api, API_BASE + "/healthz"),
            30, "isolated localhost API readiness",
        )
        return processes, logs
    except Exception:
        stop_local_services(processes, logs)
        raise


def service_healthy(process, url: str) -> bool:
    if process.poll() is not None:
        return False
    try:
        request = urllib.request.Request(url, method="GET")
        with urllib.request.urlopen(request, timeout=2) as response:
            return response.status == 200
    except (urllib.error.URLError, TimeoutError, OSError):
        return False


def png(seed: int) -> bytes:
    def chunk(tag: bytes, payload: bytes) -> bytes:
        crc = zlib.crc32(tag + payload) & 0xFFFFFFFF
        return struct.pack(">I", len(payload)) + tag + payload + struct.pack(">I", crc)

    width = height = 64
    ihdr = struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0)
    rows = bytearray()
    for y in range(height):
        rows.append(0)
        rows.extend(bytes(((seed * 37 + y) % 256, (seed * 53 + y * 3) % 256,
                           (seed * 71 + y * 5) % 256)) * width)
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", ihdr) + chunk(b"IDAT", zlib.compress(bytes(rows), 6)) + chunk(b"IEND", b"")


def upload(token: str, key: str, filename: str, image: bytes):
    boundary = f"----SawFlawF02{uuid.uuid4().hex}"
    body = (
        f"--{boundary}\r\nContent-Disposition: form-data; name=\"captureSource\"\r\n\r\ncamera\r\n"
        f"--{boundary}\r\nContent-Disposition: form-data; name=\"file\"; filename=\"{filename}\"\r\n"
        f"Content-Type: image/png\r\n\r\n"
    ).encode("utf-8") + image + f"\r\n--{boundary}--\r\n".encode("utf-8")
    req = urllib.request.Request(
        API_BASE + "/api/submissions", data=body,
        headers={"Authorization": f"Bearer {token}", "Idempotency-Key": key,
                 "Content-Type": f"multipart/form-data; boundary={boundary}",
                 "Content-Length": str(len(body)), "Accept": "application/json"},
        method="POST",
    )
    try:
        with urllib.request.urlopen(req, timeout=15) as response:
            return response.status, json.loads(response.read().decode("utf-8"))
    except urllib.error.HTTPError as error:
        raw = error.read()
        return error.code, json.loads(raw.decode("utf-8")) if raw else None


def load_mock_stats():
    return http_json("GET", MOCK_BASE + "/_mock/stats")[1]


def media_matches(submission_id: str) -> bool:
    row = psql(f"SELECT storage_key || '|' || sha256 FROM media_assets WHERE submission_id='{submission_id}' AND version=1 AND kind='original'")
    if not row:
        return False
    storage_key, expected_sha = row.split("|", 1)
    path = (MEDIA_ROOT / storage_key).resolve()
    return path.is_relative_to(MEDIA_ROOT) and path.is_file() and hashlib.sha256(path.read_bytes()).hexdigest() == expected_sha


def parse_time(value: str) -> datetime:
    return datetime.fromisoformat(value)


def run_regression() -> None:
    require(psql("SELECT count(*) FROM submissions") == "0", "isolated database must start empty")
    password = "Synthetic-G04-F02-2026-Aa9!"
    email = f"g04-f02-{uuid.uuid4().hex}@example.test"
    status, _ = http_json("POST", API_BASE + "/api/auth/register", {"email": email, "password": password})
    require(status == 201, "synthetic test account registration failed")
    status, login = http_json("POST", API_BASE + "/api/auth/login", {"email": email, "password": password})
    require(status == 200 and login.get("accessToken"), "synthetic test account login failed")
    token = login["accessToken"]

    timeout_png = png(801)
    queued_png = png(802)
    first_status, first = upload(token, "g04-f02-timeout-retry", "timeout.png", timeout_png)
    replay_status, replay = upload(token, "g04-f02-timeout-retry", "timeout.png", timeout_png)
    conflict_status, _ = upload(token, "g04-f02-timeout-retry", "different.png", png(803))
    second_status, second = upload(token, "g04-f02-queued-work", "queued.png", queued_png)
    require(first_status == 202 and replay_status == 200 and replay.get("replayed") is True
            and replay["submissionId"] == first["submissionId"] and replay["jobId"] == first["jobId"],
            "identical idempotency replay did not return the original durable job")
    require(conflict_status == 409, "different synthetic payload under the same idempotency key was not rejected")
    require(second_status == 202, "queued synthetic submission was not accepted")
    timeout_id = first["submissionId"]
    queued_id = second["submissionId"]
    timeout_job_id = first["jobId"].lower()  # The mock service records calls by job.
    queued_job_id = second["jobId"].lower()
    require(psql("SELECT count(*) FROM submissions") == "2" and psql("SELECT count(*) FROM jobs") == "2",
            "idempotency replay produced duplicate durable records")

    status, _ = http_json("POST", MOCK_BASE + "/_mock/configure", {
        "resetStats": True,
        "defaultDelayMs": 10,
        "holdFirst": 0,
        "scripts": {timeout_id: [{"action": "sleep_ms", "ms": 2400}, {"action": "detected"}]},
    })
    require(status == 200, "localhost mock configuration failed")

    def worker_environment(worker_id: str) -> dict[str, str]:
        env = os.environ.copy()
        env.pop("PGPASSWORD", None)
        env.update({
            "ConnectionStrings__SawFlaw": WORKER_CONN,
            "Media__RootPath": str(MEDIA_ROOT),
            "Inference__BaseUrl": MOCK_BASE,
            "Inference__InternalToken": INTERNAL_TOKEN,
            "Inference__ContractVersion": "g04-mock-v1",
            "Worker__Id": worker_id,
            "Worker__PollIntervalMs": "60",
        "Worker__LeaseDurationMs": "1500",
            "Worker__RequestTimeoutMs": "700",
            "Worker__MaxAttempts": "3",
            "Worker__RetryBaseDelayMs": "120",
            "Worker__OrphanGraceMs": "5000",
            "Worker__ReconcileIntervalMs": "30000",
        })
        return env

    competitor_log_path = LOG_DIR / "f02-timeout-serialization-lease-competitor.log"
    with WORKER_LOG.open("w", encoding="utf-8") as log, competitor_log_path.open("w", encoding="utf-8") as competitor_log:
        worker = subprocess.Popen(
            ["dotnet", str(WORKER_DLL)], stdout=log, stderr=subprocess.STDOUT,
            env=worker_environment("g04-f02-timeout-serialization"),
        )
        competitor = None
        try:
            wait_until(lambda: load_mock_stats().get("totalRequests") == 1, 10, "first mock analysis request")
            time.sleep(0.30)  # Before the configured service-side execution cap.
            mid_stats = load_mock_stats()
            timeout_state = psql(f"SELECT status || '|' || attempt FROM jobs WHERE submission_id='{timeout_id}'")
            queued_state = psql(f"SELECT status || '|' || attempt FROM jobs WHERE submission_id='{queued_id}'")
            require(mid_stats.get("totalRequests") == 1 and mid_stats.get("activeRequests") == 1,
                    "a retry or another analysis began before the service-side execution cap")
            require(timeout_state == "Processing|1" and queued_state == "Queued|0",
                    "worker did not retain the active job lease while its service-side deadline was pending")

            # A second worker must not reclaim the live lease before the bounded
            # service deadline, and the mock's server-side slot is the final gate.
            competitor = subprocess.Popen(
                ["dotnet", str(WORKER_DLL)], stdout=competitor_log, stderr=subprocess.STDOUT,
                env=worker_environment("g04-f02-lease-competitor"),
            )
            time.sleep(0.20)
            lease_state = psql(f"SELECT status || '|' || attempt || '|' || COALESCE(lease_owner,'NULL') FROM jobs WHERE submission_id='{timeout_id}'")
            lease_stats = load_mock_stats()
            require(lease_state == "Processing|1|g04-f02-timeout-serialization"
                    and lease_stats.get("totalRequests") == 1 and lease_stats.get("activeRequests") == 1,
                    "live lease was not renewed while the bounded service-side analysis remained active")

            wait_until(
                lambda: psql(f"SELECT count(*) FROM jobs WHERE submission_id IN ('{timeout_id}','{queued_id}') AND status='Succeeded'") == "2",
                30, "timeout retry and queued job completion",
            )
            wait_until(lambda: load_mock_stats().get("activeRequests") == 0, 10, "mock analysis drain")

            timeout_attempt1 = psql(
                f"SELECT processing_status || '|' || COALESCE(technical_error_code,'') FROM analysis_runs WHERE submission_id='{timeout_id}' AND attempt=1"
            )
            timeout_job = psql(f"SELECT status || '|' || attempt FROM jobs WHERE submission_id='{timeout_id}'")
            queued_job = psql(f"SELECT status || '|' || attempt FROM jobs WHERE submission_id='{queued_id}'")
            stats = load_mock_stats()
            calls = stats.get("calls", [])
            by_attempt = {(call["jobId"], int(call["attempt"])): call for call in calls}
            first_call = by_attempt.get((timeout_job_id, 1))
            second_job_call = by_attempt.get((queued_job_id, 1))
            retry_call = by_attempt.get((timeout_job_id, 2))
            require(timeout_attempt1 == "Failed|ai_timeout" and timeout_job == "Succeeded|2" and queued_job == "Succeeded|1",
                    "normal timeout/retry did not preserve existing retry outcomes")
            require(stats.get("maxConcurrentRequests") == 1 and len(calls) == 3,
                    "normal timeout/retry exceeded one concurrent mock analysis or lost an attempt")
            require(first_call and second_job_call and retry_call
                    and parse_time(first_call["finishedAt"]) <= parse_time(second_job_call["startedAt"])
                    and parse_time(second_job_call["finishedAt"]) <= parse_time(retry_call["startedAt"]),
                    "queue did not advance after the earlier analysis ended")
            require(first_call.get("terminationConfirmed") is True and first_call.get("childExitCode") is not None,
                    "service did not confirm and reap the timed-out synthetic analysis process")
            try:
                os.kill(int(first_call["childPid"]), 0)
            except ProcessLookupError:
                pass
            else:
                raise RuntimeError("timed-out synthetic analysis child remained alive after terminal acknowledgement")
            require(media_matches(timeout_id) and media_matches(queued_id),
                    "private media did not persist with its recorded SHA-256")
            require(psql("SELECT count(*) FROM notifications") == "2",
                    "retry/idempotency emitted a duplicate or missing notification")

            print("PASS F-02/F-03: service killed and reaped timed-out mock work before releasing its single slot; retry/queue progressed.")
            print("PASS AC-04: idempotency, durable submissions/jobs, private media hashes, and single notifications.")
            print("PASS queue progress: the queued job and retry ran only after the prior analysis ended.")
        finally:
            for process in (competitor, worker):
                if process is not None and process.poll() is None:
                    process.send_signal(signal.SIGTERM)
                    process.wait(timeout=15)


if __name__ == "__main__":
    local_processes, local_logs = start_local_services()
    try:
        run_regression()
    finally:
        stop_local_services(local_processes, local_logs)
