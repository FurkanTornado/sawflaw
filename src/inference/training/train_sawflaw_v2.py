from __future__ import annotations

import argparse
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import platform
import shutil
import time


ROOT = Path(__file__).resolve().parents[3]
RUNS_DIR = ROOT / "dataset" / "runs"


def sha256(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as source:
        for block in iter(lambda: source.read(1024 * 1024), b""):
            digest.update(block)
    return digest.hexdigest()


def main() -> int:
    parser = argparse.ArgumentParser(description="Fine-tune SawFlaw v2 with the frozen G05 protocol.")
    parser.add_argument("--name", help="New directory name under dataset/runs (must not already exist).")
    args = parser.parse_args()

    name = args.name or "m01_w03_g07_p01_" + datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%SZ")
    run_dir = RUNS_DIR / name
    if run_dir.exists():
        parser.error(f"Run directory already exists: {run_dir.relative_to(ROOT)}")
    RUNS_DIR.mkdir(parents=True, exist_ok=True)
    run_dir.mkdir()
    config_dir = run_dir / ".ultralytics_config"
    config_dir.mkdir()
    os.environ["YOLO_CONFIG_DIR"] = str(config_dir)
    os.chdir(ROOT)

    started = time.monotonic()
    started_at = datetime.now(timezone.utc).isoformat()
    try:
        import torch
        import ultralytics
        from ultralytics import YOLO

        if not torch.backends.mps.is_available():
            raise RuntimeError("Frozen protocol requires device=mps, but MPS is unavailable.")

        source_model = ROOT / "src" / "inference" / "weights" / "yolo11s.pt"
        if not source_model.is_file():
            raise FileNotFoundError(source_model)

        model = YOLO("src/inference/weights/yolo11s.pt")
        model.train(
            data="dataset/sawflaw_v2/data.yaml",
            split="val",
            single_cls=True,
            imgsz=640,
            epochs=100,
            patience=30,
            batch=8,
            seed=0,
            deterministic=True,
            device="mps",
            workers=0,
            amp=False,
            project=str(RUNS_DIR),
            name=name,
            exist_ok=True,
            save=True,
            plots=True,
            val=True,
        )
        best = run_dir / "weights" / "best.pt"
        if not best.is_file():
            raise FileNotFoundError(f"Ultralytics did not create {best.relative_to(ROOT)}")

        metadata = {
            "run": name,
            "startedAtUtc": started_at,
            "finishedAtUtc": datetime.now(timezone.utc).isoformat(),
            "elapsedSeconds": round(time.monotonic() - started, 3),
            "sourceModel": "src/inference/weights/yolo11s.pt",
            "sourceModelSha256": sha256(source_model),
            "bestModel": str(best.relative_to(ROOT)),
            "bestModelSha256": sha256(best),
            "dataset": "dataset/sawflaw_v2/data.yaml",
            "device": "mps",
            "python": platform.python_version(),
            "torch": torch.__version__,
            "ultralytics": ultralytics.__version__,
            "settings": {
                "single_cls": True,
                "imgsz": 640,
                "epochs": 100,
                "patience": 30,
                "batch": 8,
                "seed": 0,
                "deterministic": True,
                "device": "mps",
                "workers": 0,
                "amp": False,
                "augmentation": "Ultralytics defaults; applied to train only",
                "validation": "Ultralytics train-time validation on val split",
            },
        }
        (run_dir / "sawflaw_run_metadata.json").write_text(
            json.dumps(metadata, indent=2) + "\n", encoding="utf-8"
        )
        print(json.dumps(metadata, indent=2))
        return 0
    finally:
        shutil.rmtree(config_dir, ignore_errors=True)


if __name__ == "__main__":
    raise SystemExit(main())
