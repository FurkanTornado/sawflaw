#!/usr/bin/env python3
"""M01-W04-G08-P01 real PostgreSQL/PostGIS integration suite.

Verifies AC-02, AC-03, AC-04, AC-05, AC-06, AC-07, AC-10 and ADR-006/007/008/009:
- Primary detection selection (center-closest + ADR-007 tie-break) and EXIF-free crop
- Admin approval gate (ADR-009), server rejection without detection/crop, privacy boundaries (AC-07)
- Common advisory lock race barrier on concurrent approvals (AC-02 / ADR-006)
- Stale candidate list rejection, version change, empty-list confirmation (AC-03 / ADR-008)
- Visual similarity scoring interface + distance fallback + worker rescore jobs (G06 S06 #2)
- Submission location_source persistence (G06 S06 #1) and G06 GPS policy on photo-less confirmations (AC-10)
- AwaitingUser does not block worker lease (AC-05)
- Idempotency on match-decision, approve, and confirmations (AC-04)
"""

import hashlib
import json
import os
import struct
import subprocess
import threading
import time
import urllib.error
import urllib.parse
import urllib.request
import uuid
import zlib
from datetime import datetime, timedelta, timezone
from pathlib import Path

API_BASE = os.environ["G08_API_BASE_URL"]
FIXTURE_BASE = os.environ["G08_FIXTURE_BASE_URL"]
DATABASE = os.environ["G08_DATABASE"]
PGHOST = os.environ.get("PGHOST", "127.0.0.1")
PGPORT = os.environ.get("PGPORT", "5432")
MEDIA_ROOT = Path(os.environ["G08_MEDIA_ROOT"])

checks = 0


def check(label: str, condition: bool) -> None:
    global checks
    if not condition:
        raise AssertionError(f"CHECK FAILED: {label}")
    checks += 1
    print(f"PASS {label}", flush=True)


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


def make_synthetic_png(width: int, height: int, seed: int, inject_text_chunk: str | None = None) -> bytes:
    """Create a valid RGB PNG; optionally inject a tEXt metadata chunk to prove re-encoding strips metadata."""
    def chunk(tag: bytes, data: bytes) -> bytes:
        crc = zlib.crc32(tag + data) & 0xFFFFFFFF
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", crc)

    ihdr = struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0)
    raw_rows = bytearray()
    for y in range(height):
        raw_rows.append(0)
        for x in range(width):
            r = (seed * 37 + y * 2) % 256
            g = (seed * 53 + x * 3) % 256
            b = (seed * 71 + y + x) % 256
            raw_rows.extend((r, g, b))
    idat = zlib.compress(bytes(raw_rows), level=6)
    extra = b""
    if inject_text_chunk:
        extra = chunk(b"tEXt", b"Comment\x00" + inject_text_chunk.encode("ascii"))
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", ihdr) + extra + chunk(b"IDAT", idat) + chunk(b"IEND", b"")


def make_header_only_jpeg(width: int, height: int, seed: int) -> bytes:
    """Structurally header-valid but pixel-undecodable synthetic JPEG (simulates corrupt pixel stream)."""
    app0 = b"\xff\xe0" + struct.pack(">H", 16) + b"JFIF\x00\x01\x01\x00\x00\x01\x00\x01\x00\x00"
    sof0_payload = struct.pack(">BHHB", 8, height, width, 3) + b"\x01\x11\x00\x02\x11\x00\x03\x11\x00"
    sof0 = b"\xff\xc0" + struct.pack(">H", len(sof0_payload) + 2) + sof0_payload
    com_data = f"g08-corrupt-jpeg-{seed}".encode("ascii")
    com = b"\xff\xfe" + struct.pack(">H", len(com_data) + 2) + com_data
    return b"\xff\xd8" + app0 + sof0 + com + b"\xff\xd9"


def upload_multipart(token: str, idem_key: str, filename: str, content_type: str, file_bytes: bytes, fields: dict[str, str] | None = None):
    boundary = f"----SawFlawG08{uuid.uuid4().hex}"
    parts: list[bytes] = []
    if fields:
        for k, v in fields.items():
            parts.append(f"--{boundary}\r\nContent-Disposition: form-data; name=\"{k}\"\r\n\r\n{v}\r\n".encode("utf-8"))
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
        "Authorization": f"Bearer {token}",
        "Idempotency-Key": idem_key,
    }
    req = urllib.request.Request(API_BASE + "/api/submissions", data=body, headers=headers, method="POST")
    try:
        with urllib.request.urlopen(req, timeout=15.0) as resp:
            raw = resp.read()
            return resp.status, json.loads(raw.decode("utf-8")) if raw else None
    except urllib.error.HTTPError as err:
        raw = err.read()
        try:
            payload = json.loads(raw.decode("utf-8")) if raw else None
        except json.JSONDecodeError:
            payload = raw.decode("utf-8", errors="replace")
        return err.code, payload


def wait_until(predicate, timeout_sec: float = 20.0, desc: str = "condition") -> None:
    deadline = time.monotonic() + timeout_sec
    while time.monotonic() < deadline:
        if predicate():
            return
        time.sleep(0.08)
    raise TimeoutError(f"Timed out waiting for: {desc}")


def wait_analyze_done(sub_id: str) -> None:
    wait_until(
        lambda: psql(f"SELECT status FROM jobs WHERE submission_id = '{sub_id}' AND job_kind = 'analyze'") in ("Succeeded", "Failed"),
        desc=f"analyze job {sub_id}",
    )


def wait_all_jobs_done() -> None:
    wait_until(
        lambda: psql("SELECT count(*) FROM jobs WHERE status IN ('Queued', 'Processing')") == "0",
        desc="all queued/processing jobs done",
    )


def main() -> None:
    password = "Synthetic-G08-Password-2026!"
    users = {
        "u1": "g08-user1@example.test",
        "u2": "g08-user2@example.test",
        "u3": "g08-user3@example.test",
        "u4": "g08-user4@example.test",
        "admin": "g08-admin@example.test",
    }
    for email in users.values():
        st, _, _ = http_json("POST", API_BASE + "/api/auth/register", {"email": email, "password": password})
        check(f"register {email}", st == 201)

    psql(f"INSERT INTO user_roles(user_id, role_name) SELECT id, 'admin' FROM users WHERE email_normalized = '{users['admin'].upper()}' ON CONFLICT DO NOTHING;")

    tokens: dict[str, str] = {}
    for key, email in users.items():
        st, payload, _ = http_json("POST", API_BASE + "/api/auth/login", {"email": email, "password": password})
        check(f"login {key}", st == 200 and payload and payload.get("tokenType") == "Bearer")
        tokens[key] = payload["accessToken"]

    # --- OpenAPI verification for G08 routes ---
    st, openapi, _ = http_json("GET", API_BASE + "/openapi/v1.json")
    paths = openapi.get("paths", {}) if isinstance(openapi, dict) else {}
    check("OpenAPI lists GET /api/road-issues/nearby (anonymous)", st == 200 and "/api/road-issues/nearby" in paths and not paths["/api/road-issues/nearby"]["get"].get("security"))
    check("OpenAPI lists POST /api/road-issues/{roadIssueId}/confirmations (Bearer)", bool(paths.get("/api/road-issues/{roadIssueId}/confirmations", {}).get("post", {}).get("security")))
    check("OpenAPI lists GET /api/submissions/{submissionId}/matches (Bearer)", bool(paths.get("/api/submissions/{submissionId}/matches", {}).get("get", {}).get("security")))
    check("OpenAPI lists POST /api/submissions/{submissionId}/match-decision (Bearer)", bool(paths.get("/api/submissions/{submissionId}/match-decision", {}).get("post", {}).get("security")))
    check("OpenAPI lists POST /api/admin/submissions/{submissionId}/approve (Bearer)", bool(paths.get("/api/admin/submissions/{submissionId}/approve", {}).get("post", {}).get("security")))
    check("OpenAPI lists GET /api/media/crops/{mediaAssetId} (anonymous)", "/api/media/crops/{mediaAssetId}" in paths and not paths["/api/media/crops/{mediaAssetId}"]["get"].get("security"))

    # --- 1) Location source persistence (G06 S06 #1) & invalid source rejection ---
    bad_st, bad_body = upload_multipart(
        tokens["u1"], "g08-bad-loc-src", "bad.png", "image/png", make_synthetic_png(64, 64, 1),
        {"captureSource": "camera", "locationSource": "satellite", "latitude": "41.0082", "longitude": "28.9784"},
    )
    check("invalid locationSource rejected with 400", bad_st == 400 and bad_body.get("errorCode") == "invalid_metadata")

    # --- 2) AC-06 & AC-07: Multi-detection primary selection + metadata-stripped crop + privacy gate ---
    lat_a, lon_a = 41.008200, 28.978400
    secret_marker = "SYNTHETIC-SECRET-METADATA-DO-NOT-LEAK"
    png_ac06 = make_synthetic_png(100, 100, 11, inject_text_chunk=secret_marker)
    st, sub_ac06 = upload_multipart(
        tokens["u1"], "g08-ac06-1", "ac06.png", "image/png", png_ac06,
        {
            "captureSource": "camera",
            "locationSource": "gps",
            "latitude": str(lat_a),
            "longitude": str(lon_a),
            "accuracyMeters": "5.0",
            "measuredAt": datetime.now(timezone.utc).isoformat(),
        },
    )
    check("AC-06 submission accepted (202)", st == 202)
    sid_ac06 = sub_ac06["submissionId"]
    orig_asset_id = sub_ac06["mediaAssetId"]

    # Configure fixture AI: 3 boxes — #0 far high-conf (0.99), #1 & #2 equidistant from center (50,50) with #2 higher conf (ADR-007)
    http_json("POST", FIXTURE_BASE + "/_fixture/configure", {
        "reset": True,
        "analysis": {
            sid_ac06: {
                "outcome": "detected",
                "detections": [
                    {"detectionIndex": 0, "confidence": 0.99, "x": 2.0, "y": 2.0, "width": 12.0, "height": 12.0, "isPrimary": True},
                    {"detectionIndex": 1, "confidence": 0.70, "x": 35.0, "y": 45.0, "width": 10.0, "height": 10.0, "isPrimary": False},
                    {"detectionIndex": 2, "confidence": 0.85, "x": 55.0, "y": 45.0, "width": 10.0, "height": 10.0, "isPrimary": False},
                ],
            }
        },
    })
    wait_analyze_done(sid_ac06)

    loc_src = psql(f"SELECT location_source FROM submissions WHERE id = '{sid_ac06}'")
    check("G06 S06 #1 location_source persisted on submission", loc_src == "gps")

    primary_idx = psql(f"""
        SELECT d.detection_index
        FROM detections d JOIN analysis_runs ar ON ar.id = d.analysis_run_id
        WHERE ar.submission_id = '{sid_ac06}' AND d.is_primary = true
    """)
    det_count = int(psql(f"""
        SELECT count(*) FROM detections d JOIN analysis_runs ar ON ar.id = d.analysis_run_id
        WHERE ar.submission_id = '{sid_ac06}'
    """))
    check("AC-06/ADR-007 backend overrode AI isPrimary and selected detection #2 (equidistant higher conf), all 3 stored", primary_idx == "2" and det_count == 3)

    crop_row = psql(f"SELECT id || '|' || visibility || '|' || width || '|' || height FROM media_assets WHERE submission_id = '{sid_ac06}' AND version = 1 AND kind = 'public-crop'")
    crop_id, crop_vis, crop_w, crop_h = crop_row.split("|")
    check("AC-06/07 crop generated from primary box (10x10) with visibility='private'", crop_vis == "private" and crop_w == "10" and crop_h == "10")

    sub_state = psql(f"SELECT processing_status || '|' || publication_status || '|' || match_status FROM submissions WHERE id = '{sid_ac06}'")
    check("ADR-009 initial 0-candidate submission routes to Review/NoCandidate without auto-publishing", sub_state == "Succeeded|Review|NoCandidate")
    check("ADR-009 zero road issues published before admin approval", psql("SELECT count(*) FROM road_issues") == "0")

    # Privacy checks BEFORE approval (AC-07):
    st_pub_crop, _, _ = http_raw("GET", f"{API_BASE}/api/media/crops/{crop_id}")
    check("AC-07 unapproved crop hidden from guest public endpoint (404)", st_pub_crop == 404)
    st_other_crop, _, _ = http_raw("GET", f"{API_BASE}/api/submissions/{sid_ac06}/media/1/crop", token=tokens["u2"])
    check("AC-07 unapproved crop hidden from other user (404)", st_other_crop == 404)
    st_guest_priv_crop, _, _ = http_raw("GET", f"{API_BASE}/api/submissions/{sid_ac06}/media/1/crop")
    check("AC-07 private crop route requires auth (401)", st_guest_priv_crop == 401)
    st_owner_crop, owner_crop_bytes, _ = http_raw("GET", f"{API_BASE}/api/submissions/{sid_ac06}/media/1/crop", token=tokens["u1"])
    st_admin_crop, admin_crop_bytes, _ = http_raw("GET", f"{API_BASE}/api/submissions/{sid_ac06}/media/1/crop", token=tokens["admin"])
    check("AC-07 owner and admin can inspect crop before approval and metadata is stripped",
          st_owner_crop == 200 and st_admin_crop == 200 and owner_crop_bytes == admin_crop_bytes
          and secret_marker.encode("ascii") not in owner_crop_bytes and b"tEXt" not in owner_crop_bytes and b"Exif" not in owner_crop_bytes)

    # Authorization checks on approve endpoint:
    st_guest_app, _, _ = http_json("POST", f"{API_BASE}/api/admin/submissions/{sid_ac06}/approve", {"mediaVersion": 1, "reason": "x"}, headers={"Idempotency-Key": "app-guest"})
    st_user_app, _, _ = http_json("POST", f"{API_BASE}/api/admin/submissions/{sid_ac06}/approve", {"mediaVersion": 1, "reason": "x"}, token=tokens["u1"], headers={"Idempotency-Key": "app-user"})
    check("admin approve rejects guest (401) and non-admin member (403)", st_guest_app == 401 and st_user_app == 403)

    # --- 3) Server-side approval rejection when detection or crop is missing ---
    st, sub_nodet = upload_multipart(
        tokens["u1"], "g08-nodet", "nodet.png", "image/png", make_synthetic_png(64, 64, 21),
        {"captureSource": "camera", "locationSource": "gps", "latitude": "41.0200", "longitude": "28.9900"},
    )
    sid_nodet = sub_nodet["submissionId"]
    st, sub_nocrop = upload_multipart(
        tokens["u1"], "g08-nocrop", "corrupt.jpg", "image/jpeg", make_header_only_jpeg(80, 64, 22),
        {"captureSource": "camera", "locationSource": "gps", "latitude": "41.0210", "longitude": "28.9910"},
    )
    sid_nocrop = sub_nocrop["submissionId"]
    http_json("POST", FIXTURE_BASE + "/_fixture/configure", {
        "analysis": {
            sid_nodet: {"outcome": "no_detection", "detections": []},
            sid_nocrop: {"outcome": "detected"},
        }
    })
    wait_analyze_done(sid_nodet)
    wait_analyze_done(sid_nocrop)

    st_app_nodet, body_nodet, _ = http_json("POST", f"{API_BASE}/api/admin/submissions/{sid_nodet}/approve", {"mediaVersion": 1, "reason": "try"}, token=tokens["admin"], headers={"Idempotency-Key": "app-nodet-1"})
    check("ADR-009 server rejects approval when primary detection is missing (422)", st_app_nodet == 422 and body_nodet.get("errorCode") == "missing_primary_detection")

    st_app_nocrop, body_nocrop, _ = http_json("POST", f"{API_BASE}/api/admin/submissions/{sid_nocrop}/approve", {"mediaVersion": 1, "reason": "try"}, token=tokens["admin"], headers={"Idempotency-Key": "app-nocrop-1"})
    check("ADR-009 server rejects approval when crop asset is missing (422)", st_app_nocrop == 422 and body_nocrop.get("errorCode") == "missing_crop_asset")

    # --- 4) AC-02 + ADR-006: Concurrent barrier approval race for same pothole (3 users) ---
    # Upload User 2 and User 3 at the exact same location as sid_ac06 BEFORE sid_ac06 is published!
    st, sub_u2 = upload_multipart(
        tokens["u2"], "g08-ac02-u2", "u2.png", "image/png", make_synthetic_png(64, 64, 31),
        {"captureSource": "camera", "locationSource": "gps", "latitude": str(lat_a), "longitude": str(lon_a), "accuracyMeters": "4.0"},
    )
    st, sub_u3 = upload_multipart(
        tokens["u3"], "g08-ac02-u3", "u3.png", "image/png", make_synthetic_png(64, 64, 32),
        {"captureSource": "camera", "locationSource": "pin", "latitude": str(lat_a), "longitude": str(lon_a)},
    )
    sid_u2 = sub_u2["submissionId"]
    sid_u3 = sub_u3["submissionId"]
    wait_analyze_done(sid_u2)
    wait_analyze_done(sid_u3)
    check("all 3 concurrent same-pothole submissions wait in Review/NoCandidate before first publish",
          psql(f"SELECT count(*) FROM submissions WHERE id IN ('{sid_ac06}','{sid_u2}','{sid_u3}') AND publication_status='Review' AND match_status='NoCandidate'") == "3")

    # Fire TWO concurrent admin approvals at a barrier!
    race_barrier = threading.Barrier(2)
    race_results: list[tuple[str, int, dict]] = [None, None]  # type: ignore

    def approve_racer(slot: int, target_sid: str, idem: str) -> None:
        race_barrier.wait()
        code, body, _ = http_json(
            "POST",
            f"{API_BASE}/api/admin/submissions/{target_sid}/approve",
            {"mediaVersion": 1, "reason": "clean crop"},
            token=tokens["admin"],
            headers={"Idempotency-Key": idem},
        )
        race_results[slot] = (target_sid, code, body)

    t1 = threading.Thread(target=approve_racer, args=(0, sid_ac06, "g08-race-app-1"))
    t2 = threading.Thread(target=approve_racer, args=(1, sid_u2, "g08-race-app-2"))
    t1.start()
    t2.start()
    t1.join(timeout=15.0)
    t2.join(timeout=15.0)

    winners = [r for r in race_results if r[1] == 200]
    losers = [r for r in race_results if r[1] == 409]
    check("AC-02/ADR-006 concurrent approval barrier yields strictly 1 winner (200) and 1 candidate-blocked (409)",
          len(winners) == 1 and len(losers) == 1 and losers[0][2].get("errorCode") == "candidates_changed")

    winner_sid, _, winner_body = winners[0]
    loser_sid, _, loser_body = losers[0]
    issue_1_id = winner_body["roadIssueId"]
    report_1_id = winner_body["reportId"]
    winner_crop_id = winner_body["cropAssetId"]
    check("AC-02/ADR-006 strictly 1 RoadIssue exists after concurrent approval race", psql("SELECT count(*) FROM road_issues") == "1")
    check("ADR-006 blocked submission transitioned to AwaitingUser with winner as candidate #1",
          loser_body.get("matchStatus") == "AwaitingUser"
          and len(loser_body.get("candidates", [])) == 1
          and loser_body["candidates"][0]["roadIssueId"] == issue_1_id
          and loser_body.get("rescoreQueued") is True)

    # Verify AC-04 idempotency replay & conflict on admin approve:
    winner_idem = "g08-race-app-1" if winner_sid == sid_ac06 else "g08-race-app-2"
    st_rep, rep_body, _ = http_json("POST", f"{API_BASE}/api/admin/submissions/{winner_sid}/approve", {"mediaVersion": 1, "reason": "clean crop"}, token=tokens["admin"], headers={"Idempotency-Key": winner_idem})
    check("AC-04 admin approve idempotent replay returns 200 replayed=true with same roadIssueId",
          st_rep == 200 and rep_body.get("replayed") is True and rep_body.get("roadIssueId") == issue_1_id)
    st_conf, conf_body, _ = http_json("POST", f"{API_BASE}/api/admin/submissions/{sid_u3}/approve", {"mediaVersion": 1, "reason": "clean crop"}, token=tokens["admin"], headers={"Idempotency-Key": winner_idem})
    check("AC-04 reusing admin approve idempotency key on another submission returns 409 conflict",
          st_conf == 409 and conf_body.get("errorCode") == "idempotency_conflict")

    # Verify AC-07 post-approval public crop visibility & raw original protection:
    st_map, map_rows, _ = http_json("GET", API_BASE + "/api/reports/map")
    check("public map shows approved report with safeMediaAssetId",
          st_map == 200 and len(map_rows) == 1 and map_rows[0]["id"] == report_1_id and map_rows[0]["safeMediaAssetId"] == winner_crop_id)
    st_pub_ok, pub_crop_bytes, _ = http_raw("GET", f"{API_BASE}/api/media/crops/{winner_crop_id}")
    check("AC-07 approved crop is publicly readable anonymously and contains no metadata",
          st_pub_ok == 200 and len(pub_crop_bytes) > 0 and b"Exif" not in pub_crop_bytes and secret_marker.encode("ascii") not in pub_crop_bytes)
    st_orig_pub, _, _ = http_raw("GET", f"{API_BASE}/api/media/crops/{orig_asset_id}")
    check("AC-07 raw original asset ID NEVER leaks via public crop endpoint (404)", st_orig_pub == 404)

    # Wait for loser's rescore job to drain cleanly!
    wait_all_jobs_done()
    rescore_count = int(psql(f"SELECT count(*) FROM jobs WHERE submission_id = '{loser_sid}' AND job_kind = 'rescore' AND status = 'Succeeded'"))
    check("G06 S06 #2 worker executed rescore job for same submission/media_version without colliding with analyze job", rescore_count == 1)

    # Admin also attempts to approve User 3 -> blocked with candidates_changed -> User 3 gets candidate list!
    st_u3_app, u3_app_body, _ = http_json("POST", f"{API_BASE}/api/admin/submissions/{sid_u3}/approve", {"mediaVersion": 1, "reason": "try"}, token=tokens["admin"], headers={"Idempotency-Key": "g08-u3-app-1"})
    check("ADR-009 User 3 approval blocked when Issue #1 already published", st_u3_app == 409 and u3_app_body.get("errorCode") == "candidates_changed")
    wait_all_jobs_done()

    # Check GET /matches ownership and permissions:
    loser_token = tokens["u2"] if loser_sid == sid_u2 else tokens["u1"]
    other_token_for_loser = tokens["u3"]
    st_m_guest, _, _ = http_json("GET", f"{API_BASE}/api/submissions/{loser_sid}/matches")
    st_m_other, _, _ = http_json("GET", f"{API_BASE}/api/submissions/{loser_sid}/matches", token=other_token_for_loser)
    st_m_owner, m_loser, _ = http_json("GET", f"{API_BASE}/api/submissions/{loser_sid}/matches", token=loser_token)
    check("matches endpoint enforces owner/admin auth (401 guest, 404 other, 200 owner)",
          st_m_guest == 401 and st_m_other == 404 and st_m_owner == 200 and m_loser["matchStatus"] == "AwaitingUser")

    # Non-owner cannot submit match-decision (404):
    st_md_other, _, _ = http_json(
        "POST",
        f"{API_BASE}/api/submissions/{loser_sid}/match-decision",
        {"candidateListVersion": m_loser["candidateListVersion"], "decisionKind": "selected", "selectedRoadIssueId": issue_1_id},
        token=other_token_for_loser,
        headers={"Idempotency-Key": "md-other-1"},
    )
    check("non-owner cannot submit match-decision (404)", st_md_other == 404)

    # Both loser and User 3 explicitly confirm selected = issue_1_id!
    st_md_l, md_l, _ = http_json(
        "POST",
        f"{API_BASE}/api/submissions/{loser_sid}/match-decision",
        {"candidateListVersion": m_loser["candidateListVersion"], "decisionKind": "selected", "selectedRoadIssueId": issue_1_id},
        token=loser_token,
        headers={"Idempotency-Key": "md-loser-1"},
    )
    check("AC-02 second user links to existing issue via explicit match decision",
          st_md_l == 200 and md_l["matchStatus"] == "LinkedExisting" and md_l["publicationStatus"] == "Review" and md_l["observationId"])

    # Replay & conflict on match-decision (AC-04):
    st_md_rep, md_rep, _ = http_json(
        "POST",
        f"{API_BASE}/api/submissions/{loser_sid}/match-decision",
        {"candidateListVersion": m_loser["candidateListVersion"], "decisionKind": "selected", "selectedRoadIssueId": issue_1_id},
        token=loser_token,
        headers={"Idempotency-Key": "md-loser-1"},
    )
    check("AC-04 match-decision idempotent replay returns 200 replayed=true", st_md_rep == 200 and md_rep["replayed"] is True and md_rep["observationId"] == md_l["observationId"])

    st_md_conf, md_conf, _ = http_json(
        "POST",
        f"{API_BASE}/api/submissions/{loser_sid}/match-decision",
        {"candidateListVersion": m_loser["candidateListVersion"], "decisionKind": "none"},
        token=loser_token,
        headers={"Idempotency-Key": "md-loser-1"},
    )
    check("AC-04 match-decision key reuse with different payload returns 409", st_md_conf == 409 and md_conf.get("errorCode") == "idempotency_conflict")

    # Verify ADR-009: linked photo's crop stays private until admin approves it!
    loser_crop_id = psql(f"SELECT id FROM media_assets WHERE submission_id = '{loser_sid}' AND version = 1 AND kind = 'public-crop'")
    st_linked_crop_priv, _, _ = http_raw("GET", f"{API_BASE}/api/media/crops/{loser_crop_id}")
    check("ADR-009 linked submission crop remains hidden (404) until admin approves", st_linked_crop_priv == 404)

    st_m_u3, m_u3, _ = http_json("GET", f"{API_BASE}/api/submissions/{sid_u3}/matches", token=tokens["u3"])
    st_md_u3, md_u3, _ = http_json(
        "POST",
        f"{API_BASE}/api/submissions/{sid_u3}/match-decision",
        {"candidateListVersion": m_u3["candidateListVersion"], "decisionKind": "selected", "selectedRoadIssueId": issue_1_id},
        token=tokens["u3"],
        headers={"Idempotency-Key": "md-u3-1"},
    )
    check("AC-02 third user links to existing issue via explicit match decision", st_md_u3 == 200 and md_u3["matchStatus"] == "LinkedExisting")

    obs_count = int(psql(f"SELECT count(*) FROM observations WHERE road_issue_id = '{issue_1_id}'"))
    check("AC-02 one active RoadIssue and strictly 3 distinct observers", psql("SELECT count(*) FROM road_issues") == "1" and obs_count == 3)

    # Admin approving a LinkedExisting submission promotes its crop without creating a second RoadIssue:
    st_app_linked, app_linked, _ = http_json("POST", f"{API_BASE}/api/admin/submissions/{loser_sid}/approve", {"mediaVersion": 1, "reason": "clean linked crop"}, token=tokens["admin"], headers={"Idempotency-Key": "app-linked-1"})
    st_linked_crop_pub, _, _ = http_raw("GET", f"{API_BASE}/api/media/crops/{loser_crop_id}")
    check("ADR-009 admin approval of LinkedExisting promotes crop without creating duplicate RoadIssue",
          st_app_linked == 200 and app_linked["roadIssueId"] == issue_1_id and psql("SELECT count(*) FROM road_issues") == "1" and st_linked_crop_pub == 200)

    # --- 5) AC-10: Photo-less confirmations with G06 GPS policy + GET /api/road-issues/nearby ---
    now_iso = datetime.now(timezone.utc).isoformat()
    st_near, near_body, _ = http_json(
        "GET",
        f"{API_BASE}/api/road-issues/nearby?latitude={lat_a}&longitude={lon_a}&accuracyMeters=5&locationSource=gps&measuredAt={urllib.parse.quote(now_iso)}",
    )
    check("GET /api/road-issues/nearby returns active published issue with observerCount=3 and canConfirmWithoutPhoto=true",
          st_near == 200 and len(near_body["items"]) == 1 and near_body["items"][0]["roadIssueId"] == issue_1_id
          and near_body["items"][0]["observerCount"] == 3 and near_body["items"][0]["canConfirmWithoutPhoto"] is True)

    # Distant GPS (~111 m north) -> 422 TooFar
    st_far, body_far, _ = http_json("POST", f"{API_BASE}/api/road-issues/{issue_1_id}/confirmations",
        {"latitude": lat_a + 0.001, "longitude": lon_a, "measuredAt": now_iso, "accuracyMeters": 5.0, "locationSource": "gps"},
        token=tokens["u4"], headers={"Idempotency-Key": "conf-far"})
    check("AC-10 distant GPS rejected (422 proximity_too_far)", st_far == 422 and body_far.get("errorCode") == "proximity_too_far")

    # Stale GPS (120s old) -> 422 Stale
    old_iso = (datetime.now(timezone.utc) - timedelta(seconds=120)).isoformat()
    st_stale, body_stale, _ = http_json("POST", f"{API_BASE}/api/road-issues/{issue_1_id}/confirmations",
        {"latitude": lat_a, "longitude": lon_a, "measuredAt": old_iso, "accuracyMeters": 5.0, "locationSource": "gps"},
        token=tokens["u4"], headers={"Idempotency-Key": "conf-stale"})
    check("AC-10 stale GPS rejected (422 proximity_stale)", st_stale == 422 and body_stale.get("errorCode") == "proximity_stale")

    # Future GPS (+60s) -> 422 MeasuredInFuture
    fut_iso = (datetime.now(timezone.utc) + timedelta(seconds=60)).isoformat()
    st_fut, body_fut, _ = http_json("POST", f"{API_BASE}/api/road-issues/{issue_1_id}/confirmations",
        {"latitude": lat_a, "longitude": lon_a, "measuredAt": fut_iso, "accuracyMeters": 5.0, "locationSource": "gps"},
        token=tokens["u4"], headers={"Idempotency-Key": "conf-fut"})
    check("AC-10 future GPS rejected (422 proximity_measured_in_future)", st_fut == 422 and body_fut.get("errorCode") == "proximity_measured_in_future")

    # Inaccurate GPS (60m) -> 422 TooInaccurate
    st_inacc, body_inacc, _ = http_json("POST", f"{API_BASE}/api/road-issues/{issue_1_id}/confirmations",
        {"latitude": lat_a, "longitude": lon_a, "measuredAt": now_iso, "accuracyMeters": 60.0, "locationSource": "gps"},
        token=tokens["u4"], headers={"Idempotency-Key": "conf-inacc"})
    check("AC-10 inaccurate GPS rejected (422 proximity_too_inaccurate)", st_inacc == 422 and body_inacc.get("errorCode") == "proximity_too_inaccurate")

    # Pin / EXIF even at 0m -> 422 NotLiveGps
    st_pin, body_pin, _ = http_json("POST", f"{API_BASE}/api/road-issues/{issue_1_id}/confirmations",
        {"latitude": lat_a, "longitude": lon_a, "measuredAt": now_iso, "accuracyMeters": 3.0, "locationSource": "pin"},
        token=tokens["u4"], headers={"Idempotency-Key": "conf-pin"})
    st_exif, body_exif, _ = http_json("POST", f"{API_BASE}/api/road-issues/{issue_1_id}/confirmations",
        {"latitude": lat_a, "longitude": lon_a, "measuredAt": now_iso, "accuracyMeters": 3.0, "locationSource": "exif"},
        token=tokens["u4"], headers={"Idempotency-Key": "conf-exif"})
    check("AC-10 pin and exif rejected for photo-less confirmation (422 proximity_not_live_gps)",
          st_pin == 422 and body_pin.get("errorCode") == "proximity_not_live_gps"
          and st_exif == 422 and body_exif.get("errorCode") == "proximity_not_live_gps")

    # Fresh accurate nearby GPS by User 4 -> 201 Created; repeat with new key -> 200 Existing (not double-counted!)
    st_ok4, body_ok4, _ = http_json("POST", f"{API_BASE}/api/road-issues/{issue_1_id}/confirmations",
        {"latitude": lat_a, "longitude": lon_a, "measuredAt": now_iso, "accuracyMeters": 6.0, "locationSource": "gps"},
        token=tokens["u4"], headers={"Idempotency-Key": "conf-u4-1"})
    st_dup4, body_dup4, _ = http_json("POST", f"{API_BASE}/api/road-issues/{issue_1_id}/confirmations",
        {"latitude": lat_a, "longitude": lon_a, "measuredAt": now_iso, "accuracyMeters": 6.0, "locationSource": "gps"},
        token=tokens["u4"], headers={"Idempotency-Key": "conf-u4-2"})
    check("AC-10 fresh nearby GPS accepted (201) and second attempt by same user not counted twice (200)",
          st_ok4 == 201 and st_dup4 == 200 and body_dup4.get("replayed") is True and body_dup4["id"] == body_ok4["id"]
          and int(psql(f"SELECT count(*) FROM observations WHERE road_issue_id = '{issue_1_id}'")) == 4)

    # --- 6) Separate pothole ('none'), max 3 candidates, visual score ranking & fallback ---
    # Create 3 more distinct nearby published issues (so 4 total active nearby around lat_b, lon_b)
    lat_b, lon_b = 41.050000, 29.050000
    created_issues_b: list[str] = []
    for idx, delta_lat in enumerate((0.00005, 0.00010, 0.00015, 0.00020)):
        # Create via upload -> analyze -> ('none' if needed) -> admin approve so all go through real backend flow!
        st_up, up_body = upload_multipart(
            tokens["u1"], f"g08-cluster-{idx}", f"c{idx}.png", "image/png", make_synthetic_png(64, 64, 40 + idx),
            {"captureSource": "camera", "locationSource": "gps", "latitude": f"{lat_b + delta_lat:.6f}", "longitude": f"{lon_b:.6f}", "accuracyMeters": "5.0"},
        )
        sid = up_body["submissionId"]
        wait_analyze_done(sid)
        if idx > 0:
            # Should have candidates from previous published issues; confirm 'none'
            _, mv, _ = http_json("GET", f"{API_BASE}/api/submissions/{sid}/matches", token=tokens["u1"])
            st_n, _, _ = http_json("POST", f"{API_BASE}/api/submissions/{sid}/match-decision",
                {"candidateListVersion": mv["candidateListVersion"], "decisionKind": "none"},
                token=tokens["u1"], headers={"Idempotency-Key": f"g08-cluster-none-{idx}"})
            check(f"cluster submission #{idx} confirmed 'none' (200)", st_n == 200)
        st_ap, ap_b, _ = http_json("POST", f"{API_BASE}/api/admin/submissions/{sid}/approve", {"mediaVersion": 1, "reason": "distinct"}, token=tokens["admin"], headers={"Idempotency-Key": f"g08-cluster-app-{idx}"})
        check(f"cluster submission #{idx} approved (200)", st_ap == 200)
        created_issues_b.append(ap_b["roadIssueId"])

    # Now upload a 5th photo near lat_b with visual scorer preferring the 4th (farthest!) issue:
    st_v, up_v = upload_multipart(
        tokens["u2"], "g08-visual-rank", "vis.png", "image/png", make_synthetic_png(64, 64, 50),
        {"captureSource": "camera", "locationSource": "gps", "latitude": f"{lat_b:.6f}", "longitude": f"{lon_b:.6f}", "accuracyMeters": "5.0"},
    )
    sid_vis = up_v["submissionId"]
    http_json("POST", FIXTURE_BASE + "/_fixture/configure", {
        "visualScoreStatus": 200,
        "visualScores": {
            sid_vis: {
                created_issues_b[0]: 0.15,
                created_issues_b[1]: 0.30,
                created_issues_b[2]: 0.45,
                created_issues_b[3]: 0.95,
            }
        },
    })
    wait_analyze_done(sid_vis)
    st_mv, mv_vis, _ = http_json("GET", f"{API_BASE}/api/submissions/{sid_vis}/matches", token=tokens["u2"])
    check("K02 max 3 candidates shown out of 4 nearby, ranked by visual score interface (farthest 0.95 first)",
          st_mv == 200 and len(mv_vis["candidates"]) == 3
          and mv_vis["candidates"][0]["roadIssueId"] == created_issues_b[3]
          and mv_vis["candidates"][0]["visualScore"] == 0.95)

    # Test fallback to distance order when visual scorer returns 503:
    http_json("POST", FIXTURE_BASE + "/_fixture/configure", {"visualScoreStatus": 503})
    st_fb, up_fb = upload_multipart(
        tokens["u3"], "g08-visual-fallback", "fb.png", "image/png", make_synthetic_png(64, 64, 51),
        {"captureSource": "camera", "locationSource": "gps", "latitude": f"{lat_b:.6f}", "longitude": f"{lon_b:.6f}", "accuracyMeters": "5.0"},
    )
    sid_fb = up_fb["submissionId"]
    wait_analyze_done(sid_fb)
    st_mfb, mv_fb, _ = http_json("GET", f"{API_BASE}/api/submissions/{sid_fb}/matches", token=tokens["u3"])
    check("visual scorer 503 falls back cleanly to distance order without hiding candidates",
          st_mfb == 200 and len(mv_fb["candidates"]) == 3
          and [c["roadIssueId"] for c in mv_fb["candidates"]] == created_issues_b[:3]
          and all(c["visualScore"] is None for c in mv_fb["candidates"]))

    # --- 7) AC-03 + ADR-008: Stale list on version bump, stale list -> empty list confirmation, stale before admin approval ---
    # 7a) Bump version of issue[0] while u2 holds mv_vis["candidateListVersion"] = 1
    http_json("POST", FIXTURE_BASE + "/_fixture/configure", {
        "visualScoreStatus": 200,
        "visualScores": {sid_vis: {created_issues_b[2]: 0.99, created_issues_b[3]: 0.10}},
    })
    psql(f"UPDATE road_issues SET version = version + 1 WHERE id = '{created_issues_b[0]}'")
    st_sv, body_sv, _ = http_json("POST", f"{API_BASE}/api/submissions/{sid_vis}/match-decision",
        {"candidateListVersion": mv_vis["candidateListVersion"], "decisionKind": "selected", "selectedRoadIssueId": created_issues_b[3]},
        token=tokens["u2"], headers={"Idempotency-Key": "stale-bump-1"})
    check("AC-03 decision rejected (409 stale_candidate_list) when a candidate road_issue version increments",
          st_sv == 409 and body_sv.get("errorCode") == "stale_candidate_list"
          and body_sv["candidateListVersion"] == mv_vis["candidateListVersion"] + 1
          and len(body_sv["candidates"]) == 3 and body_sv.get("rescoreQueued") is True)

    # Wait for worker rescore job to run with updated visual score (issue[2] = 0.99 -> should rise to position 1!)
    wait_all_jobs_done()
    _, mv_rescored, _ = http_json("GET", f"{API_BASE}/api/submissions/{sid_vis}/matches", token=tokens["u2"])
    check("G06 S06 #2 worker rescore job re-ranked candidates outside DB lock using visual scorer",
          mv_rescored["candidateListVersion"] > body_sv["candidateListVersion"]
          and mv_rescored["candidates"][0]["roadIssueId"] == created_issues_b[2]
          and mv_rescored["candidates"][0]["visualScore"] == 0.99)

    # 7b) Resolve ALL 4 nearby issues -> stale list becomes EMPTY -> ADR-008 requires explicit confirmation on empty list!
    b_ids_sql = ",".join(f"'{i}'" for i in created_issues_b)
    psql(f"UPDATE road_issues SET status = 'Resolved', resolved_at = now() WHERE id IN ({b_ids_sql})")

    old_ver = mv_rescored["candidateListVersion"]
    st_emp1, body_emp1, _ = http_json("POST", f"{API_BASE}/api/submissions/{sid_vis}/match-decision",
        {"candidateListVersion": old_ver, "decisionKind": "none"},
        token=tokens["u2"], headers={"Idempotency-Key": "stale-to-empty-1"})
    check("AC-03/ADR-008 old 'none' decision rejected when all candidates resolved; returns empty list requiring confirmation",
          st_emp1 == 409 and body_emp1.get("errorCode") == "stale_candidate_list"
          and body_emp1["candidateListVersion"] == old_ver + 1
          and body_emp1["candidates"] == [] and body_emp1.get("requiresEmptyConfirmation") is True)

    # Verify still AwaitingUser and no new RoadIssue opened!
    check("ADR-008 rejected empty-list transition did not create a RoadIssue",
          psql(f"SELECT match_status || '|' || publication_status FROM submissions WHERE id = '{sid_vis}'") == "AwaitingUser|Pending")

    # Now user explicitly confirms 'none' on the fresh empty list version!
    new_empty_ver = body_emp1["candidateListVersion"]
    st_emp2, body_emp2, _ = http_json("POST", f"{API_BASE}/api/submissions/{sid_vis}/match-decision",
        {"candidateListVersion": new_empty_ver, "decisionKind": "none"},
        token=tokens["u2"], headers={"Idempotency-Key": "confirm-empty-1"})
    check("AC-03/ADR-008 explicit 'none' on refreshed empty list succeeds and routes to admin Review",
          st_emp2 == 200 and body_emp2["matchStatus"] == "ConfirmedDifferent" and body_emp2["publicationStatus"] == "Review")

    # 7c) Before admin approves sid_vis, sid_fb confirms 'none' and admin approves sid_fb -> new candidate appears!
    # Then admin tries to approve sid_vis -> MUST bounce back to AwaitingUser (ADR-009)!
    st_fb_stale, body_fb_stale, _ = http_json("POST", f"{API_BASE}/api/submissions/{sid_fb}/match-decision",
        {"candidateListVersion": mv_fb["candidateListVersion"], "decisionKind": "none"},
        token=tokens["u3"], headers={"Idempotency-Key": "fb-stale-1"})
    check("sid_fb also receives empty refreshed list after all cluster issues resolved",
          st_fb_stale == 409 and body_fb_stale["requiresEmptyConfirmation"] is True)
    st_fb_ok, _, _ = http_json("POST", f"{API_BASE}/api/submissions/{sid_fb}/match-decision",
        {"candidateListVersion": body_fb_stale["candidateListVersion"], "decisionKind": "none"},
        token=tokens["u3"], headers={"Idempotency-Key": "fb-empty-ok"})
    check("sid_fb confirms empty list (200)", st_fb_ok == 200)
    st_fb_app, fb_app_body, _ = http_json("POST", f"{API_BASE}/api/admin/submissions/{sid_fb}/approve", {"mediaVersion": 1, "reason": "ok"}, token=tokens["admin"], headers={"Idempotency-Key": "fb-app-1"})
    check("sid_fb published by admin (200)", st_fb_app == 200)

    # Now admin tries to approve sid_vis (which was ConfirmedDifferent on an EMPTY list, but now sid_fb's RoadIssue exists!)
    st_vis_bounce, vis_bounce_body, _ = http_json("POST", f"{API_BASE}/api/admin/submissions/{sid_vis}/approve", {"mediaVersion": 1, "reason": "try"}, token=tokens["admin"], headers={"Idempotency-Key": "vis-app-bounce"})
    check("ADR-009 admin approval of ConfirmedDifferent blocked when new nearby issue appeared; returns AwaitingUser",
          st_vis_bounce == 409 and vis_bounce_body.get("errorCode") == "candidates_changed"
          and vis_bounce_body["matchStatus"] == "AwaitingUser"
          and len(vis_bounce_body["candidates"]) == 1
          and vis_bounce_body["candidates"][0]["roadIssueId"] == fb_app_body["roadIssueId"])

    # --- 8) AC-05: AwaitingUser with real candidates never blocks subsequent worker jobs ---
    # sid_vis is currently AwaitingUser and user will NOT respond; enqueue 5 other submissions and confirm all progress!
    wait_all_jobs_done()
    other_sids: list[str] = []
    for i in range(5):
        st_o, o_body = upload_multipart(
            tokens["u4"], f"g08-ac05-{i}", f"ac05-{i}.png", "image/png", make_synthetic_png(64, 64, 80 + i),
            {"captureSource": "camera", "locationSource": "gps", "latitude": f"{41.20 + i * 0.01:.6f}", "longitude": "29.200000", "accuracyMeters": "4.0"},
        )
        check(f"AC-05 upload #{i} accepted (202)", st_o == 202)
        other_sids.append(o_body["submissionId"])

    wait_all_jobs_done()
    other_sql = ",".join(f"'{s}'" for s in other_sids)
    done_others = int(psql(f"SELECT count(*) FROM submissions WHERE id IN ({other_sql}) AND processing_status = 'Succeeded' AND match_status = 'NoCandidate' AND publication_status = 'Review'"))
    vis_still_waiting = psql(f"SELECT match_status || '|' || publication_status FROM submissions WHERE id = '{sid_vis}'")
    vis_active_jobs = int(psql(f"SELECT count(*) FROM jobs WHERE submission_id = '{sid_vis}' AND status IN ('Queued', 'Processing')"))
    check("AC-05 AwaitingUser stays Pending/AwaitingUser with zero held worker leases while all 5 other jobs complete",
          done_others == 5 and vis_still_waiting == "AwaitingUser|Pending" and vis_active_jobs == 0)

    print(f"G08_SUITE_RESULT {checks}/{checks}", flush=True)


if __name__ == "__main__":
    main()
