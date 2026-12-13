#!/usr/bin/env python3
"""Loopback-only synthetic G04 inference service.

Analysis work runs in one killable child process. The worker supplies its
existing per-attempt execution budget, the mock enforces that deadline, and a
cancel response is terminal only after the child has exited and been waited.
No model or external service is used.
"""

import fcntl
import json
import os
import signal
import subprocess
import sys
import threading
import time
from datetime import datetime, timezone
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

HOST = os.environ.get("MOCK_AI_HOST", "127.0.0.1")
PORT = int(os.environ.get("MOCK_AI_PORT", "5891"))
INTERNAL_TOKEN = os.environ.get("MOCK_AI_INTERNAL_TOKEN", "g04-synthetic-internal-token")
CONTRACT_VERSION = "g04-mock-v1"
MODEL_VERSION = "mock-ai-g04-v1"
POLICY_VERSION = "unapproved-g04-mock-policy"
SLOT_FILE = Path(os.environ.get("MOCK_AI_SLOT_FILE", str(Path(os.environ.get("TMPDIR", "/tmp")) / "sawflaw-g04-mock-slot.lock")))


def utc_now() -> str:
    return datetime.now(timezone.utc).isoformat()


def analysis_child(duration_ms: int, timeout_ms: int, hold: bool) -> int:
    # The child owns an inherited flock descriptor. If the mock parent exits,
    # this process keeps the service slot until its own hard deadline.
    def deadline_exit(_signum, _frame):
        os._exit(124)

    signal.signal(signal.SIGALRM, deadline_exit)
    signal.setitimer(signal.ITIMER_REAL, timeout_ms / 1000.0)
    if hold:
        sys.stdin.readline()
    elif duration_ms > 0:
        time.sleep(duration_ms / 1000.0)
    return 0


if len(sys.argv) == 5 and sys.argv[1] == "--analysis-child":
    raise SystemExit(analysis_child(int(sys.argv[2]), int(sys.argv[3]), sys.argv[4] == "1"))


class AnalysisOperation:
    def __init__(self, key: tuple[str, int], process: subprocess.Popen, slot_fd: int,
                 timeout_ms: int, hold: bool, outcome: str):
        self.key = key
        self.process = process
        self.slot_fd = slot_fd
        self.timeout_ms = timeout_ms
        self.hold = hold
        self.outcome = outcome
        self.started = time.monotonic()
        self.started_iso = utc_now()
        self.finished_iso: str | None = None
        self.terminal_state: str | None = None
        self.return_code: int | None = None
        self.termination_lock = threading.Lock()
        self.input_lock = threading.Lock()


class MockState:
    def __init__(self) -> None:
        self.lock = threading.Lock()
        self.active: AnalysisOperation | None = None
        self.operations: dict[tuple[str, int], AnalysisOperation] = {}
        self.cancelled_before_start: set[tuple[str, int]] = set()
        self.active_requests = 0
        self.max_concurrent_requests = 0
        self.total_requests = 0
        self.default_delay_ms = 0
        self.hold_first_remaining = 0
        self.hold_entered_event = threading.Event()
        self.calls: list[dict] = []

    def configure(self, cfg: dict) -> None:
        with self.lock:
            if cfg.get("resetStats"):
                if self.active_requests:
                    raise RuntimeError("cannot reset mock statistics while analysis is active")
                self.max_concurrent_requests = 0
                self.total_requests = 0
                self.calls = []
            if "defaultDelayMs" in cfg:
                self.default_delay_ms = int(cfg["defaultDelayMs"])
            if "holdFirst" in cfg:
                self.hold_first_remaining = int(cfg["holdFirst"])
                self.hold_entered_event.clear()
            if "scripts" in cfg and isinstance(cfg["scripts"], dict):
                self.scripts = {str(sub_id).lower(): list(steps) for sub_id, steps in cfg["scripts"].items()}

    def release(self) -> None:
        with self.lock:
            self.hold_first_remaining = 0
            operation = self.active
        if operation is not None and operation.hold:
            try:
                with operation.input_lock:
                    if operation.process.poll() is None and operation.process.stdin is not None:
                        operation.process.stdin.write(b"continue\n")
                        operation.process.stdin.flush()
            except (BrokenPipeError, OSError):
                pass

    def plan(self, request: dict) -> tuple[tuple[str, int], int, int, bool, str, str] | None:
        key = (str(request.get("jobId", "")).lower(), int(request.get("attempt", 0)))
        timeout_ms = int(request.get("executionTimeoutMs", 0))
        if not key[0] or key[1] < 1 or timeout_ms < 1:
            raise ValueError("jobId, attempt, and executionTimeoutMs are required")
        sub_id = str(request.get("submissionId", "")).lower()
        with self.lock:
            self.total_requests += 1
            if key in self.cancelled_before_start:
                return (key, timeout_ms, 0, False, "cancelled_before_start", sub_id)
            if key in self.operations:
                return (key, timeout_ms, 0, False, "duplicate_attempt", sub_id)
            if self.active is not None:
                return (key, timeout_ms, 0, False, "analysis_busy", sub_id)

            step = None
            steps = getattr(self, "scripts", {}).get(sub_id)
            if steps:
                step = steps[min(max(key[1] - 1, 0), len(steps) - 1)]
            action = str((step or {}).get("action", "detected"))
            if action == "http_503":
                return (key, timeout_ms, 0, False, "http_503", sub_id)

            hold = False
            if self.hold_first_remaining > 0:
                self.hold_first_remaining -= 1
                hold = True
            if action == "hold":
                hold = True
            default_outcome = action if action in ("detected", "awaiting_user", "no_detection", "low_confidence", "invalid_quality") else "detected"
            outcome = str((step or {}).get("afterOutcome", default_outcome))
            duration_ms = int((step or {}).get("ms", 0)) if action == "sleep_ms" else 0
            duration_ms += self.default_delay_ms
            if action in ("detected", "awaiting_user", "no_detection", "low_confidence", "invalid_quality"):
                outcome = action
            return (key, timeout_ms, duration_ms, hold, outcome, sub_id)

    def start(self, plan: tuple[tuple[str, int], int, int, bool, str, str]) -> AnalysisOperation | None:
        key, timeout_ms, duration_ms, hold, outcome, sub_id = plan
        with self.lock:
            if key in self.cancelled_before_start:
                return None
            if self.active is not None:
                return None

            SLOT_FILE.parent.mkdir(parents=True, exist_ok=True)
            slot_fd = os.open(SLOT_FILE, os.O_CREAT | os.O_RDWR, 0o600)
            try:
                fcntl.flock(slot_fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
            except BlockingIOError:
                os.close(slot_fd)
                return None

            owner_record = json.dumps({"jobId": key[0], "attempt": key[1]}).encode("utf-8")
            os.ftruncate(slot_fd, 0)
            os.lseek(slot_fd, 0, os.SEEK_SET)
            os.write(slot_fd, owner_record)
            os.fsync(slot_fd)

            try:
                child = subprocess.Popen(
                    [sys.executable, str(Path(__file__).resolve()), "--analysis-child",
                     str(duration_ms), str(timeout_ms), "1" if hold else "0"],
                    stdin=subprocess.PIPE if hold else subprocess.DEVNULL,
                    stdout=subprocess.DEVNULL,
                    stderr=subprocess.DEVNULL,
                    close_fds=True,
                    pass_fds=(slot_fd,),
                )
            except Exception:
                os.close(slot_fd)
                raise
            operation = AnalysisOperation(key, child, slot_fd, timeout_ms, hold, outcome)
            self.active = operation
            self.operations[key] = operation
            self.active_requests = 1
            self.max_concurrent_requests = max(self.max_concurrent_requests, self.active_requests)
            if hold:
                self.hold_entered_event.set()
            threading.Thread(target=self._watchdog, args=(operation,), daemon=True).start()
            return operation

    def _watchdog(self, operation: AnalysisOperation) -> None:
        try:
            operation.process.wait(timeout=operation.timeout_ms / 1000.0)
            expired = (time.monotonic() - operation.started >= operation.timeout_ms / 1000.0
                       or operation.process.returncode != 0)
            self.terminate(operation, "service_deadline" if expired else "completed")
        except subprocess.TimeoutExpired:
            self.terminate(operation, "service_deadline")

    def terminate(self, operation: AnalysisOperation, terminal_state: str) -> bool:
        with operation.termination_lock:
            if operation.terminal_state is None:
                if operation.process.poll() is None:
                    operation.process.kill()
                operation.return_code = operation.process.wait()
                operation.finished_iso = utc_now()
                operation.terminal_state = terminal_state
                if operation.process.stdin is not None:
                    operation.process.stdin.close()
                os.close(operation.slot_fd)
                operation.slot_fd = -1
                with self.lock:
                    if self.active is operation:
                        self.active = None
                        self.active_requests = 0
                    self.calls.append({
                        "jobId": operation.key[0],
                        "attempt": operation.key[1],
                        "activeAtStart": 1,
                        "httpStatus": 200 if terminal_state == "completed" else (504 if terminal_state == "service_deadline" else 503),
                        "outcome": operation.outcome,
                        "startedAt": operation.started_iso,
                        "finishedAt": operation.finished_iso,
                        "elapsedMs": int((time.monotonic() - operation.started) * 1000),
                        "childPid": operation.process.pid,
                        "childExitCode": operation.return_code,
                        "terminationConfirmed": operation.process.poll() is not None,
                        "terminalState": operation.terminal_state,
                    })
            return operation.process.poll() is not None

    def cancel(self, key: tuple[str, int]) -> tuple[bool, str]:
        with self.lock:
            operation = self.operations.get(key)
            if operation is None:
                slot_locked, slot_owner = self._active_slot_owner()
                if slot_locked and slot_owner == key:
                    return False, "active_after_service_restart"
                if slot_locked and slot_owner is None:
                    return False, "slot_owner_unconfirmed"
                self.cancelled_before_start.add(key)
                return True, "cancelled_before_start"
            if operation.terminal_state is not None:
                return True, operation.terminal_state
        self.terminate(operation, "cancelled")
        return True, "cancelled"

    @staticmethod
    def _active_slot_owner() -> tuple[bool, tuple[str, int] | None]:
        try:
            slot_fd = os.open(SLOT_FILE, os.O_CREAT | os.O_RDWR, 0o600)
        except OSError:
            return False, None
        locked_elsewhere = False
        acquired_here = False
        try:
            try:
                fcntl.flock(slot_fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
                acquired_here = True
            except BlockingIOError:
                locked_elsewhere = True
            os.lseek(slot_fd, 0, os.SEEK_SET)
            raw = os.read(slot_fd, 4096)
            try:
                owner = json.loads(raw.decode("utf-8")) if raw else None
                key = (str(owner["jobId"]).lower(), int(owner["attempt"])) if owner else None
            except (json.JSONDecodeError, KeyError, TypeError, ValueError):
                key = None
            if acquired_here:
                fcntl.flock(slot_fd, fcntl.LOCK_UN)
            return locked_elsewhere, key
        finally:
            os.close(slot_fd)

    def stats(self) -> dict:
        with self.lock:
            return {
                "activeRequests": self.active_requests,
                "activeProcessId": self.active.process.pid if self.active else None,
                "maxConcurrentRequests": self.max_concurrent_requests,
                "totalRequests": self.total_requests,
                "holdEntered": self.hold_entered_event.is_set(),
                "calls": list(self.calls),
            }


STATE = MockState()
STATE.scripts = {}


class MockAiHandler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def log_message(self, fmt: str, *args) -> None:
        sys.stdout.write(f"[{utc_now()}] MOCK_AI {fmt % args}\n")
        sys.stdout.flush()

    def _send_json(self, code: int, payload: dict) -> None:
        body = json.dumps(payload).encode("utf-8")
        self.send_response(code)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        try:
            self.wfile.write(body)
        except (BrokenPipeError, ConnectionResetError):
            pass

    def _read_json(self) -> dict:
        length = int(self.headers.get("Content-Length", "0"))
        raw = self.rfile.read(length) if length > 0 else b"{}"
        return json.loads(raw.decode("utf-8")) if raw else {}

    def _authorized(self) -> bool:
        return not INTERNAL_TOKEN or self.headers.get("X-Internal-Token") == INTERNAL_TOKEN

    def do_GET(self) -> None:
        if self.path == "/healthz":
            self._send_json(200, {"status": "ok", "isMock": True, "contractVersion": CONTRACT_VERSION})
        elif self.path == "/_mock/stats":
            self._send_json(200, STATE.stats())
        else:
            self._send_json(404, {"error": "not_found"})

    def do_POST(self) -> None:
        if self.path == "/_mock/configure":
            try:
                STATE.configure(self._read_json())
            except (ValueError, RuntimeError) as error:
                self._send_json(409, {"error": str(error)})
                return
            self._send_json(200, {"configured": True})
            return
        if self.path == "/_mock/release":
            STATE.release()
            self._send_json(200, {"released": True})
            return
        if self.path not in ("/internal/v1/analyze", "/internal/v1/analyze/cancel"):
            self._send_json(404, {"error": "not_found"})
            return
        if not self._authorized():
            self._send_json(403, {"error": "invalid_internal_token"})
            return

        try:
            req = self._read_json()
            if self.path == "/internal/v1/analyze/cancel":
                key = (str(req.get("jobId", "")).lower(), int(req.get("attempt", 0)))
                if not key[0] or key[1] < 1:
                    self._send_json(400, {"error": "invalid_cancel_identity"})
                    return
                confirmed, state = STATE.cancel(key)
                self._send_json(200, {"terminationConfirmed": confirmed, "state": state})
                return
            self._handle_analysis(req)
        except (json.JSONDecodeError, ValueError, TypeError) as error:
            self._send_json(400, {"error": "invalid_request", "detail": str(error)})

    def _handle_analysis(self, req: dict) -> None:
        try:
            plan = STATE.plan(req)
        except (ValueError, TypeError) as error:
            self._send_json(400, {"error": "invalid_request", "detail": str(error)})
            return
        key, timeout_ms, _duration_ms, _hold, outcome, sub_id = plan
        if outcome == "cancelled_before_start":
            self._send_json(409, {"error": "analysis_cancelled", "isMock": True})
            return
        if outcome == "duplicate_attempt":
            self._send_json(409, {"error": "duplicate_analysis_attempt", "isMock": True})
            return
        if outcome == "analysis_busy":
            self._send_json(503, {"error": "analysis_busy", "isMock": True})
            return
        if outcome == "http_503":
            self._send_json(503, {"error": "mock_transient_unavailable", "isMock": True})
            return

        operation = STATE.start(plan)
        if operation is None:
            self._send_json(503, {"error": "analysis_busy", "isMock": True})
            return

        deadline = time.monotonic() + timeout_ms / 1000.0
        while operation.process.poll() is None:
            if time.monotonic() >= deadline:
                STATE.terminate(operation, "service_deadline")
                break
            time.sleep(0.01)

        if operation.terminal_state is None:
            reached_deadline = time.monotonic() - operation.started >= timeout_ms / 1000.0
            STATE.terminate(operation, "service_deadline" if reached_deadline else "completed")
        state = operation.terminal_state
        elapsed_ms = int((time.monotonic() - operation.started) * 1000)
        if state == "cancelled":
            self._send_json(503, {"error": "analysis_cancelled", "isMock": True})
            return
        if state == "service_deadline":
            self._send_json(504, {"error": "analysis_execution_timeout", "isMock": True})
            return

        detections = []
        if operation.outcome in ("detected", "awaiting_user"):
            detections = [{
                "detectionIndex": 0,
                "confidence": 0.87,
                "x": 12.0,
                "y": 14.0,
                "width": 24.0,
                "height": 20.0,
                "isPrimary": True,
            }]
        elif operation.outcome == "low_confidence":
            detections = [{
                "detectionIndex": 0,
                "confidence": 0.21,
                "x": 10.0,
                "y": 10.0,
                "width": 16.0,
                "height": 16.0,
                "isPrimary": True,
            }]
        response = {
            "contractVersion": CONTRACT_VERSION,
            "isMock": True,
            "modelVersion": MODEL_VERSION,
            "policyVersion": POLICY_VERSION,
            "outcome": operation.outcome,
            "durationMs": elapsed_ms,
            "detections": detections,
            "errorCode": "mock_blur_or_dark" if operation.outcome == "invalid_quality" else None,
        }
        self._send_json(200, response)


def main() -> None:
    if not SLOT_FILE.is_absolute():
        raise RuntimeError("MOCK_AI_SLOT_FILE must be an absolute path in the isolated run root")
    server = ThreadingHTTPServer((HOST, PORT), MockAiHandler)
    sys.stdout.write(f"MOCK_AI_READY http://{HOST}:{PORT} slot={SLOT_FILE}\n")
    sys.stdout.flush()
    try:
        server.serve_forever()
    except KeyboardInterrupt:
        pass
    finally:
        server.server_close()


if __name__ == "__main__":
    main()
