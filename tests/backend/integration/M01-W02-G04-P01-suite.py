#!/usr/bin/env python3
"""M01-W02-G04-P01 benign synthetic integration test suite (AC-01/04/05/09 + private media).

Runs strictly against localhost API, localhost mock AI, isolated PostgreSQL/PostGIS DB,
isolated private volume, and managed SawFlaw.Worker process. Uses only generated synthetic
images (PNG/JPEG/WebP) with zero personal data or EXIF.
"""

import hashlib
import json
import os
import signal
import statistics
import struct
import subprocess
import sys
import threading
import time
import urllib.error
import urllib.request
import uuid
import zlib
from datetime import datetime, timezone
from pathlib import Path

API_BASE = os.environ["G04_API_BASE_URL"]
MOCK_AI_BASE = os.environ["G04_MOCK_AI_BASE_URL"]
DATABASE = os.environ["G04_DATABASE"]
PGHOST = os.environ.get("PGHOST", "127.0.0.1")
PGPORT = os.environ["PGPORT"]
MEDIA_ROOT = Path(os.environ["G04_MEDIA_ROOT"])
WORKER_DLL = os.environ["G04_WORKER_DLL"]
WORKER_CONN = os.environ["G04_CONNECTION_STRING"]
INTERNAL_TOKEN = os.environ["G04_INTERNAL_TOKEN"]
LOG_DIR = Path(os.environ["G04_LOG_DIR"])
LOG_DIR.mkdir(parents=True, exist_ok=True)

UPLOAD_15_LOG = LOG_DIR / "upload-15.log"
RETRY_RECOVERY_LOG = LOG_DIR / "retry-recovery.log"
WORKER_TRACE_LOG = LOG_DIR / "worker-trace.log"

checks_passed = 0
upload_lines: list[str] = []
retry_lines: list[str] = []


def log_upload(msg: str) -> None:
    line = f"[{datetime.now(timezone.utc).isoformat()}] {msg}"
    upload_lines.append(line)
    print(line, flush=True)


def log_retry(msg: str) -> None:
    line = f"[{datetime.now(timezone.utc).isoformat()}] {msg}"
    retry_lines.append(line)
    print(line, flush=True)


def check(label: str, condition: bool, sink: str = "upload") -> None:
    global checks_passed
    if not condition:
        raise AssertionError(f"CHECK FAILED: {label}")
    checks_passed += 1
    msg = f"PASS {label}"
    if sink == "retry":
        log_retry(msg)
    else:
        log_upload(msg)


def psql(sql: str) -> str:
    env = os.environ.copy()
    env["PGHOST"] = PGHOST
    env["PGPORT"] = PGPORT
    result = subprocess.run(
        ["psql", "-X", "-h", PGHOST, "-p", PGPORT, "-d", DATABASE, "-v", "ON_ERROR_STOP=1", "-Atqc", sql],
        check=True,
        capture_output=True,
        text=True,
        env=env,
    )
    return result.stdout.strip()


def http_json(method: str, url: str, body=None, token: str | None = None, headers: dict | None = None, timeout: float = 15.0):
    req_headers = {"Accept": "application/json"}
    if headers:
        req_headers.update(headers)
    data = None
    if body is not None:
        req_headers["Content-Type"] = "application/json"
        data = json.dumps(body).encode("utf-8")
    if token:
        req_headers["Authorization"] = f"Bearer {token}"
    req = urllib.request.Request(url, data=data, headers=req_headers, method=method)
    try:
        with urllib.request.urlopen(req, timeout=timeout) as resp:
            raw = resp.read()
            payload = json.loads(raw.decode("utf-8")) if raw else None
            return resp.status, payload, dict(resp.headers.items())
    except urllib.error.HTTPError as err:
        raw = err.read()
        try:
            payload = json.loads(raw.decode("utf-8")) if raw else None
        except json.JSONDecodeError:
            payload = raw.decode("utf-8", errors="replace")
        return err.code, payload, dict(err.headers.items())


def http_raw(method: str, url: str, token: str | None = None, timeout: float = 15.0):
    req_headers = {}
    if token:
        req_headers["Authorization"] = f"Bearer {token}"
    req = urllib.request.Request(url, headers=req_headers, method=method)
    try:
        with urllib.request.urlopen(req, timeout=timeout) as resp:
            return resp.status, resp.read(), dict(resp.headers.items())
    except urllib.error.HTTPError as err:
        return err.code, err.read(), dict(err.headers.items())


def upload_multipart(
    token: str | None,
    idempotency_key: str | None,
    filename: str,
    content_type: str,
    file_bytes: bytes,
    fields: dict[str, str] | None = None,
    timeout: float = 15.0,
):
    boundary = f"----SawFlawBoundary{uuid.uuid4().hex}"
    parts: list[bytes] = []
    if fields:
        for k, v in fields.items():
            parts.append(
                f"--{boundary}\r\nContent-Disposition: form-data; name=\"{k}\"\r\n\r\n{v}\r\n".encode("utf-8")
            )
    parts.append(
        (
            f"--{boundary}\r\n"
            f"Content-Disposition: form-data; name=\"file\"; filename=\"{filename}\"\r\n"
            f"Content-Type: {content_type}\r\n\r\n"
        ).encode("utf-8")
        + file_bytes
        + b"\r\n"
    )
    parts.append(f"--{boundary}--\r\n".encode("utf-8"))
    body = b"".join(parts)

    headers = {
        "Content-Type": f"multipart/form-data; boundary={boundary}",
        "Content-Length": str(len(body)),
        "Accept": "application/json",
    }
    if token:
        headers["Authorization"] = f"Bearer {token}"
    if idempotency_key is not None:
        headers["Idempotency-Key"] = idempotency_key

    req = urllib.request.Request(API_BASE + "/api/submissions", data=body, headers=headers, method="POST")
    t0 = time.monotonic()
    try:
        with urllib.request.urlopen(req, timeout=timeout) as resp:
            raw = resp.read()
            elapsed_ms = (time.monotonic() - t0) * 1000.0
            return resp.status, json.loads(raw.decode("utf-8")) if raw else None, elapsed_ms
    except urllib.error.HTTPError as err:
        raw = err.read()
        elapsed_ms = (time.monotonic() - t0) * 1000.0
        try:
            payload = json.loads(raw.decode("utf-8")) if raw else None
        except json.JSONDecodeError:
            payload = raw.decode("utf-8", errors="replace")
        return err.code, payload, elapsed_ms


def make_synthetic_png(width: int, height: int, seed: int) -> bytes:
    """Create a valid, minimal synthetic RGB PNG with zero EXIF."""
    def chunk(tag: bytes, data: bytes) -> bytes:
        crc = zlib.crc32(tag + data) & 0xFFFFFFFF
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", crc)

    ihdr = struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0)
    raw_rows = bytearray()
    for y in range(height):
        raw_rows.append(0)
        r = (seed * 37 + y) % 256
        g = (seed * 53 + y * 3) % 256
        b = (seed * 71 + y * 5) % 256
        raw_rows.extend(bytes([r, g, b]) * width)
    idat = zlib.compress(bytes(raw_rows), level=6)
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", ihdr) + chunk(b"IDAT", idat) + chunk(b"IEND", b"")


def make_synthetic_jpeg(width: int, height: int, seed: int) -> bytes:
    """Create a structurally valid synthetic baseline JPEG (SOI + APP0 + SOF0 + COM + EOI)."""
    app0 = b"\xff\xe0" + struct.pack(">H", 16) + b"JFIF\x00\x01\x01\x00\x00\x01\x00\x01\x00\x00"
    # SOF0: precision=8, height, width, 3 components (Y, Cb, Cr)
    sof0_payload = struct.pack(">BHHB", 8, height, width, 3) + b"\x01\x11\x00\x02\x11\x00\x03\x11\x00"
    sof0 = b"\xff\xc0" + struct.pack(">H", len(sof0_payload) + 2) + sof0_payload
    com_data = f"sawflaw-synthetic-jpeg-{seed}".encode("ascii")
    com = b"\xff\xfe" + struct.pack(">H", len(com_data) + 2) + com_data
    return b"\xff\xd8" + app0 + sof0 + com + b"\xff\xd9"


def make_synthetic_webp_vp8l(width: int, height: int, seed: int) -> bytes:
    """Create a valid synthetic WebP VP8L header image."""
    bits = ((width - 1) & 0x3FFF) | (((height - 1) & 0x3FFF) << 14)
    vp8l_payload = b"\x2f" + struct.pack("<I", bits) + bytes([seed % 256, (seed * 7) % 256, 0x00, 0x00])
    if len(vp8l_payload) % 2 == 1:
        vp8l_payload += b"\x00"
    vp8l_chunk = b"VP8L" + struct.pack("<I", len(vp8l_payload)) + vp8l_payload
    riff_size = 4 + len(vp8l_chunk)
    return b"RIFF" + struct.pack("<I", riff_size) + b"WEBP" + vp8l_chunk


class WorkerRunner:
    def __init__(self, trace_file_path: Path) -> None:
        self.trace_file_path = trace_file_path
        self.trace_handle = open(trace_file_path, "a", encoding="utf-8")
        self.proc: subprocess.Popen | None = None

    def start(self, worker_id: str, lease_ms: int = 2500, timeout_ms: int = 1200, max_attempts: int = 3, retry_base_ms: int = 150, orphan_grace_ms: int = 5000) -> None:
        env = os.environ.copy()
        env["ConnectionStrings__SawFlaw"] = WORKER_CONN
        env["Media__RootPath"] = str(MEDIA_ROOT)
        env["Inference__BaseUrl"] = MOCK_AI_BASE
        env["Inference__InternalToken"] = INTERNAL_TOKEN
        env["Worker__Id"] = worker_id
        env["Worker__PollIntervalMs"] = "80"
        env["Worker__LeaseDurationMs"] = str(lease_ms)
        env["Worker__RequestTimeoutMs"] = str(timeout_ms)
        env["Worker__MaxAttempts"] = str(max_attempts)
        env["Worker__RetryBaseDelayMs"] = str(retry_base_ms)
        env["Worker__OrphanGraceMs"] = str(orphan_grace_ms)
        env["Worker__ReconcileIntervalMs"] = "30000"
        self.trace_handle.write(f"\n=== WORKER_START {worker_id} leaseMs={lease_ms} timeoutMs={timeout_ms} maxAttempts={max_attempts} ===\n")
        self.trace_handle.flush()
        self.proc = subprocess.Popen(
            ["dotnet", WORKER_DLL],
            stdout=self.trace_handle,
            stderr=subprocess.STDOUT,
            env=env,
        )

    def stop_graceful(self) -> int:
        if self.proc is None:
            return 0
        self.proc.send_signal(signal.SIGTERM)
        rc = self.proc.wait(timeout=15)
        self.trace_handle.write(f"=== WORKER_STOP_GRACEFUL exit={rc} ===\n")
        self.trace_handle.flush()
        self.proc = None
        return rc

    def kill_abrupt(self) -> int:
        if self.proc is None:
            return 0
        self.proc.kill()
        rc = self.proc.wait(timeout=10)
        self.trace_handle.write(f"=== WORKER_KILLED_SIMULATED_CRASH exit={rc} ===\n")
        self.trace_handle.flush()
        self.proc = None
        return rc

    def close(self) -> None:
        if self.proc is not None:
            self.stop_graceful()
        self.trace_handle.close()


def wait_until(predicate, timeout_sec: float, interval_sec: float = 0.1, desc: str = "condition") -> None:
    deadline = time.monotonic() + timeout_sec
    while time.monotonic() < deadline:
        if predicate():
            return
        time.sleep(interval_sec)
    raise TimeoutError(f"Timed out waiting for: {desc}")


def main() -> None:
    worker = WorkerRunner(WORKER_TRACE_LOG)
    try:
        # --- Accounts ---
        password = "Synthetic-G04-Password-2026!"
        owner_email = "g04-owner@example.test"
        other_email = "g04-other@example.test"
        admin_email = "g04-admin@example.test"

        for email in (owner_email, other_email, admin_email):
            st, _, _ = http_json("POST", API_BASE + "/api/auth/register", {"email": email, "password": password})
            check(f"register {email}", st == 201)

        psql(f"INSERT INTO user_roles(user_id, role_name) SELECT id, 'admin' FROM users WHERE email_normalized = '{admin_email.upper()}' ON CONFLICT DO NOTHING;")

        def login(email: str) -> str:
            st, payload, _ = http_json("POST", API_BASE + "/api/auth/login", {"email": email, "password": password})
            check(f"login {email}", st == 200 and payload and payload.get("tokenType") == "Bearer")
            return payload["accessToken"]

        owner_token = login(owner_email)
        other_token = login(other_email)
        admin_token = login(admin_email)

        # --- OpenAPI verification for G04 routes ---
        st, openapi, _ = http_json("GET", API_BASE + "/openapi/v1.json")
        check("OpenAPI includes POST /api/submissions with Bearer", st == 200 and bool(openapi["paths"]["/api/submissions"]["post"].get("security")))
        check("OpenAPI includes GET /api/submissions/me with Bearer", bool(openapi["paths"]["/api/submissions/me"]["get"].get("security")))
        check("OpenAPI includes private media route with Bearer", bool(openapi["paths"]["/api/submissions/{submissionId}/media/{version}"]["get"].get("security")))
        check("OpenAPI keeps public map anonymous", not openapi["paths"]["/api/reports/map"]["get"].get("security"))

        # --- Phase 1: Validation & Private Media Access ---
        valid_png = make_synthetic_png(64, 64, 1)
        valid_jpeg = make_synthetic_jpeg(96, 64, 2)
        valid_webp = make_synthetic_webp_vp8l(80, 64, 3)

        st, _, _ = upload_multipart(None, "g04-unauth", "a.png", "image/png", valid_png)
        check("guest upload rejected with 401", st == 401)

        st, body, _ = upload_multipart(owner_token, None, "a.png", "image/png", valid_png)
        check("missing Idempotency-Key rejected with 400", st == 400 and body.get("errorCode") == "missing_idempotency_key")

        st, body, _ = upload_multipart(owner_token, "g04-bad-mime", "a.bin", "application/octet-stream", valid_png)
        check("unsupported MIME rejected with 400", st == 400 and body.get("errorCode") == "unsupported_mime")

        st, body, _ = upload_multipart(owner_token, "g04-mime-mismatch", "a.jpg", "image/jpeg", valid_png)
        check("PNG bytes declared as JPEG rejected with 400", st == 400 and body.get("errorCode") == "mime_signature_mismatch")

        st, body, _ = upload_multipart(owner_token, "g04-bad-sig", "a.png", "image/png", b"not-an-image-bytes")
        check("non-image signature rejected with 400", st == 400 and body.get("errorCode") == "invalid_signature")

        tiny_png = make_synthetic_png(16, 16, 99)
        st, body, _ = upload_multipart(owner_token, "g04-small-dim", "tiny.png", "image/png", tiny_png)
        check("undersized image rejected with 400", st == 400 and body.get("errorCode") == "dimensions_too_small")

        oversized = b"\x89PNG\r\n\x1a\n" + (b"\x00" * 600_000)
        st, body, _ = upload_multipart(owner_token, "g04-oversize", "big.png", "image/png", oversized)
        check("oversized upload rejected with 400", st == 400 and body.get("errorCode") == "file_too_large")

        # Validate PNG, JPEG, WebP uploads and private media permissions (before starting worker).
        st, png_resp, _ = upload_multipart(
            owner_token, "g04-fmt-png", "pothole-1.png", "image/png", valid_png,
            {"captureSource": "camera", "latitude": "41.015", "longitude": "28.979", "accuracyMeters": "4.5"},
        )
        check("valid synthetic PNG accepted (202)", st == 202 and png_resp.get("processingStatus") == "Queued")
        st, jpg_resp, _ = upload_multipart(owner_token, "g04-fmt-jpg", "pothole-2.jpg", "image/jpeg", valid_jpeg, {"captureSource": "gallery"})
        check("valid synthetic JPEG accepted (202)", st == 202 and jpg_resp.get("processingStatus") == "Queued")
        st, webp_resp, _ = upload_multipart(owner_token, "g04-fmt-webp", "pothole-3.webp", "image/webp", valid_webp, {"captureSource": "camera"})
        check("valid synthetic WebP accepted (202)", st == 202 and webp_resp.get("processingStatus") == "Queued")

        sample_sub_id = png_resp["submissionId"]
        expected_sha = hashlib.sha256(valid_png).hexdigest()
        media_url = f"{API_BASE}/api/submissions/{sample_sub_id}/media/1"

        st, _, _ = http_raw("GET", media_url, token=None)
        check("private media denied to guest (401)", st == 401)
        st, _, _ = http_raw("GET", media_url, token=other_token)
        check("private media hidden from other user (404)", st == 404)
        st, owner_bytes, hdrs = http_raw("GET", media_url, token=owner_token)
        hdrs_lower = {k.lower(): v for k, v in hdrs.items()}
        check(
            "private media readable by owner with exact SHA-256 and no-store headers",
            st == 200
            and hashlib.sha256(owner_bytes).hexdigest() == expected_sha
            and "no-store" in hdrs_lower.get("cache-control", "")
            and hdrs_lower.get("x-content-type-options") == "nosniff",
        )
        st, admin_bytes, _ = http_raw("GET", media_url, token=admin_token)
        check("private media readable by admin with exact SHA-256", st == 200 and hashlib.sha256(admin_bytes).hexdigest() == expected_sha)

        st, my_subs, _ = http_json("GET", API_BASE + "/api/submissions/me", token=owner_token)
        check("GET /api/submissions/me lists owner submissions", st == 200 and len(my_subs) == 3)

        st, pub_map, _ = http_json("GET", API_BASE + "/api/reports/map")
        check("public map exposes zero raw media or private submissions", st == 200 and pub_map == [])

        # Drain those 3 format-check jobs cleanly before AC-01 barrier test.
        http_json("POST", MOCK_AI_BASE + "/_mock/configure", {"resetStats": True, "defaultDelayMs": 10, "holdFirst": 0})
        worker.start("worker-g04-main", lease_ms=3000, timeout_ms=1200, max_attempts=3, retry_base_ms=150, orphan_grace_ms=5000)
        wait_until(lambda: psql("SELECT count(*) FROM jobs WHERE status <> 'Succeeded'") == "0", 20.0, desc="drain 3 format-check jobs")
        worker.stop_graceful()

        # --- Phase 2: AC-01 — 15 Barrier-Synchronized Concurrent Uploads & Max 1 Analysis ---
        log_upload("=== AC-01: 15 BARRIER CONCURRENT UPLOADS + CONTROLLED AI HOLD ===")
        http_json("POST", MOCK_AI_BASE + "/_mock/configure", {"resetStats": True, "defaultDelayMs": 60, "holdFirst": 1})
        worker.start("worker-g04-ac01", lease_ms=4000, timeout_ms=3000, max_attempts=3, retry_base_ms=150, orphan_grace_ms=5000)

        barrier = threading.Barrier(15)
        results: list[dict] = [None] * 15  # type: ignore

        def run_upload(idx: int) -> None:
            if idx % 3 == 0:
                payload = make_synthetic_png(64, 64, 100 + idx)
                mime, fn = "image/png", f"ac01-{idx}.png"
            elif idx % 3 == 1:
                payload = make_synthetic_jpeg(80, 64, 100 + idx)
                mime, fn = "image/jpeg", f"ac01-{idx}.jpg"
            else:
                payload = make_synthetic_webp_vp8l(72, 64, 100 + idx)
                mime, fn = "image/webp", f"ac01-{idx}.webp"
            barrier.wait()
            st_code, resp_json, elapsed_ms = upload_multipart(
                owner_token,
                f"g04-ac01-upload-{idx:02d}",
                fn,
                mime,
                payload,
                {"captureSource": "camera", "latitude": f"{41.0 + idx * 0.001:.6f}", "longitude": f"{29.0 + idx * 0.001:.6f}", "accuracyMeters": "5.0"},
            )
            results[idx] = {
                "idx": idx,
                "status": st_code,
                "elapsedMs": round(elapsed_ms, 2),
                "sha256": hashlib.sha256(payload).hexdigest(),
                "body": resp_json,
            }

        threads = [threading.Thread(target=run_upload, args=(i,)) for i in range(15)]
        for t in threads:
            t.start()
        for t in threads:
            t.join(timeout=20.0)

        ac01_sub_ids = [r["body"]["submissionId"] for r in results if r and r["status"] == 202 and r["body"]]
        latencies = sorted(r["elapsedMs"] for r in results if r)
        p50 = round(statistics.median(latencies), 2)
        p95 = latencies[max(0, int(len(latencies) * 0.95) - 1)]
        log_upload(f"AC-01 15-upload acceptance latencies (ms, local synthetic observation only, not an SLA): min={latencies[0]} p50={p50} p95={p95} max={latencies[-1]}")
        check("AC-01 all 15 barrier uploads accepted with 202 before AI release", len(ac01_sub_ids) == 15)

        # Wait until worker grabs job #1 and blocks inside mock AI hold.
        wait_until(lambda: http_json("GET", MOCK_AI_BASE + "/_mock/stats")[1]["holdEntered"], 10.0, desc="mock AI hold entered")
        _, hold_stats, _ = http_json("GET", MOCK_AI_BASE + "/_mock/stats")
        processing_now = int(psql("SELECT count(*) FROM jobs WHERE status = 'Processing'"))
        queued_now = int(psql("SELECT count(*) FROM jobs WHERE status = 'Queued'"))
        log_upload(f"AC-01 while AI held: mock_active={hold_stats['activeRequests']} db_processing={processing_now} db_queued={queued_now}")
        check("AC-01 upload acceptance returned without waiting for blocked AI", len(ac01_sub_ids) == 15 and hold_stats["activeRequests"] == 1)
        check("AC-01 strictly 1 active analysis while 14 remain queued", processing_now == 1 and queued_now == 14)

        # Release mock AI and wait for all 15 to finish.
        http_json("POST", MOCK_AI_BASE + "/_mock/release", {})
        id_list_sql = ",".join(f"'{sid}'" for sid in ac01_sub_ids)
        wait_until(lambda: psql(f"SELECT count(*) FROM jobs WHERE submission_id IN ({id_list_sql}) AND status = 'Succeeded'") == "15", 30.0, desc="15 AC-01 jobs succeeded")

        _, ac01_stats, _ = http_json("GET", MOCK_AI_BASE + "/_mock/stats")
        log_upload(f"AC-01 post-drain mock AI stats: total={ac01_stats['totalRequests']} maxConcurrent={ac01_stats['maxConcurrentRequests']}")
        check("AC-01 max concurrent analyses across all 15 jobs is strictly 1", ac01_stats["maxConcurrentRequests"] == 1 and ac01_stats["totalRequests"] == 15)

        ac01_runs = int(psql(f"SELECT count(*) FROM analysis_runs WHERE submission_id IN ({id_list_sql}) AND processing_status = 'Succeeded'"))
        ac01_notifs = int(psql(f"SELECT count(*) FROM notifications n JOIN outbox_events o ON o.id = n.source_event_id WHERE o.aggregate_id IN ({id_list_sql}) AND n.kind = 'analysis-result'"))
        ac01_accepted_outbox = int(psql(f"SELECT count(*) FROM outbox_events WHERE aggregate_id IN ({id_list_sql}) AND event_type = 'submission-accepted'"))
        check("AC-01 15 analysis runs, 15 accepted outbox events, 15 analysis-result notifications", ac01_runs == 15 and ac01_accepted_outbox == 15 and ac01_notifs == 15)

        # Verify all 15 durable files exist on private volume with exact SHA-256.
        durable_ok = 0
        for r in results:
            sid = r["body"]["submissionId"]
            skey = psql(f"SELECT storage_key FROM media_assets WHERE submission_id = '{sid}' AND version = 1 AND kind = 'original'")
            fpath = MEDIA_ROOT / skey
            if fpath.is_file() and hashlib.sha256(fpath.read_bytes()).hexdigest() == r["sha256"]:
                durable_ok += 1
        check("AC-01 all 15 private media files exist on volume with matching SHA-256", durable_ok == 15)

        # --- Phase 3: AC-05 — AwaitingUser Does Not Hold Worker ---
        log_upload("=== AC-05: AWAITING_USER DOES NOT BLOCK 14 OTHER JOBS ===")
        worker.stop_graceful()
        http_json("POST", MOCK_AI_BASE + "/_mock/configure", {"resetStats": True, "defaultDelayMs": 20, "holdFirst": 0})

        st, await_resp, _ = upload_multipart(owner_token, "g04-ac05-await", "await.png", "image/png", make_synthetic_png(64, 64, 300))
        check("AC-05 awaiting submission accepted (202)", st == 202)
        await_sub_id = await_resp["submissionId"]

        other_ac05_ids: list[str] = []
        for i in range(14):
            st, resp, _ = upload_multipart(owner_token, f"g04-ac05-other-{i:02d}", f"other-{i}.png", "image/png", make_synthetic_png(64, 64, 310 + i))
            check(f"AC-05 other submission #{i} accepted (202)", st == 202)
            other_ac05_ids.append(resp["submissionId"])

        http_json("POST", MOCK_AI_BASE + "/_mock/configure", {"scripts": {await_sub_id: [{"action": "awaiting_user"}]}})
        worker.start("worker-g04-ac05", lease_ms=4000, timeout_ms=2000, max_attempts=3, retry_base_ms=150, orphan_grace_ms=5000)

        all_ac05_sql = ",".join(f"'{sid}'" for sid in [await_sub_id] + other_ac05_ids)
        wait_until(lambda: psql(f"SELECT count(*) FROM jobs WHERE submission_id IN ({all_ac05_sql}) AND status = 'Succeeded'") == "15", 30.0, desc="AC-05 15 jobs processed")

        await_state = psql(f"SELECT processing_status || '|' || publication_status || '|' || match_status FROM submissions WHERE id = '{await_sub_id}'")
        await_job = psql(f"SELECT status || '|' || COALESCE(lease_owner, 'NULL') FROM jobs WHERE submission_id = '{await_sub_id}'")
        await_notif = int(psql(f"SELECT count(*) FROM notifications n JOIN outbox_events o ON o.id = n.source_event_id WHERE o.aggregate_id = '{await_sub_id}' AND n.kind = 'match-request'"))
        other_ac05_sql = ",".join(f"'{sid}'" for sid in other_ac05_ids)
        other_done = int(psql(f"SELECT count(*) FROM submissions WHERE id IN ({other_ac05_sql}) AND processing_status = 'Succeeded' AND match_status = 'NoCandidate'"))
        _, ac05_stats, _ = http_json("GET", MOCK_AI_BASE + "/_mock/stats")
        log_upload(f"AC-05 state: awaiting={await_state} job={await_job} otherDone={other_done}/14 maxConcurrent={ac05_stats['maxConcurrentRequests']}")
        check("AC-05 awaiting submission stays AwaitingUser + Pending (no auto-publish/merge) with lease released", await_state == "Succeeded|Pending|AwaitingUser" and await_job == "Succeeded|NULL" and await_notif == 1)
        check("AC-05 all 14 other submissions progressed while awaiting submission waited", other_done == 14 and ac05_stats["maxConcurrentRequests"] == 1)

        worker.stop_graceful()

        # --- Phase 4: AC-04 & AC-09 — Idempotency, Retry, Timeout, Review, Orphan Reconciliation & Worker Crash-Recovery ---
        log_retry("=== AC-04 & AC-09: IDEMPOTENCY, RETRY, TIMEOUT, REVIEW, CRASH RECOVERY ===")
        idem_png = make_synthetic_png(64, 64, 500)
        idem_fields = {"captureSource": "camera", "latitude": "41.02", "longitude": "28.99", "accuracyMeters": "3.5"}
        st1, r1, _ = upload_multipart(owner_token, "g04-idem-key-1", "idem.png", "image/png", idem_png, idem_fields)
        st2, r2, _ = upload_multipart(owner_token, "g04-idem-key-1", "idem.png", "image/png", idem_png, idem_fields)
        check("AC-04 identical idempotent replay returns 200 with same submissionId and jobId", st1 == 202 and st2 == 200 and r2["replayed"] is True and r1["submissionId"] == r2["submissionId"] and r1["jobId"] == r2["jobId"], sink="retry")

        diff_png = make_synthetic_png(64, 64, 501)
        st3, r3, _ = upload_multipart(owner_token, "g04-idem-key-1", "idem-diff.png", "image/png", diff_png, idem_fields)
        check("AC-04 same Idempotency-Key with different image returns 409 Conflict", st3 == 409 and r3.get("errorCode") == "idempotency_conflict", sink="retry")

        idem_sub_id = r1["submissionId"]
        idem_sub_count = int(psql(f"SELECT count(*) FROM submissions WHERE id = '{idem_sub_id}'"))
        idem_job_count = int(psql(f"SELECT count(*) FROM jobs WHERE submission_id = '{idem_sub_id}'"))
        check("AC-04 exactly 1 submission and 1 job exist for replayed key", idem_sub_count == 1 and idem_job_count == 1, sink="retry")

        # Create AC-09 test submissions:
        def create_sub(key: str, seed: int) -> str:
            st_c, resp_c, _ = upload_multipart(owner_token, key, f"{key}.png", "image/png", make_synthetic_png(64, 64, seed))
            check(f"enqueue {key}", st_c == 202, sink="retry")
            return resp_c["submissionId"]

        sub_retry_503 = create_sub("g04-ac09-retry-503", 601)
        sub_retry_timeout = create_sub("g04-ac09-retry-timeout", 602)
        sub_exhaust = create_sub("g04-ac09-exhaust-503", 603)
        sub_nodet = create_sub("g04-ac09-no-detection", 604)
        sub_lowconf = create_sub("g04-ac09-low-confidence", 605)
        sub_badqual = create_sub("g04-ac09-invalid-quality", 606)

        http_json("POST", MOCK_AI_BASE + "/_mock/configure", {
            "resetStats": True,
            "defaultDelayMs": 10,
            "holdFirst": 0,
            "scripts": {
                sub_retry_503: [{"action": "http_503"}, {"action": "detected"}],
                sub_retry_timeout: [{"action": "sleep_ms", "ms": 2200}, {"action": "detected"}],
                sub_exhaust: [{"action": "http_503"}, {"action": "http_503"}, {"action": "http_503"}],
                sub_nodet: [{"action": "no_detection"}],
                sub_lowconf: [{"action": "low_confidence"}],
                sub_badqual: [{"action": "invalid_quality"}],
            },
        })

        # Plant synthetic disk orphans before starting worker to verify crash-recovery reconciliation.
        staging_orphan = MEDIA_ROOT / "staging" / "synthetic-crashed-upload.tmp"
        private_orphan = MEDIA_ROOT / "private" / "submissions" / "0000000000000000000000000000dead" / "v1" / "orphan.png"
        staging_orphan.parent.mkdir(parents=True, exist_ok=True)
        private_orphan.parent.mkdir(parents=True, exist_ok=True)
        staging_orphan.write_bytes(b"orphan-staging-bytes")
        private_orphan.write_bytes(b"orphan-private-bytes")
        old_ts = time.time() - 120
        os.utime(staging_orphan, (old_ts, old_ts))
        os.utime(private_orphan, (old_ts, old_ts))

        worker.start("worker-g04-ac09", lease_ms=3500, timeout_ms=700, max_attempts=3, retry_base_ms=120, orphan_grace_ms=1000)

        ac09_all = [idem_sub_id, sub_retry_503, sub_retry_timeout, sub_exhaust, sub_nodet, sub_lowconf, sub_badqual]
        ac09_sql = ",".join(f"'{sid}'" for sid in ac09_all)
        wait_until(lambda: psql(f"SELECT count(*) FROM jobs WHERE submission_id IN ({ac09_sql}) AND status IN ('Succeeded','Failed')") == str(len(ac09_all)), 35.0, desc="AC-09 jobs settled")

        check("AC-04 staging orphan cleaned on worker startup reconciliation", not staging_orphan.exists(), sink="retry")
        check("AC-04 uncommitted private orphan cleaned on worker startup reconciliation", not private_orphan.exists(), sink="retry")

        # Check transient 503 retry
        s503 = psql(f"SELECT status || '|' || attempt FROM jobs WHERE submission_id = '{sub_retry_503}'")
        r503_err = psql(f"SELECT technical_error_code FROM analysis_runs WHERE submission_id = '{sub_retry_503}' AND attempt = 1")
        n503 = int(psql(f"SELECT count(*) FROM notifications n JOIN outbox_events o ON o.id = n.source_event_id WHERE o.aggregate_id = '{sub_retry_503}'"))
        check("AC-09 transient 503 retried and succeeded on attempt 2 with 1 notification", s503 == "Succeeded|2" and r503_err == "ai_http_503" and n503 == 1, sink="retry")

        # Check timeout retry
        stmo = psql(f"SELECT status || '|' || attempt FROM jobs WHERE submission_id = '{sub_retry_timeout}'")
        rtmo_err = psql(f"SELECT technical_error_code FROM analysis_runs WHERE submission_id = '{sub_retry_timeout}' AND attempt = 1")
        ntmo = int(psql(f"SELECT count(*) FROM notifications n JOIN outbox_events o ON o.id = n.source_event_id WHERE o.aggregate_id = '{sub_retry_timeout}'"))
        check("AC-09 AI timeout retried and succeeded on attempt 2 with 1 notification", stmo == "Succeeded|2" and rtmo_err == "ai_timeout" and ntmo == 1, sink="retry")
        _, timeout_stats, _ = http_json("GET", MOCK_AI_BASE + "/_mock/stats")
        check("AC-09 timeout/retry never overlaps mock analyses", timeout_stats["maxConcurrentRequests"] == 1, sink="retry")

        # Check retry exhaustion -> Failed + Review (NO auto-reject, photo preserved)
        sexh_job = psql(f"SELECT status || '|' || attempt || '|' || COALESCE(last_error_code,'') FROM jobs WHERE submission_id = '{sub_exhaust}'")
        sexh_sub = psql(f"SELECT processing_status || '|' || publication_status || '|' || match_status FROM submissions WHERE id = '{sub_exhaust}'")
        st_photo, _, _ = http_raw("GET", f"{API_BASE}/api/submissions/{sub_exhaust}/media/1", token=owner_token)
        check("AC-09 retry exhaustion routes to Review (not Rejected) and preserves private media", sexh_job == "Failed|3|ai_http_503" and sexh_sub == "Failed|Review|ManualReview" and st_photo == 200, sink="retry")

        # Check no_detection, low_confidence, invalid_quality -> Review (NO auto-reject, photo preserved)
        for label, sid in (("no_detection", sub_nodet), ("low_confidence", sub_lowconf), ("invalid_quality", sub_badqual)):
            sub_st = psql(f"SELECT processing_status || '|' || publication_status || '|' || match_status FROM submissions WHERE id = '{sid}'")
            st_p, _, _ = http_raw("GET", f"{API_BASE}/api/submissions/{sid}/media/1", token=owner_token)
            check(f"AC-09 {label} routes to Review (never auto-Rejected) and preserves photo", sub_st == "Succeeded|Review|ManualReview" and st_p == 200, sink="retry")

        worker.stop_graceful()

        # --- Phase 5: Real Worker Process Crash (SIGKILL mid-lease) -> Lease Expiry -> Restart -> Reclaim ---
        log_retry("=== AC-04: REAL WORKER CRASH (SIGKILL) -> LEASE EXPIRY -> RESTART -> RECLAIM ===")
        crash_sub_id = create_sub("g04-ac04-worker-crash", 700)
        http_json("POST", MOCK_AI_BASE + "/_mock/configure", {
            "resetStats": True,
            "defaultDelayMs": 20,
            "holdFirst": 1,
            "scripts": {
                crash_sub_id: [{"action": "hold"}, {"action": "detected"}],
            },
        })
        worker.start("worker-g04-crash-1", lease_ms=1500, timeout_ms=1000, max_attempts=3, retry_base_ms=100, orphan_grace_ms=1000)

        wait_until(lambda: http_json("GET", MOCK_AI_BASE + "/_mock/stats")[1]["holdEntered"], 10.0, desc="crash job held in worker #1")
        pre_crash_job = psql(f"SELECT status || '|' || attempt || '|' || lease_owner FROM jobs WHERE submission_id = '{crash_sub_id}'")
        log_retry(f"Pre-crash DB job state: {pre_crash_job}")
        check("AC-04 job actively leased by worker #1 before simulated crash", pre_crash_job == "Processing|1|worker-g04-crash-1", sink="retry")

        # Abruptly kill worker #1 mid-analysis!
        worker.kill_abrupt()
        http_json("POST", MOCK_AI_BASE + "/_mock/release", {})

        # Wait for the 1.5s lease to expire, then start replacement worker #2.
        time.sleep(2.0)
        worker.start("worker-g04-crash-2", lease_ms=3000, timeout_ms=1000, max_attempts=3, retry_base_ms=100, orphan_grace_ms=1000)

        wait_until(lambda: psql(f"SELECT status FROM jobs WHERE submission_id = '{crash_sub_id}'") == "Succeeded", 15.0, desc="restarted worker reclaims and finishes crashed job")
        post_crash_job = psql(f"SELECT status || '|' || attempt || '|' || COALESCE(lease_owner,'NULL') FROM jobs WHERE submission_id = '{crash_sub_id}'")
        run1_err = psql(f"SELECT processing_status || '|' || COALESCE(technical_error_code,'') FROM analysis_runs WHERE submission_id = '{crash_sub_id}' AND attempt = 1")
        run2_st = psql(f"SELECT processing_status FROM analysis_runs WHERE submission_id = '{crash_sub_id}' AND attempt = 2")
        crash_notifs = int(psql(f"SELECT count(*) FROM notifications n JOIN outbox_events o ON o.id = n.source_event_id WHERE o.aggregate_id = '{crash_sub_id}' AND n.kind = 'analysis-result'"))
        log_retry(f"Post-crash DB state: job={post_crash_job} run1={run1_err} run2={run2_st} notifs={crash_notifs}")
        check("AC-04 restarted worker reclaimed expired lease, completed on attempt 2, emitted single notification", post_crash_job == "Succeeded|2|NULL" and run1_err == "Failed|lease_expired" and run2_st == "Succeeded" and crash_notifs == 1, sink="retry")

        # Verify committed files are still 100% intact after all reconciliations & crash recovery.
        committed_count = int(psql("SELECT count(*) FROM media_assets"))
        missing_count = 0
        for row in psql("SELECT storage_key || '|' || sha256 FROM media_assets").splitlines():
            if not row:
                continue
            skey, sha = row.split("|", 1)
            fp = MEDIA_ROOT / skey
            if not fp.is_file() or hashlib.sha256(fp.read_bytes()).hexdigest() != sha:
                missing_count += 1
        check(f"AC-04 all {committed_count} committed private media assets intact and SHA-256 verified", missing_count == 0, sink="retry")

        worker.stop_graceful()

        log_upload(f"G04_SUITE_RESULT {checks_passed}/{checks_passed}")
        log_retry(f"G04_SUITE_RESULT {checks_passed}/{checks_passed}")
    finally:
        worker.close()
        UPLOAD_15_LOG.write_text("\n".join(upload_lines) + "\n", encoding="utf-8")
        RETRY_RECOVERY_LOG.write_text("\n".join(retry_lines) + "\n", encoding="utf-8")


if __name__ == "__main__":
    main()
