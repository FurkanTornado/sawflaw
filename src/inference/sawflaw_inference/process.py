from __future__ import annotations

import json
import sys
from pathlib import Path
from typing import Any


def _invalid_image() -> dict[str, Any]:
    return {"outcome": "invalid_quality", "detections": [], "errorCode": "invalid_image"}


def analyze(payload: dict[str, Any]) -> dict[str, Any]:
    import cv2
    import numpy as np
    from PIL import Image, ImageOps, UnidentifiedImageError
    from ultralytics import YOLO

    media_path = Path(payload["mediaPath"])
    try:
        with Image.open(media_path) as image:
            oriented = ImageOps.exif_transpose(image)
            oriented.load()
            rgb = np.asarray(oriented.convert("RGB"))
    except (OSError, ValueError, UnidentifiedImageError):
        return _invalid_image()

    image_height, image_width = rgb.shape[:2]
    if image_width < 1 or image_height < 1:
        return _invalid_image()

    bgr = cv2.cvtColor(rgb, cv2.COLOR_RGB2BGR)
    model = YOLO(payload["modelPath"])
    # Boxes below the floor are noise, not a weak pothole: they must end as no_detection.
    predictions = model.predict(source=bgr, conf=float(payload["minimumConfidence"]), verbose=False)
    boxes = predictions[0].boxes
    candidates: list[dict[str, float]] = []
    if boxes is not None:
        for box in boxes:
            confidence = float(box.conf[0].item())
            if not 0.0 <= confidence <= 1.0:
                continue
            x1, y1, x2, y2 = (float(value) for value in box.xyxy[0].tolist())
            x1 = min(max(0.0, x1), float(image_width))
            y1 = min(max(0.0, y1), float(image_height))
            x2 = min(max(0.0, x2), float(image_width))
            y2 = min(max(0.0, y2), float(image_height))
            if x2 <= x1 or y2 <= y1:
                continue
            candidates.append({
                "confidence": confidence,
                "x": x1,
                "y": y1,
                "width": x2 - x1,
                "height": y2 - y1,
            })

    candidates.sort(key=lambda detection: (
        -detection["confidence"], detection["x"], detection["y"],
        detection["width"], detection["height"],
    ))
    threshold = float(payload["confidenceThreshold"])
    accepted = [detection for detection in candidates if detection["confidence"] >= threshold]
    if accepted:
        selected = accepted
        outcome = "detected"
    elif candidates:
        selected = candidates[:1]
        outcome = "low_confidence"
    else:
        selected = []
        outcome = "no_detection"

    image_center_x = image_width / 2.0
    image_center_y = image_height / 2.0
    primary_index = min(
        range(len(selected)),
        key=lambda index: (
            (selected[index]["x"] + selected[index]["width"] / 2.0 - image_center_x) ** 2
            + (selected[index]["y"] + selected[index]["height"] / 2.0 - image_center_y) ** 2,
            -selected[index]["confidence"], selected[index]["x"], selected[index]["y"],
        ),
    ) if selected else -1

    return {
        "outcome": outcome,
        "detections": [
            {
                "detectionIndex": index,
                "confidence": detection["confidence"],
                "x": detection["x"],
                "y": detection["y"],
                "width": detection["width"],
                "height": detection["height"],
                "isPrimary": index == primary_index,
            }
            for index, detection in enumerate(selected)
        ],
        "errorCode": None,
    }


def main() -> int:
    try:
        payload = json.load(sys.stdin)
        result = analyze(payload)
    except Exception as error:
        print(f"inference process failed: {type(error).__name__}: {error}", file=sys.stderr)
        return 2
    sys.stdout.write(json.dumps(result, separators=(",", ":")))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
