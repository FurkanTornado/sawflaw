from __future__ import annotations

import asyncio
import base64
import hashlib
import json
import logging
import os
import signal
import sys
import tempfile
import time
from collections import OrderedDict
from collections.abc import AsyncIterator
from contextlib import asynccontextmanager
from dataclasses import dataclass, field
from pathlib import Path, PurePosixPath
from typing import Any
from uuid import UUID

from fastapi import FastAPI, Header
from fastapi.responses import JSONResponse
from pydantic import BaseModel, ConfigDict, Field

logger = logging.getLogger("uvicorn.error")


def _camel_case(name: str) -> str:
    head, *tail = name.split("_")
    return head + "".join(part.capitalize() for part in tail)


class InferenceRequest(BaseModel):
    model_config = ConfigDict(alias_generator=_camel_case, populate_by_name=True)

    contract_version: str = Field(min_length=1)
    job_id: UUID
    submission_id: UUID
    media_asset_id: UUID
    media_version: int = Field(ge=1)
    attempt: int = Field(ge=1)
    execution_timeout_ms: int = Field(gt=0)
    storage_key: str = Field(min_length=1)
    content_type: str = Field(min_length=1)
    sha256: str = Field(pattern=r"^[0-9a-fA-F]{64}$")
    byte_length: int = Field(gt=0)
    width: int = Field(gt=0)
    height: int = Field(gt=0)


class CancellationRequest(BaseModel):
    model_config = ConfigDict(alias_generator=_camel_case, populate_by_name=True)

    job_id: UUID
    attempt: int = Field(ge=1)


SERVICE_DIR = Path(__file__).resolve().parents[1]
MODEL_PATH = Path(os.environ.get(
    "SAWFLAW_MODEL_PATH", str(SERVICE_DIR / "weights" / "sawflaw_yolo11s_m01_w03_g07_p01_v1.pt")
)).expanduser().resolve()
MEDIA_ROOT = Path(os.environ.get("SAWFLAW_MEDIA_ROOT", "/var/lib/sawflaw/media")).expanduser().resolve()
MODEL_VERSION = os.environ.get(
    "SAWFLAW_MODEL_VERSION", "sawflaw-yolo11s-sawflawv2-g07p01-20261226-v1"
).strip()
CONTRACT_VERSION = os.environ.get("SAWFLAW_CONTRACT_VERSION", "g04-mock-v1").strip()
CONFIDENCE_THRESHOLD = float(os.environ.get("SAWFLAW_CONFIDENCE_THRESHOLD", "0.1454356163740158"))
MINIMUM_CONFIDENCE = float(os.environ.get("SAWFLAW_MINIMUM_CONFIDENCE", "0.13630038499832153"))
POLICY_VERSION = os.environ.get(
    "SAWFLAW_POLICY_VERSION",
    f"provisional-sawflawv2-g07p01-val-conf-{CONFIDENCE_THRESHOLD:.7f}-min-{MINIMUM_CONFIDENCE:.17g}-v2",
).strip()
INTERNAL_TOKEN = os.environ.get("SAWFLAW_INTERNAL_TOKEN", "")

if not 0.0 <= CONFIDENCE_THRESHOLD <= 1.0:
    raise ValueError("SAWFLAW_CONFIDENCE_THRESHOLD must be between 0 and 1.")
if not 0.0 < MINIMUM_CONFIDENCE <= CONFIDENCE_THRESHOLD:
    raise ValueError("SAWFLAW_MINIMUM_CONFIDENCE must be above 0 and not exceed the confidence threshold.")
if not MODEL_VERSION or not CONTRACT_VERSION or not POLICY_VERSION:
    raise ValueError("Model, contract, and policy versions must not be empty.")


@dataclass
class AnalysisOperation:
    key: tuple[str, int]
    request: InferenceRequest
    started_at: float = field(default_factory=time.monotonic)
    process: asyncio.subprocess.Process | None = None
    process_ready: asyncio.Event = field(default_factory=asyncio.Event)
    finish_lock: asyncio.Lock = field(default_factory=asyncio.Lock)
    cancel_requested: bool = False
    terminal_state: str | None = None


class SingleSlot:
    def __init__(self) -> None:
        self._lock = asyncio.Lock()
        self._active: AnalysisOperation | None = None
        self._terminal: OrderedDict[tuple[str, int], str] = OrderedDict()

    async def reserve(self, request: InferenceRequest) -> tuple[AnalysisOperation | None, str | None]:
        key = (str(request.job_id), request.attempt)
        async with self._lock:
            if key in self._terminal:
                return None, "duplicate_analysis_attempt"
            if self._active is not None:
                return None, "analysis_busy"
            operation = AnalysisOperation(key=key, request=request)
            self._active = operation
            return operation, None

    async def finish(self, operation: AnalysisOperation, state: str) -> None:
        async with self._lock:
            operation.terminal_state = state
            self._terminal[operation.key] = state
            self._terminal.move_to_end(operation.key)
            while len(self._terminal) > 256:
                self._terminal.popitem(last=False)
            if self._active is operation:
                self._active = None

    async def find(self, key: tuple[str, int]) -> tuple[AnalysisOperation | None, str | None]:
        async with self._lock:
            if self._active is not None and self._active.key == key:
                return self._active, None
            return None, self._terminal.get(key)


WARM_UP_TIMEOUT_SECONDS = 180.0
BLANK_PNG = base64.b64decode(
    "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAAAAAA6fptVAAAACklEQVR4nGNoAAAAggCBd81ytgAAAABJRU5ErkJggg=="
)


async def _warm_up(app: FastAPI) -> None:
    """Run one blank analysis so a fresh container reads the model libraries from disk early.

    Requests are served meanwhile. A failure is only logged: real analyses report their own errors.
    """
    process: asyncio.subprocess.Process | None = None
    try:
        with tempfile.TemporaryDirectory(prefix="sawflaw-warm-up-") as directory:
            blank = Path(directory) / "blank.png"
            blank.write_bytes(BLANK_PNG)
            process = await asyncio.create_subprocess_exec(
                sys.executable, "-m", "sawflaw_inference.process",
                cwd=str(SERVICE_DIR),
                stdin=asyncio.subprocess.PIPE,
                stdout=asyncio.subprocess.DEVNULL,
                stderr=asyncio.subprocess.DEVNULL,
            )
            await asyncio.wait_for(process.communicate(_process_payload(blank)), WARM_UP_TIMEOUT_SECONDS)
            if process.returncode != 0:
                logger.warning("Warm-up analysis exited with code %s", process.returncode)
    except Exception:
        logger.warning("Warm-up analysis failed", exc_info=True)
    finally:
        if process is not None and process.returncode is None:
            process.kill()
            await process.wait()
        app.state.warm = True


@asynccontextmanager
async def _lifespan(app: FastAPI) -> AsyncIterator[None]:
    task = asyncio.create_task(_warm_up(app))
    try:
        yield
    finally:
        task.cancel()
        await asyncio.gather(task, return_exceptions=True)


slot = SingleSlot()
app = FastAPI(title="SawFlaw Inference", lifespan=_lifespan)
app.state.warm = False


def _process_payload(media_path: Path) -> bytes:
    return json.dumps({
        "mediaPath": str(media_path),
        "modelPath": str(MODEL_PATH),
        "modelVersion": MODEL_VERSION,
        "confidenceThreshold": CONFIDENCE_THRESHOLD,
        "minimumConfidence": MINIMUM_CONFIDENCE,
    }).encode("utf-8")


def _auth_error(token: str | None) -> JSONResponse | None:
    if INTERNAL_TOKEN and token != INTERNAL_TOKEN:
        return JSONResponse(status_code=403, content={"error": "invalid_internal_token"})
    return None


def _resolve_media_path(storage_key: str) -> Path | None:
    key = PurePosixPath(storage_key)
    if (key.is_absolute() or not key.parts or key.parts[0] != "private"
            or ".." in key.parts or "\\" in storage_key):
        return None
    root = MEDIA_ROOT.resolve()
    private_root = (root / "private").resolve()
    target = (root.joinpath(*key.parts)).resolve()
    try:
        target.relative_to(private_root)
    except ValueError:
        return None
    return target


def _validate_media(request: InferenceRequest) -> tuple[Path | None, str | None]:
    path = _resolve_media_path(request.storage_key)
    if path is None:
        return None, "invalid_storage_key"
    try:
        if not path.is_file():
            return None, "media_missing"
        digest = hashlib.sha256()
        byte_length = 0
        with path.open("rb") as media:
            for block in iter(lambda: media.read(1024 * 1024), b""):
                byte_length += len(block)
                digest.update(block)
    except OSError:
        return None, "media_unavailable"
    if byte_length != request.byte_length or digest.hexdigest().lower() != request.sha256.lower():
        return None, "media_integrity_mismatch"
    if request.content_type.lower() not in {"image/jpeg", "image/png", "image/webp"}:
        return None, "unsupported_media_type"
    return path, None


async def _set_terminal(operation: AnalysisOperation, state: str) -> None:
    await slot.finish(operation, state)


async def _confirm_later(operation: AnalysisOperation, intended_state: str) -> None:
    process = operation.process
    if process is None:
        return
    await process.wait()
    async with operation.finish_lock:
        if operation.terminal_state is None:
            await _set_terminal(operation, intended_state)


async def _terminate(operation: AnalysisOperation, state: str) -> tuple[bool, str]:
    if operation.process is None:
        operation.cancel_requested = True
        await operation.process_ready.wait()
    async with operation.finish_lock:
        if operation.terminal_state is not None:
            return True, operation.terminal_state
        process = operation.process
        if process is None:
            return False, "process_unavailable"
        if process.returncode is not None:
            actual_state = "completed" if process.returncode == 0 else state
            await _set_terminal(operation, actual_state)
            return True, actual_state
        try:
            if os.name == "posix":
                os.killpg(process.pid, signal.SIGKILL)
            else:
                process.kill()
        except ProcessLookupError:
            pass
        try:
            await asyncio.wait_for(
                asyncio.shield(process.wait()),
                timeout=operation.request.execution_timeout_ms / 1000.0,
            )
        except asyncio.TimeoutError:
            asyncio.create_task(_confirm_later(operation, state))
            return False, "termination_unconfirmed"
        await _set_terminal(operation, state)
        return True, state


def _error(status: int, code: str) -> JSONResponse:
    return JSONResponse(status_code=status, content={"error": code, "isMock": False})


def _discard_child_output(task: asyncio.Task[Any]) -> None:
    try:
        task.result()
    except BaseException:
        pass


@app.get("/healthz")
def health() -> dict[str, str | bool]:
    return {
        "status": "ok",
        "isMock": False,
        "warm": app.state.warm,
        "contractVersion": CONTRACT_VERSION,
        "modelVersion": MODEL_VERSION,
    }


@app.post("/internal/v1/analyze")
async def analyze(
    request: InferenceRequest,
    x_internal_token: str | None = Header(default=None, alias="X-Internal-Token"),
    x_correlation_id: str | None = Header(default=None, alias="X-Correlation-Id"),
) -> Any:
    auth = _auth_error(x_internal_token)
    if auth is not None:
        return auth
    if x_correlation_id and x_correlation_id.lower() != request.job_id.hex:
        return _error(400, "invalid_correlation_id")
    if request.contract_version != CONTRACT_VERSION:
        return _error(400, "unsupported_contract_version")
    path, media_error = _validate_media(request)
    if media_error:
        return _error(422, media_error)
    if path is None:
        return _error(422, "media_unavailable")

    operation, reservation_error = await slot.reserve(request)
    if reservation_error:
        return _error(503, reservation_error)
    assert operation is not None

    payload = _process_payload(path)
    spawn_task = asyncio.create_task(asyncio.create_subprocess_exec(
        sys.executable,
        "-m",
        "sawflaw_inference.process",
        cwd=str(SERVICE_DIR),
        stdin=asyncio.subprocess.PIPE,
        stdout=asyncio.subprocess.PIPE,
        stderr=asyncio.subprocess.DEVNULL,
        start_new_session=(os.name == "posix"),
    ))
    try:
        try:
            operation.process = await asyncio.shield(spawn_task)
        except asyncio.CancelledError:
            try:
                try:
                    operation.process = await spawn_task
                except Exception:
                    await _set_terminal(operation, "failed")
                    raise
            finally:
                operation.process_ready.set()
            await _terminate(operation, "cancelled")
            raise
        except Exception:
            operation.process_ready.set()
            await _set_terminal(operation, "failed")
            return _error(503, "inference_process_unavailable")

        operation.process_ready.set()
        if operation.cancel_requested:
            confirmed, state = await _terminate(operation, "cancelled")
            return _error(503 if confirmed else 504, "analysis_cancelled" if confirmed else "termination_unconfirmed")

        process = operation.process
        assert process is not None
        output_task = asyncio.create_task(process.communicate(payload))
        remaining = request.execution_timeout_ms / 1000.0 - (time.monotonic() - operation.started_at)
        try:
            stdout, _ = await asyncio.wait_for(asyncio.shield(output_task), timeout=max(0.001, remaining))
        except asyncio.TimeoutError:
            confirmed, _ = await _terminate(operation, "service_deadline")
            if confirmed and not output_task.done():
                await asyncio.shield(output_task)
            elif not confirmed:
                output_task.add_done_callback(_discard_child_output)
            return _error(504 if confirmed else 503, "analysis_execution_timeout" if confirmed else "termination_unconfirmed")
        except asyncio.CancelledError:
            confirmed, _ = await _terminate(operation, "cancelled")
            if confirmed and not output_task.done():
                await asyncio.shield(output_task)
            elif not confirmed:
                output_task.add_done_callback(_discard_child_output)
            raise
        except Exception:
            confirmed, _ = await _terminate(operation, "failed")
            if not confirmed:
                output_task.add_done_callback(_discard_child_output)
                return _error(503, "termination_unconfirmed")
            return _error(503, "inference_failed")

        if operation.terminal_state == "cancelled":
            return _error(503, "analysis_cancelled")
        if process.returncode != 0:
            await _set_terminal(operation, "failed")
            return _error(503, "inference_failed")
        await _set_terminal(operation, "completed")
        try:
            result = json.loads(stdout)
        except (json.JSONDecodeError, UnicodeDecodeError):
            return _error(503, "inference_invalid_output")
        result["contractVersion"] = CONTRACT_VERSION
        result["isMock"] = False
        result["modelVersion"] = MODEL_VERSION
        result["policyVersion"] = POLICY_VERSION
        result["durationMs"] = max(0, int((time.monotonic() - operation.started_at) * 1000))
        result["coordinatesOriented"] = True
        return result
    finally:
        operation.process_ready.set()


@app.post("/internal/v1/analyze/cancel")
async def cancel(
    request: CancellationRequest,
    x_internal_token: str | None = Header(default=None, alias="X-Internal-Token"),
    x_correlation_id: str | None = Header(default=None, alias="X-Correlation-Id"),
):
    auth = _auth_error(x_internal_token)
    if auth is not None:
        return auth
    if x_correlation_id and x_correlation_id.lower() != request.job_id.hex:
        return _error(400, "invalid_correlation_id")

    key = (str(request.job_id), request.attempt)
    operation, terminal_state = await slot.find(key)
    if operation is None:
        if terminal_state is None:
            return {"terminationConfirmed": False, "state": "not_found"}
        return {"terminationConfirmed": True, "state": terminal_state}
    confirmed, state = await _terminate(operation, "cancelled")
    return {"terminationConfirmed": confirmed, "state": state}
