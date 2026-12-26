#!/usr/bin/env python3
"""Exercise a disposable Compose project using a project-generated synthetic image."""
import argparse
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime, timezone
import json
import math
import os
from pathlib import Path
import re
import secrets
import statistics
import subprocess
import threading
import time
import urllib.error
import urllib.request

root = Path(__file__).resolve().parents[2]
parser = argparse.ArgumentParser()
parser.add_argument("--env-file", required=True, type=Path)
parser.add_argument("--project", required=True)
parser.add_argument("--url", required=True)
parser.add_argument("--state", required=True, type=Path)
parser.add_argument("--target", choices=("mac", "server"), default="mac")
parser.add_argument("--image", type=Path)
parser.add_argument("--verify-only", action="store_true")
parser.add_argument("--no-pause-inference", action="store_true",
                     help="Measure the 15-upload burst while inference keeps running.")
parser.add_argument("--disposable", action="store_true", required=True)
args = parser.parse_args()
if not args.project.startswith("sfg11") or not all(c in "abcdefghijklmnopqrstuvwxyz0123456789_-" for c in args.project):
    parser.error("Yalnız sfg11 ile başlayan geçici proje adları kullanılabilir.")
if not args.verify_only and (not args.image or not args.image.is_file() or args.state.exists()):
    parser.error("Sentetik görsel ve henüz olmayan bir durum dosyası gerekli.")
if args.state.resolve().is_relative_to(root):
    parser.error("Durum dosyası depo dışında olmalı.")
compose = ["docker", "compose", "--env-file", str(args.env_file.resolve()), "-p", args.project,
           "-f", str(root / "infra/compose.yml"), "-f", str(root / f"infra/compose.{args.target}.yml")]

def dc(*command):
    return subprocess.run(compose + list(command), check=True, capture_output=True, text=True).stdout.strip()

def sql(statement):
    return dc("exec", "-T", "db", "sh", "-c",
              'exec psql -X -v ON_ERROR_STOP=1 -U "$POSTGRES_USER" -d "$POSTGRES_DB" -Atqc "$1"',
              "sh", statement)

def request(method, path, body=None, token=None, key=None, content_type=None):
    headers = {}
    if token:
        headers["Authorization"] = "Bearer " + token
    if key:
        headers["Idempotency-Key"] = key
    if isinstance(body, dict):
        body = json.dumps(body).encode()
        content_type = "application/json"
    if content_type:
        headers["Content-Type"] = content_type
    req = urllib.request.Request(args.url.rstrip("/") + path, data=body, headers=headers, method=method)
    try:
        with urllib.request.urlopen(req, timeout=90) as response:
            data = response.read()
            return response.status, json.loads(data) if "json" in response.headers.get("Content-Type", "") else data
    except urllib.error.HTTPError as error:
        return error.code, error.read()

def check(label, value):
    if not value:
        raise AssertionError(label)
    print("PASS", label, flush=True)

def wait(label, predicate, timeout=1200):
    end = time.monotonic() + timeout
    while time.monotonic() < end:
        try:
            if predicate():
                return
        except (OSError, subprocess.CalledProcessError):
            pass
        time.sleep(1)
    raise TimeoutError(label)

def login(email, password):
    status, data = request("POST", "/api/auth/login", {"email": email, "password": password})
    check("login", status == 200)
    return data["accessToken"]

def verify(state):
    owner = login(state["owner"], state["password"])
    login(state["admin"], state["password"])
    status, raw = request("GET", f'/api/submissions/{state["submission"]}/media/1', token=owner)
    check("private photo restored", status == 200 and raw == Path(state["image"]).read_bytes())
    status, reports = request("GET", "/api/reports/map")
    check("published map", status == 200 and any(r["id"] == state["report"] for r in reports))

if args.verify_only:
    verify(json.loads(args.state.read_text()))
    raise SystemExit(0)

suffix = secrets.token_hex(8)
password = secrets.token_urlsafe(32)
owner_email, admin_email = (f"{name}-{suffix}@example.test" for name in ("owner", "admin"))
for email in (owner_email, admin_email):
    check("register", request("POST", "/api/auth/register", {"email": email, "password": password})[0] == 201)
sql(f"INSERT INTO user_roles(user_id,role_name) SELECT id,'admin' FROM users WHERE email_normalized='{admin_email.upper()}'")
owner, admin = login(owner_email, password), login(admin_email, password)
image = args.image.read_bytes()
boundary = "sfg11" + suffix
fields = {"captureSource": "gallery", "locationSource": "gps", "latitude": str(41 + secrets.randbelow(100000) / 100000),
          "longitude": str(28 + secrets.randbelow(100000) / 100000), "accuracyMeters": "5",
          "measuredAt": datetime.now(timezone.utc).isoformat()}
payload = b"".join(
    f'--{boundary}\r\nContent-Disposition: form-data; name="{k}"\r\n\r\n{v}\r\n'.encode()
    for k, v in fields.items())
payload += (f'--{boundary}\r\nContent-Disposition: form-data; name="file"; filename="synthetic.png"\r\n'
            'Content-Type: image/png\r\n\r\n').encode() + image + f"\r\n--{boundary}--\r\n".encode()

def upload():
    status, body = request("POST", "/api/submissions", payload, owner, secrets.token_hex(16),
                           "multipart/form-data; boundary=" + boundary)
    if status != 202:
        raise AssertionError(f"upload HTTP {status}: {body!r}")
    return body["submissionId"]

first_key = secrets.token_hex(16)
status, first = request("POST", "/api/submissions", payload, owner, first_key,
                        "multipart/form-data; boundary=" + boundary)
check("initial upload", status == 202)
sid = first["submissionId"]
status, replay = request("POST", "/api/submissions", payload, owner, first_key,
                         "multipart/form-data; boundary=" + boundary)
check("idempotent replay", status == 200 and replay["submissionId"] == sid)
changed = payload.replace(b"gallery", b"camera", 1)
status, _ = request("POST", "/api/submissions", changed, owner, first_key,
                    "multipart/form-data; boundary=" + boundary)
check("conflicting idempotency key", status == 409)
check("one logical job", sql(f"SELECT count(*) FROM jobs WHERE submission_id='{sid}'") == "1")
wait("first analysis", lambda: sql(f"SELECT processing_status FROM submissions WHERE id='{sid}'") == "Succeeded")
status, result = request("POST", f"/api/admin/submissions/{sid}/approve",
                         {"mediaVersion": 1, "reason": "Synthetic verification"}, admin, secrets.token_hex(16))
check(f"approve HTTP {status}", status == 200)
state = {"owner": owner_email, "admin": admin_email, "password": password, "submission": sid,
         "report": result["reportId"], "image": str(args.image.resolve())}
fd = os.open(args.state, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600)
with os.fdopen(fd, "w") as f:
    json.dump(state, f)
verify(state)

max_processing = 0
upload_times = []
times_lock = threading.Lock()
stop = threading.Event()
def monitor():
    global max_processing
    while not stop.is_set():
        try:
            count = int(sql("SELECT count(*) FROM jobs WHERE status='Processing'"))
            max_processing = max(max_processing, count)
        except (ValueError, subprocess.CalledProcessError):
            pass
        stop.wait(.5)

thread = threading.Thread(target=monitor, daemon=True)
thread.start()
try:
    barrier = threading.Barrier(15)
    def concurrent_upload(_):
        barrier.wait(timeout=30)
        start = time.monotonic()
        result = upload()
        with times_lock:
            upload_times.append((time.monotonic() - start) * 1000)
        return result
    # AC-01's default holds inference to prove durable queueing. D-05 can
    # opt out so the measured burst includes normal inference service time.
    if args.no_pause_inference:
        with ThreadPoolExecutor(max_workers=15) as pool:
            ids = list(pool.map(concurrent_upload, range(15)))
    else:
        dc("pause", "inference")
        try:
            with ThreadPoolExecutor(max_workers=15) as pool:
                ids = list(pool.map(concurrent_upload, range(15)))
        finally:
            dc("unpause", "inference")
    check("15 concurrent uploads accepted", len(set(ids)) == 15)
    containers = dc("ps", "-q").splitlines()
    stats = subprocess.run(["docker", "stats", "--no-stream", "--format",
                            "{{.Name}} CPU={{.CPUPerc}} MEM={{.MemUsage}}", *containers],
                           check=True, capture_output=True, text=True).stdout
    print("Mac Docker resource sample:\n" + stats, flush=True)
    if args.no_pause_inference:
        wait("queued jobs complete before restart", lambda: sql(
            "SELECT count(*) FROM submissions WHERE id IN (" + ",".join(f"'{i}'" for i in ids) +
            ") AND processing_status='Succeeded'") == "15")
    dc("restart", "worker")
    dc("restart", "api")
    dc("restart", "db")
    wait("database ready", lambda: sql("SELECT 1") == "1")
    wait("API ready", lambda: request("GET", "/healthz")[0] == 200)
    wait("queued jobs complete", lambda: sql(
        "SELECT count(*) FROM submissions WHERE id IN (" + ",".join(f"'{i}'" for i in ids) +
        ") AND processing_status='Succeeded'") == "15")
    check("sampled processing jobs <= 1", max_processing == 1)
    logs = dc("logs", "--no-color", "--timestamps", "worker")
    elapsed = {}
    starts = {}
    for line in logs.splitlines():
        match = re.search(r"AI_CALL_END .*?submissionId=([0-9a-f-]+).*?elapsedMs=(\d+)", line)
        if match and match[1] in ids:
            elapsed[match[1]] = int(match[2])
        match = re.search(r"AI_CALL_START .*?submissionId=([0-9a-f-]+)", line)
        if match and match[1] in ids:
            stamp = re.search(r"\d{4}-\d\d-\d\dT[\d:.]+Z", line)
            if stamp:
                starts[match[1]] = datetime.fromisoformat(stamp[0].replace("Z", "+00:00")).timestamp()
    created = json.loads(sql("SELECT json_object_agg(submission_id, extract(epoch from created_at)) "
                             "FROM jobs WHERE submission_id IN (" + ",".join(f"'{i}'" for i in ids) + ")"))
    def percentiles(values):
        values = sorted(values)
        return {"p50": round(statistics.median(values), 1),
                "p95": round(values[math.ceil(len(values) * .95) - 1], 1)}
    print("Upload HTTP ms:", percentiles(upload_times), flush=True)
    if len(elapsed) == 15 and len(starts) == 15:
        print("Inference ms:", percentiles(list(elapsed.values())), flush=True)
        print("Queue to AI start ms:", percentiles([(starts[i] - float(created[i])) * 1000 for i in ids]), flush=True)
    else:
        print(f"NOT_RUN timing logs incomplete: {len(elapsed)} ends, {len(starts)} starts", flush=True)
    for item in ids:
        status, data = request("GET", f"/api/submissions/{item}/media/1", token=owner)
        check("photo survives restart", status == 200 and data == image)
    verify(state)
finally:
    stop.set()
    thread.join(timeout=10)
print("Sampled peak processing jobs:", max_processing)
