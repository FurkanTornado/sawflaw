#!/usr/bin/env python3
"""Loopback-only fixture inference + visual similarity scoring server for G08 integration tests.

No real model weights or personal images are used. Allows test scripts to configure
per-submission detection fixtures (multi-box, tie-break, no-detection, low-confidence)
and per-submission visual similarity score fixtures (or simulated 503 unavailability).
"""

import json
import os
import sys
import threading
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

HOST = os.environ.get("G08_MOCK_HOST", "127.0.0.1")
PORT = int(os.environ.get("G08_MOCK_PORT", "5898"))
INTERNAL_TOKEN = os.environ.get("G08_INTERNAL_TOKEN", "g08-synthetic-internal-token")


class FixtureState:
    def __init__(self) -> None:
        self.lock = threading.Lock()
        self.analysis_scripts: dict[str, dict] = {}
        self.visual_scores: dict[str, dict[str, float]] = {}
        self.visual_score_status: int = 200
        self.visual_score_policy: str = "g08-fixture-visual-v1"
        self.visual_score_calls: list[dict] = []
        self.analysis_calls: list[dict] = []

    def configure(self, cfg: dict) -> None:
        with self.lock:
            if cfg.get("reset"):
                self.analysis_scripts = {}
                self.visual_scores = {}
                self.visual_score_status = 200
                self.visual_score_calls = []
                self.analysis_calls = []
            if "analysis" in cfg and isinstance(cfg["analysis"], dict):
                for sub_id, spec in cfg["analysis"].items():
                    self.analysis_scripts[str(sub_id).lower()] = spec
            if "visualScores" in cfg and isinstance(cfg["visualScores"], dict):
                for sub_id, score_map in cfg["visualScores"].items():
                    self.visual_scores[str(sub_id).lower()] = {
                        str(k).lower(): float(v) for k, v in score_map.items()
                    }
            if "visualScoreStatus" in cfg:
                self.visual_score_status = int(cfg["visualScoreStatus"])
            if "visualScorePolicy" in cfg:
                self.visual_score_policy = str(cfg["visualScorePolicy"])

    def analyze(self, req: dict) -> dict:
        sub_id = str(req.get("submissionId", "")).lower()
        with self.lock:
            self.analysis_calls.append({"submissionId": sub_id, "jobId": req.get("jobId"), "attempt": req.get("attempt")})
            spec = self.analysis_scripts.get(sub_id, {})

        outcome = spec.get("outcome", "detected")
        detections = spec.get("detections")
        if detections is None:
            if outcome == "detected":
                w = int(req.get("width", 64)) or 64
                h = int(req.get("height", 64)) or 64
                detections = [{
                    "detectionIndex": 0,
                    "confidence": 0.91,
                    "x": max(0.0, w / 2.0 - 10.0),
                    "y": max(0.0, h / 2.0 - 10.0),
                    "width": min(20.0, float(w)),
                    "height": min(20.0, float(h)),
                    "isPrimary": True,
                }]
            elif outcome == "low_confidence":
                detections = [{
                    "detectionIndex": 0,
                    "confidence": 0.22,
                    "x": 16.0,
                    "y": 16.0,
                    "width": 20.0,
                    "height": 20.0,
                    "isPrimary": True,
                }]
            else:
                detections = []

        return {
            "contractVersion": "g04-mock-v1",
            "isMock": True,
            "modelVersion": "fixture-g08-v1",
            "policyVersion": "fixture-g08-policy-v1",
            "outcome": outcome,
            "durationMs": 5,
            "detections": detections,
            "errorCode": spec.get("errorCode"),
            "coordinatesOriented": bool(spec.get("coordinatesOriented", False)),
        }

    def score_visual(self, req: dict) -> tuple[int, dict]:
        sub_id = str(req.get("submissionId", "")).lower()
        with self.lock:
            status = self.visual_score_status
            policy = self.visual_score_policy
            configured = self.visual_scores.get(sub_id, {})
            self.visual_score_calls.append({
                "submissionId": sub_id,
                "candidateCount": len(req.get("candidates", [])),
                "candidateIds": [str(c.get("roadIssueId", "")).lower() for c in req.get("candidates", [])],
            })
        if status != 200:
            return status, {"error": "fixture_visual_scorer_unavailable"}
        result_scores = {}
        for cand in req.get("candidates", []):
            cid = str(cand.get("roadIssueId", "")).lower()
            if cid in configured:
                result_scores[cid] = configured[cid]
        return 200, {"policyVersion": policy, "scores": result_scores}

    def stats(self) -> dict:
        with self.lock:
            return {
                "analysisCalls": list(self.analysis_calls),
                "visualScoreCalls": list(self.visual_score_calls),
            }


STATE = FixtureState()


class Handler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def log_message(self, fmt: str, *args) -> None:
        pass

    def _send(self, code: int, payload: dict) -> None:
        body = json.dumps(payload).encode("utf-8")
        self.send_response(code)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def _read_json(self) -> dict:
        length = int(self.headers.get("Content-Length", "0"))
        raw = self.rfile.read(length) if length > 0 else b"{}"
        return json.loads(raw.decode("utf-8")) if raw else {}

    def _authorized(self) -> bool:
        return not INTERNAL_TOKEN or self.headers.get("X-Internal-Token") == INTERNAL_TOKEN

    def do_GET(self) -> None:
        if self.path == "/healthz":
            self._send(200, {"status": "ok", "fixture": "g08"})
        elif self.path == "/_fixture/stats":
            self._send(200, STATE.stats())
        else:
            self._send(404, {"error": "not_found"})

    def do_POST(self) -> None:
        if self.path == "/_fixture/configure":
            STATE.configure(self._read_json())
            self._send(200, {"configured": True})
            return
        if not self._authorized():
            self._send(403, {"error": "invalid_internal_token"})
            return
        if self.path == "/internal/v1/analyze":
            self._send(200, STATE.analyze(self._read_json()))
        elif self.path == "/internal/v1/analyze/cancel":
            self._send(200, {"terminationConfirmed": True, "state": "cancelled"})
        elif self.path == "/internal/v1/visual-score":
            code, payload = STATE.score_visual(self._read_json())
            self._send(code, payload)
        else:
            self._send(404, {"error": "not_found"})


def main() -> None:
    server = ThreadingHTTPServer((HOST, PORT), Handler)
    sys.stdout.write(f"G08_FIXTURE_READY http://{HOST}:{PORT}\n")
    sys.stdout.flush()
    try:
        server.serve_forever()
    except KeyboardInterrupt:
        pass
    finally:
        server.server_close()


if __name__ == "__main__":
    main()
