#!/usr/bin/env python3
"""Safe localhost-only tests for the synthetic G04 mock execution contract.

Uses generated identifiers and finite sleeps only. It does not contact the API,
database, model, or any network other than its private loopback mock listener.
"""

import json
import os
import secrets
import signal
import socket
import subprocess
import sys
import threading
import time
import urllib.error
import urllib.request
import uuid
from pathlib import Path

ROOT = Path(os.environ["G04_WORKSPACE_ROOT"]).resolve()
RUN_ROOT = Path(os.environ["G04_RUN_ROOT"]).resolve()
EVIDENCE = Path(os.environ["G04_LOG_DIR"]).resolve()
MOCK_SCRIPT = Path(os.environ["G04_MOCK_AI_SCRIPT"]).resolve()
PORT = int(os.environ.get("G04_MOCK_PORT", "0"))
TOKEN = secrets.token_urlsafe(32)
SLOT_FILE = RUN_ROOT / "private-cache" / "mock-analysis-slot.lock"
MOCK_BASE = ""
LOOPBACK_OPENER = urllib.request.build_opener(urllib.request.ProxyHandler({}))
checks = 0

if not RUN_ROOT.is_relative_to(ROOT) or not RUN_ROOT.name.startswith(".g04-f02-isolated-attempt06-mock-"):
    raise RuntimeError("G04_RUN_ROOT must be a fresh isolated attempt-06 directory in SawFlaw")
if not EVIDENCE.is_relative_to((ROOT / "project_context/evidence/M01-W02-G04-P01/attempt-06").resolve()):
    raise RuntimeError("G04_LOG_DIR must be inside the attempt-06 evidence directory")
if not MOCK_SCRIPT.is_relative_to(RUN_ROOT) or not MOCK_SCRIPT.is_file():
    raise RuntimeError("mock service script must be an isolated attempt-06 copy")
if SLOT_FILE.exists():
    raise RuntimeError("mock slot file must be new for this isolated run")

EVIDENCE.mkdir(parents=True, exist_ok=True)
SLOT_FILE.parent.mkdir(parents=True, exist_ok=True)
TEST_LOG = EVIDENCE / "mock-timeout-contract.log"
SERVICE_LOG = EVIDENCE / "mock-timeout-contract-service.log"


def emit(message: str) -> None:
    global checks
    line = f"{time.strftime('%Y-%m-%dT%H:%M:%SZ', time.gmtime())} {message}"
    print(line, flush=True)
    with TEST_LOG.open("a", encoding="utf-8") as handle:
        handle.write(line + "\n")


def check(label: str, condition: bool) -> None:
    global checks
    if not condition:
        emit(f"FAIL {label}")
        raise AssertionError(label)
    checks += 1
    emit(f"PASS {label}")


def request(method: str, path: str, body: dict | None = None, timeout: float = 5.0):
    headers = {"Accept": "application/json"}
    data = None
    if body is not None:
        headers["Content-Type"] = "application/json"
        headers["X-Internal-Token"] = TOKEN
        data = json.dumps(body).encode("utf-8")
    req = urllib.request.Request(MOCK_BASE + path, data=data, headers=headers, method=method)
    try:
        with LOOPBACK_OPENER.open(req, timeout=timeout) as response:
            raw = response.read()
            return response.status, json.loads(raw.decode("utf-8")) if raw else None
    except urllib.error.HTTPError as error:
        raw = error.read()
        return error.code, json.loads(raw.decode("utf-8")) if raw else None


def wait_until(predicate, timeout: float, label: str) -> None:
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        if predicate():
            return
        time.sleep(0.02)
    raise TimeoutError(label)


def choose_port() -> int:
    if PORT:
        return PORT
    with socket.socket() as listener:
        listener.bind(("127.0.0.1", 0))
        return int(listener.getsockname()[1])


MOCK_PORT = choose_port()
if MOCK_PORT < 49152:
    raise RuntimeError("isolated mock port must be in the high ephemeral range")
MOCK_BASE = f"http://127.0.0.1:{MOCK_PORT}"


def start_service():
    env = os.environ.copy()
    env.update({
        "MOCK_AI_HOST": "127.0.0.1",
        "MOCK_AI_PORT": str(MOCK_PORT),
        "MOCK_AI_INTERNAL_TOKEN": TOKEN,
        "MOCK_AI_SLOT_FILE": str(SLOT_FILE),
        "TMPDIR": str(RUN_ROOT / "tmp"),
    })
    Path(env["TMPDIR"]).mkdir(parents=True, exist_ok=True)
    log = SERVICE_LOG.open("a", encoding="utf-8")
    process = subprocess.Popen([sys.executable, str(MOCK_SCRIPT)], stdout=log, stderr=subprocess.STDOUT, env=env)
    wait_until(lambda: process.poll() is None and health_ready(), 8.0, "isolated mock health")
    return process, log


def health_ready() -> bool:
    try:
        status, payload = request("GET", "/healthz", timeout=0.5)
        return status == 200 and payload.get("isMock") is True
    except (OSError, urllib.error.URLError, TimeoutError):
        return False


def configure(body: dict) -> None:
    status, payload = request("POST", "/_mock/configure", body)
    check("mock configured with finite synthetic plan", status == 200 and payload.get("configured") is True)


def stats() -> dict:
    return request("GET", "/_mock/stats")[1]


def analysis_request(job_id: str, submission_id: str, attempt: int, timeout_ms: int):
    body = {
        "contractVersion": "g04-mock-v1",
        "jobId": job_id,
        "submissionId": submission_id,
        "mediaAssetId": str(uuid.uuid4()),
        "mediaVersion": 1,
        "attempt": attempt,
        "executionTimeoutMs": timeout_ms,
        "storageKey": "synthetic/private.png",
        "contentType": "image/png",
        "sha256": "0" * 64,
        "byteLength": 1,
        "width": 1,
        "height": 1,
    }
    return request("POST", "/internal/v1/analyze", body, timeout=max(2.0, timeout_ms / 1000 + 1.0))


def process_is_gone(pid: int) -> bool:
    try:
        os.kill(pid, 0)
    except ProcessLookupError:
        return True
    return False


service = None
service_log = None
request_result = {}
request_error = {}

try:
    service, service_log = start_service()
    status, health = request("GET", "/healthz")
    check("service is isolated to loopback and labels every response as mock", status == 200 and health.get("isMock") is True)

    # A second request receives busy while a finite synthetic analysis occupies the slot.
    first_job, first_sub = str(uuid.uuid4()), str(uuid.uuid4())
    second_job, second_sub = str(uuid.uuid4()), str(uuid.uuid4())
    configure({"resetStats": True, "scripts": {first_sub: [{"action": "sleep_ms", "ms": 5000}]}})
    def first_call():
        try:
            request_result["first"] = analysis_request(first_job, first_sub, 1, 1800)
        except Exception as error:
            request_error["first"] = error
    thread = threading.Thread(target=first_call, daemon=True)
    thread.start()
    wait_until(lambda: stats().get("activeProcessId") is not None, 5.0, "first synthetic child started")
    child_pid = int(stats()["activeProcessId"])
    busy_status, busy = analysis_request(second_job, second_sub, 1, 1000)
    check("service-side single slot rejects a concurrent analysis as transient busy", busy_status == 503 and busy.get("error") == "analysis_busy")

    cancel_status, cancel = request("POST", "/internal/v1/analyze/cancel", {"jobId": first_job, "attempt": 1})
    thread.join(timeout=3.0)
    check("cancel acknowledgement is terminal only after the child was waited", cancel_status == 200 and cancel.get("terminationConfirmed") is True and cancel.get("state") == "cancelled" and not thread.is_alive())
    check("cancelled synthetic analysis process no longer exists", process_is_gone(child_pid))
    check("analysis slot is released after confirmed termination", stats().get("activeRequests") == 0)

    next_status, next_response = analysis_request(second_job, second_sub, 1, 1000)
    check("queued synthetic work can start after the prior process is reaped", next_status == 200 and next_response.get("isMock") is True)
    first_record = next((row for row in stats()["calls"] if row.get("jobId") == first_job.lower()), None)
    check("overlap counter remained at one and cancellation record carries exit evidence", stats().get("maxConcurrentRequests") == 1 and first_record and first_record.get("terminationConfirmed") is True and first_record.get("childExitCode") is not None)

    # The service's own finite cap kills a child even without a client cancel request.
    cap_job, cap_sub = str(uuid.uuid4()), str(uuid.uuid4())
    configure({"resetStats": True, "scripts": {cap_sub: [{"action": "sleep_ms", "ms": 2000}]}})
    cap_status, cap_response = analysis_request(cap_job, cap_sub, 1, 250)
    cap_record = next((row for row in stats()["calls"] if row.get("jobId") == cap_job.lower()), None)
    check("service-side execution cap returns timeout for a finite over-limit delay", cap_status == 504 and cap_response.get("error") == "analysis_execution_timeout")
    check("service cap confirms and reaps the child before releasing its slot", cap_record and cap_record.get("terminalState") == "service_deadline" and cap_record.get("terminationConfirmed") is True and process_is_gone(int(cap_record["childPid"])))

    # The inherited OS slot remains held if the service parent restarts while its child runs.
    restart_job, restart_sub = str(uuid.uuid4()), str(uuid.uuid4())
    configure({"resetStats": True, "scripts": {restart_sub: [{"action": "sleep_ms", "ms": 5000}]}})
    def restart_call():
        try:
            request_result["restart"] = analysis_request(restart_job, restart_sub, 1, 1500)
        except Exception as error:
            request_error["restart"] = error
    restart_thread = threading.Thread(target=restart_call, daemon=True)
    restart_thread.start()
    wait_until(lambda: stats().get("activeProcessId") is not None, 5.0, "restart synthetic child started")
    restart_child_pid = int(stats()["activeProcessId"])
    service.kill()
    service.wait(timeout=5)
    service_log.close()
    service, service_log = start_service()
    cancel_status, cancel_after_restart = request(
        "POST", "/internal/v1/analyze/cancel", {"jobId": restart_job, "attempt": 1})
    check("restarted service never confirms an orphaned active child as terminated", cancel_status == 200 and cancel_after_restart.get("terminationConfirmed") is False and cancel_after_restart.get("state") == "active_after_service_restart")
    after_restart_job = str(uuid.uuid4())
    busy_status, busy = analysis_request(after_restart_job, str(uuid.uuid4()), 1, 1000)
    check("service restart cannot overlap the inherited child slot", busy_status == 503 and busy.get("error") == "analysis_busy" and not process_is_gone(restart_child_pid))
    wait_until(lambda: process_is_gone(restart_child_pid), 3.0, "orphaned synthetic child reached its own hard cap")
    after_cap_status, after_cap = analysis_request(str(uuid.uuid4()), str(uuid.uuid4()), 1, 1000)
    check("slot becomes available after the inherited child self-terminates", after_cap_status == 200 and after_cap.get("isMock") is True)
    check("service-restart request thread was bounded", not restart_thread.is_alive())

    emit(f"MOCK_CONTRACT_RESULT {checks}/{checks} PASS; finite waits only; no PostgreSQL/API/model used")
finally:
    if service is not None and service.poll() is None:
        service.send_signal(signal.SIGTERM)
        service.wait(timeout=5)
    if service_log is not None and not service_log.closed:
        service_log.close()
