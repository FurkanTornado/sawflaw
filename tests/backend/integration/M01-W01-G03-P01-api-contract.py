import json
import os
import subprocess
import urllib.error
import urllib.request
from datetime import datetime, timezone
from pathlib import Path


base = os.environ.get("G03_TEST_BASE_URL", "http://127.0.0.1:5187")
database = os.environ.get("G03_TEST_DATABASE", "sawflaw_g03_p01_20261212")
fixture = Path(__file__).with_name("M01-W01-G03-P01-api-fixture.sql")
owner_email = "m01-g03-owner@example.test"
other_email = "m01-g03-other@example.test"
admin_email = "m01-g03-admin@example.test"
password = "Synthetic-G03-Password-2026!"
checks = 0


def request(method, path, body=None, token=None, idempotency_key=None):
    headers = {"Accept": "application/json"}
    data = None
    if body is not None:
        headers["Content-Type"] = "application/json"
        data = json.dumps(body).encode()
    if token:
        headers["Authorization"] = f"Bearer {token}"
    if idempotency_key:
        headers["Idempotency-Key"] = idempotency_key
    req = urllib.request.Request(base + path, data=data, headers=headers, method=method)
    try:
        with urllib.request.urlopen(req, timeout=10) as response:
            raw = response.read()
            if not raw:
                payload = None
            else:
                try:
                    payload = json.loads(raw)
                except json.JSONDecodeError:
                    payload = raw.decode()
            return response.status, payload
    except urllib.error.HTTPError as error:
        raw = error.read()
        try:
            payload = json.loads(raw) if raw else None
        except json.JSONDecodeError:
            payload = None
        return error.code, payload


def check(label, condition):
    global checks
    checks += 1
    if not condition:
        raise AssertionError(label)
    print(f"PASS {label}")


def register(email):
    return request("POST", "/api/auth/register", {"email": email, "password": password})


def login(email):
    status, payload = request("POST", "/api/auth/login", {"email": email, "password": password})
    check(f"login {email}", status == 200 and payload and payload.get("tokenType") == "Bearer")
    return payload["accessToken"]


def psql(sql):
    result = subprocess.run(
        ["psql", "-X", "-h", "localhost", "-d", database, "-v", "ON_ERROR_STOP=1", "-Atqc", sql],
        check=True, capture_output=True, text=True,
    )
    return result.stdout.strip()


status, _ = request("GET", "/healthz")
check("health is available without sign-in", status == 200)
status, openapi = request("GET", "/openapi/v1.json")
check("OpenAPI document is available", status == 200 and "paths" in openapi)
check("OpenAPI lists bearer authentication", "Bearer" in openapi.get("components", {}).get("securitySchemes", {}))
check("OpenAPI marks member routes protected", bool(openapi["paths"]["/api/submissions/{submissionId}"]["get"].get("security")))
check("OpenAPI keeps public map anonymous", not openapi["paths"]["/api/reports/map"]["get"].get("security"))

status, _ = register(owner_email)
check("member registration", status == 201)
status, _ = register(other_email)
check("second account registration", status == 201)
status, _ = register(admin_email)
check("admin test account registration", status == 201)
status, _ = register(owner_email.upper())
check("email uniqueness ignores case", status == 409)
status, _ = request("POST", "/api/auth/login", {"email": owner_email, "password": "wrong synthetic password"})
check("wrong password is rejected", status == 401)
hash_value = psql("SELECT password_hash FROM users WHERE email_normalized = 'M01-G03-OWNER@EXAMPLE.TEST'")
check("password is stored only as salted PBKDF2 hash", hash_value.startswith("pbkdf2-sha256$600000$") and password not in hash_value)

seed = subprocess.run(
    ["psql", "-X", "-h", "localhost", "-d", database, "-v", "ON_ERROR_STOP=1", "-f", str(fixture)],
    check=True, capture_output=True, text=True,
)
check("synthetic road/report/submission fixture seeded", seed.returncode == 0)

owner_token = login(owner_email)
other_token = login(other_email)
admin_token = login(admin_email)
submission_id = "10101010-1010-4010-8010-101010101010"
public_report_id = "40404040-4040-4040-8040-404040404040"
private_report_id = "50505050-5050-4050-8050-505050505050"
issue_id = "20202020-2020-4020-8020-202020202020"
second_issue_id = "30303030-3030-4030-8030-303030303030"

status, _ = request("GET", f"/api/submissions/{submission_id}")
check("submission details require sign-in", status == 401)
status, _ = request("GET", f"/api/submissions/{submission_id}", token=owner_token)
check("owner can read own submission", status == 200)
status, _ = request("GET", f"/api/submissions/{submission_id}", token=other_token)
check("another member cannot read submission", status == 404)
status, _ = request("GET", f"/api/submissions/{submission_id}", token=admin_token)
check("admin can read another user's submission", status == 200)

status, reports = request("GET", "/api/reports/map")
check("public map works without sign-in", status == 200)
check("public map includes approved report only", [row["id"] for row in reports] == [public_report_id])
status, _ = request("GET", f"/api/reports/{private_report_id}")
check("private report detail is hidden", status == 404)

observation_body = {
    "latitude": 41.0,
    "longitude": 29.0,
    "measuredAt": datetime.now(timezone.utc).isoformat(),
    "accuracyMeters": 3.0,
}
status, _ = request("POST", f"/api/road-issues/{issue_id}/observations", observation_body)
check("guest cannot write an observation", status == 401)
status, created = request("POST", f"/api/road-issues/{issue_id}/observations", observation_body, owner_token, "g03-observation-1")
check("signed-in member can write observation", status == 201 and created and created.get("id"))
status, replay = request("POST", f"/api/road-issues/{issue_id}/observations", observation_body, owner_token, "g03-observation-1")
check("same idempotency key returns same observation", status == 200 and replay["id"] == created["id"])
status, _ = request("POST", f"/api/road-issues/{second_issue_id}/observations", observation_body, owner_token, "g03-observation-1")
check("same key with different action conflicts", status == 409)
status, _ = request("POST", f"/api/road-issues/{issue_id}/observations", observation_body, other_token, "g03-observation-admin")
check("a second user gets one distinct observation", status == 201)
check("database contains exactly one owner observation", psql("SELECT count(*) FROM observations WHERE user_id = (SELECT id FROM users WHERE email_normalized='M01-G03-OWNER@EXAMPLE.TEST') AND road_issue_id='20202020-2020-4020-8020-202020202020'") == "1")

status, _ = request("GET", "/api/admin/users", token=owner_token)
check("user role cannot call admin route", status == 403)
status, users = request("GET", "/api/admin/users", token=admin_token)
check("admin role can call admin route", status == 200 and len(users) == 3)
status, _ = request("GET", "/api/admin/users")
check("guest cannot call admin route", status == 401)

print(f"RESULT {checks}/{checks}")
