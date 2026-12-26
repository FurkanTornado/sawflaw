from __future__ import annotations

import argparse
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import sys

import numpy as np
from PIL import Image, ImageOps


ROOT = Path(__file__).resolve().parents[3]
DATASET_DIR = ROOT / "dataset" / "sawflaw_v2"
INFERENCE_DIR = ROOT / "src" / "inference"
PREDICTION_COLLECTION_FLOOR = 0.01
sys.path.insert(0, str(INFERENCE_DIR))
from sawflaw_inference.process import analyze


def sha256(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as source:
        for block in iter(lambda: source.read(1024 * 1024), b""):
            digest.update(block)
    return digest.hexdigest()


def load_labels(path: Path, width: int, height: int) -> list[dict[str, float]]:
    if not path.exists():
        return []
    result = []
    for line in path.read_text(encoding="utf-8").splitlines():
        if not line.strip():
            continue
        class_id, cx, cy, box_width, box_height = map(float, line.split())
        result.append({
            "class": class_id,
            "x": (cx - box_width / 2) * width,
            "y": (cy - box_height / 2) * height,
            "width": box_width * width,
            "height": box_height * height,
        })
    return result


def iou(left: dict[str, float], right: dict[str, float]) -> float:
    x1 = max(left["x"], right["x"])
    y1 = max(left["y"], right["y"])
    x2 = min(left["x"] + left["width"], right["x"] + right["width"])
    y2 = min(left["y"] + left["height"], right["y"] + right["height"])
    intersection = max(0.0, x2 - x1) * max(0.0, y2 - y1)
    union = left["width"] * left["height"] + right["width"] * right["height"] - intersection
    return intersection / union if union > 0 else 0.0


def match_image(
    predictions: list[dict[str, float]], targets: list[dict[str, float]], threshold: float
) -> tuple[int, int, int, list[int], list[int], dict[int, int]]:
    unused = set(range(len(targets)))
    matched: list[int] = []
    matched_target_by_prediction: dict[int, int] = {}
    true_positives = 0
    for pred_index in sorted(range(len(predictions)), key=lambda i: (-predictions[i]["confidence"], i)):
        options = sorted(
            ((iou(predictions[pred_index], targets[target_index]), target_index) for target_index in unused),
            key=lambda item: (-item[0], item[1]),
        )
        if options and options[0][0] >= threshold:
            true_positives += 1
            unused.remove(options[0][1])
            matched.append(pred_index)
            matched_target_by_prediction[pred_index] = options[0][1]
    false_positives = len(predictions) - true_positives
    false_negatives = len(targets) - true_positives
    return true_positives, false_positives, false_negatives, matched, sorted(unused), matched_target_by_prediction


def counts(images: list[dict], confidence: float) -> dict[str, float | int]:
    tp = fp = fn = 0
    total_targets = 0
    for item in images:
        selected = [box for box in item["predictions"] if box["confidence"] >= confidence]
        item_tp, item_fp, item_fn, _, _, _ = match_image(selected, item["targets"], 0.50)
        tp += item_tp
        fp += item_fp
        fn += item_fn
        total_targets += len(item["targets"])
    return {
        "confidence": confidence,
        "tp": tp,
        "fp": fp,
        "fn": fn,
        "precision": tp / (tp + fp) if tp + fp else 0.0,
        "recall": tp / total_targets if total_targets else 0.0,
        "targets": total_targets,
    }


def ap_metrics(images: list[dict], confidence: float) -> dict[str, float]:
    from ultralytics.utils.metrics import ap_per_class

    tp_rows, confidences, prediction_classes, target_classes = [], [], [], []
    for item in images:
        predictions = [box for box in item["predictions"] if box["confidence"] >= confidence]
        targets = item["targets"]
        overlaps = np.asarray([[iou(prediction, target) for target in targets] for prediction in predictions])
        correct = np.zeros((len(predictions), 10), dtype=bool)
        for column, iou_threshold in enumerate(np.arange(0.50, 0.96, 0.05)):
            options = np.argwhere(overlaps >= iou_threshold)
            if options.size:
                options = options[np.argsort(-overlaps[options[:, 0], options[:, 1]], kind="stable")]
                options = options[np.unique(options[:, 0], return_index=True)[1]]
                options = options[np.argsort(-overlaps[options[:, 0], options[:, 1]], kind="stable")]
                options = options[np.unique(options[:, 1], return_index=True)[1]]
                correct[options[:, 0], column] = True
        tp_rows.extend(correct)
        confidences.extend(box["confidence"] for box in predictions)
        prediction_classes.extend(0 for _ in predictions)
        target_classes.extend(int(target["class"]) for target in targets)

    if not target_classes:
        return {"map50": 0.0, "map50_95": 0.0}
    matrix = np.asarray(tp_rows, dtype=bool).reshape((-1, 10))
    _, _, _, _, _, average_precision, _ = ap_per_class(
        matrix,
        np.asarray(confidences, dtype=float),
        np.asarray(prediction_classes, dtype=int),
        np.asarray(target_classes, dtype=int),
        plot=False,
        names={0: "pothole"},
    )[:7]
    return {
        "map50": float(average_precision[:, 0].mean()) if average_precision.size else 0.0,
        "map50_95": float(average_precision.mean()) if average_precision.size else 0.0,
    }


def image_rows(split: str, weights: Path, prediction_floor: float) -> list[dict]:
    manifest = json.loads((DATASET_DIR / "manifest.json").read_text(encoding="utf-8"))
    manifest_by_id = {item["id"]: item for item in manifest}
    paths = (DATASET_DIR / f"{split}.txt").read_text(encoding="utf-8").splitlines()
    rows = []
    for entry in paths:
        image_path = Path(entry)
        if not image_path.is_absolute():
            image_path = ROOT / image_path if (ROOT / image_path).is_file() else DATASET_DIR / image_path
        with Image.open(image_path) as source:
            oriented = ImageOps.exif_transpose(source)
            width, height = oriented.size
        label_path = DATASET_DIR / "labels" / (image_path.stem + ".txt")
        targets = load_labels(label_path, width, height)
        result = analyze({
            "mediaPath": str(image_path),
            "modelPath": str(weights),
            "confidenceThreshold": prediction_floor,
            "minimumConfidence": prediction_floor,
        })
        predictions = [{
            "confidence": box["confidence"],
            "x": box["x"],
            "y": box["y"],
            "width": box["width"],
            "height": box["height"],
        } for box in result["detections"]]
        manifest_item = manifest_by_id[image_path.stem]
        rows.append({
            "image": image_path.relative_to(ROOT).as_posix(),
            "category": manifest_item["category"] if not manifest_item["has_pothole"] else "pothole",
            "hasPothole": bool(manifest_item["has_pothole"]),
            "targets": targets,
            "predictions": predictions,
        })
    return rows


def summarize(images: list[dict], minimum_confidence: float, confidence_threshold: float) -> dict:
    selected_metrics = counts(images, confidence_threshold)
    floor_metrics = counts(images, minimum_confidence)
    # Keep the score range used for the original frozen test metric. The policy floor
    # controls low-confidence service outcomes, not which scores enter average precision.
    aps = ap_metrics(images, PREDICTION_COLLECTION_FLOOR)
    low_confidence = no_detection = detected = 0
    negative_alarm_counts: dict[str, dict[str, int | list[str]]] = {}
    per_image = []
    false_positive_images = []
    false_negative_images = []
    for item in images:
        floor_predictions = [p for p in item["predictions"] if p["confidence"] >= minimum_confidence]
        high_predictions = [p for p in item["predictions"] if p["confidence"] >= confidence_threshold]
        tp, fp, fn, matched, missed_targets, matched_target_by_prediction = match_image(
            high_predictions, item["targets"], 0.50
        )
        outcome = "detected" if high_predictions else "low_confidence" if floor_predictions else "no_detection"
        detected += outcome == "detected"
        low_confidence += outcome == "low_confidence"
        no_detection += outcome == "no_detection"
        row = {
            "image": item["image"],
            "category": item["category"],
            "hasPothole": item["hasPothole"],
            "targets": len(item["targets"]),
            "atMinimumConfidence": len(floor_predictions),
            "atConfidenceThreshold": len(high_predictions),
            "outcome": outcome,
            "tp_iou50": tp,
            "fp_iou50": fp,
            "fn_iou50": fn,
            "detections": [
                {
                    "index": index,
                    "confidence": prediction["confidence"],
                    "x": prediction["x"],
                    "y": prediction["y"],
                    "width": prediction["width"],
                    "height": prediction["height"],
                    "result": "TP" if index in matched else "FP",
                    "matchedTargetIndex": matched_target_by_prediction.get(index),
                }
                for index, prediction in enumerate(high_predictions)
            ],
            "missedTargets": [
                {"index": index, **item["targets"][index]} for index in missed_targets
            ],
        }
        per_image.append(row)
        if fp:
            false_positive_images.append(item["image"])
        if fn:
            false_negative_images.append(item["image"])
        if not item["hasPothole"]:
            category = item["category"]
            record = negative_alarm_counts.setdefault(category, {
                "images": [], "atMinimumConfidenceBoxes": 0, "atMinimumConfidenceImages": 0,
                "atConfidenceThresholdBoxes": 0, "atConfidenceThresholdImages": 0,
            })
            record["images"].append(item["image"])
            record["atMinimumConfidenceBoxes"] += len(floor_predictions)
            record["atMinimumConfidenceImages"] += bool(floor_predictions)
            record["atConfidenceThresholdBoxes"] += len(high_predictions)
            record["atConfidenceThresholdImages"] += bool(high_predictions)
    return {
        "minimumConfidence": minimum_confidence,
        "confidenceThreshold": confidence_threshold,
        "precision": selected_metrics["precision"],
        "recall": selected_metrics["recall"],
        "tp_iou50": selected_metrics["tp"],
        "fp_iou50": selected_metrics["fp"],
        "fn_iou50": selected_metrics["fn"],
        "targets": selected_metrics["targets"],
        "map50": aps["map50"],
        "map50_95": aps["map50_95"],
        "floorCounts": floor_metrics,
        "outcomes": {"detected": detected, "low_confidence": low_confidence, "no_detection": no_detection},
        "negativeFalseAlarms": negative_alarm_counts,
        "perImage": per_image,
        "falsePositiveImages": false_positive_images,
        "falseNegativeImages": false_negative_images,
    }


def choose_threshold(images: list[dict], base_confidence: float) -> tuple[float, list[dict]]:
    candidates = sorted({
        float(prediction["confidence"])
        for item in images
        for prediction in item["predictions"]
        if prediction["confidence"] >= base_confidence
    })
    candidates.append(1.0)
    table = [counts(images, threshold) for threshold in candidates]
    max_recall = max((item["recall"] for item in table), default=0.0)
    best = [item for item in table if abs(item["recall"] - max_recall) < 1e-12]
    choice = max(best, key=lambda item: (item["precision"], item["confidence"]))
    return float(choice["confidence"]), table


def choose_minimum(images: list[dict], confidence_threshold: float, base_confidence: float) -> tuple[float, list[dict]]:
    candidates = {base_confidence}
    candidates.update(
        float(prediction["confidence"])
        for item in images
        for prediction in item["predictions"]
        if base_confidence <= prediction["confidence"] < confidence_threshold
    )
    baseline_positive_images = sum(
        any(prediction["confidence"] >= confidence_threshold for prediction in item["predictions"])
        for item in images if item["hasPothole"]
    )
    table = []
    for floor in sorted(candidates):
        exposed_positives = sum(
            any(prediction["confidence"] >= floor for prediction in item["predictions"])
            for item in images if item["hasPothole"]
        )
        negative_low = sum(
            not any(prediction["confidence"] >= confidence_threshold for prediction in item["predictions"])
            and any(floor <= prediction["confidence"] < confidence_threshold for prediction in item["predictions"])
            for item in images if not item["hasPothole"]
        )
        table.append({"confidence": floor, "positiveImagesExposed": exposed_positives,
                      "negativeLowConfidenceImages": negative_low,
                      "eligible": exposed_positives >= baseline_positive_images and floor < confidence_threshold})
    eligible = [row for row in table if row["eligible"]]
    if not eligible:
        raise ValueError("No lower confidence floor satisfies the validation positive-image constraint.")
    choice = min(eligible, key=lambda row: (row["negativeLowConfidenceImages"], -row["confidence"]))
    return float(choice["confidence"]), table


def main() -> int:
    parser = argparse.ArgumentParser(description="Measure the frozen SawFlaw v2 detector through process.analyze.")
    parser.add_argument("--split", choices=("val", "test"), required=True)
    parser.add_argument("--weights", required=True, type=Path)
    parser.add_argument("--minimum-confidence", type=float, default=0.01,
                        help="For val, minimum confidence used to collect candidates. For test, freeze value.")
    parser.add_argument("--confidence-threshold", type=float,
                        help="Required for test. For val, it is selected from val if omitted.")
    parser.add_argument("--freeze", type=Path, help="Required for test; values are checked before inference.")
    parser.add_argument("--output", required=True, type=Path)
    args = parser.parse_args()

    weights = args.weights.resolve()
    if not weights.is_file():
        parser.error(f"Weights not found: {weights}")
    if args.output.exists():
        parser.error(f"Output already exists: {args.output}")
    weight_hash = sha256(weights)
    script_hash = sha256(Path(__file__).resolve())
    manifest_hash = sha256(DATASET_DIR / "manifest.json")
    if args.split == "test":
        if not args.freeze or not args.freeze.is_file() or args.confidence_threshold is None:
            parser.error("Test requires --freeze and --confidence-threshold.")
        frozen = json.loads(args.freeze.read_text(encoding="utf-8"))
        if frozen.get("weightSha256") != weight_hash or frozen.get("measurementScriptSha256") != script_hash:
            parser.error("Frozen weight or measurement-script SHA-256 does not match.")
        if frozen.get("manifestSha256") != manifest_hash:
            parser.error("Frozen dataset manifest SHA-256 does not match.")
        if frozen.get("minimumConfidence") != args.minimum_confidence or frozen.get("confidenceThreshold") != args.confidence_threshold:
            parser.error("Threshold arguments do not match the freeze record.")
    elif args.confidence_threshold is not None:
        parser.error("Val selects confidenceThreshold itself; do not pass a threshold.")

    settings_dir = args.output.resolve().parent / ".ultralytics_measure_settings"
    if settings_dir.exists():
        parser.error(f"Ultralytics temporary settings path exists: {settings_dir}")
    settings_dir.mkdir(parents=True)
    os.environ["YOLO_CONFIG_DIR"] = str(settings_dir)
    try:
        images = image_rows(args.split, weights, PREDICTION_COLLECTION_FLOOR)
    finally:
        import shutil
        shutil.rmtree(settings_dir, ignore_errors=True)

    extra = {}
    if args.split == "val":
        threshold, threshold_table = choose_threshold(images, args.minimum_confidence)
        minimum, minimum_table = choose_minimum(images, threshold, args.minimum_confidence)
        extra = {"thresholdSelectionTable": threshold_table, "minimumSelectionTable": minimum_table,
                 "selectionRule": "From 0.01 and validation prediction confidences below the frozen upper threshold, keep candidates whose number of pothole validation images with a prediction does not fall below the count at the upper threshold; among eligible candidates minimize pothole-free validation images classified low_confidence; break ties with the highest candidate. The selected floor remains below the upper threshold."}
        metrics = summarize(images, minimum, threshold)
    else:
        threshold = args.confidence_threshold
        metrics = summarize(images, args.minimum_confidence, threshold)

    output = {
        "measuredAtUtc": datetime.now(timezone.utc).isoformat(),
        "split": args.split,
        "weightPath": weights.name,
        "weightSha256": weight_hash,
        "manifestSha256": manifest_hash,
        "measurementScriptSha256": script_hash,
        "images": len(images),
        "metrics": metrics,
        **extra,
    }
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(output, indent=2) + "\n", encoding="utf-8")
    print(json.dumps({"split": args.split, "weightSha256": weight_hash,
                      "minimumConfidence": metrics["minimumConfidence"],
                      "confidenceThreshold": metrics["confidenceThreshold"],
                      "metrics": {key: metrics[key] for key in (
                          "precision", "recall", "tp_iou50", "fp_iou50", "fn_iou50",
                          "map50", "map50_95", "outcomes", "negativeFalseAlarms")}}, indent=2))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
