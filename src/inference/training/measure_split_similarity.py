#!/usr/bin/env python3
"""Measure scene similarity between all images of dataset/sawflaw_v2.

Every image is compared with every other image (and with its horizontally
flipped copy) without using the manifest group field. Two independent scores:

* ``ssim``: structural similarity of blurred 128x96 grayscale thumbnails.
* ``feat``: cosine similarity of globally pooled YOLO11s backbone features
  (layers 4, 6, 10). The weights are used only as a feature extractor; no
  detection head runs.

Group labels are read only afterwards, to check that pairs already known to
share a scene score above random pairs (calibration). Runs on CPU with a fixed
thread count so the same input always gives the same rounded scores.

Outputs (in --output): pairs.csv, summary.json and, with --sheets, side-by-side
contact sheets of the most similar cross-split pairs and of every val/test
image next to its nearest train image.
"""

from __future__ import annotations

import argparse
import csv
import itertools
import json
import os
import sys
import tempfile
from pathlib import Path
from typing import Any

import cv2
import numpy as np

REPO_ROOT = Path(__file__).resolve().parents[3]
DATASET_DIR = Path("dataset/sawflaw_v2")
WEIGHTS = Path("src/inference/weights/yolo11s.pt")
METRICS = ("ssim", "feat")
SPLIT_PAIRS = (("train", "val"), ("train", "test"), ("val", "test"))
FEATURE_LAYERS = (4, 6, 10)
DECIMALS = 4


def resolve(path: Path) -> Path:
    return path if path.is_absolute() else REPO_ROOT / path


def load_images(dataset_dir: Path, manifest: list[dict[str, Any]]) -> list[np.ndarray]:
    images = []
    for rec in manifest:
        img = cv2.imread(str(dataset_dir / rec["image"]), cv2.IMREAD_COLOR)
        if img is None:
            raise FileNotFoundError(dataset_dir / rec["image"])
        images.append(img)
    return images


def ssim_thumbnail(img: np.ndarray) -> np.ndarray:
    gray = cv2.cvtColor(img, cv2.COLOR_BGR2GRAY)
    small = cv2.resize(gray, (128, 96), interpolation=cv2.INTER_AREA).astype(np.float64)
    return cv2.GaussianBlur(small, (5, 5), 1.0)


def ssim(a: np.ndarray, b: np.ndarray) -> float:
    c1, c2 = (0.01 * 255) ** 2, (0.03 * 255) ** 2
    blur = lambda x: cv2.GaussianBlur(x, (11, 11), 1.5)  # noqa: E731
    mu_a, mu_b = blur(a), blur(b)
    var_a = blur(a * a) - mu_a * mu_a
    var_b = blur(b * b) - mu_b * mu_b
    cov = blur(a * b) - mu_a * mu_b
    num = (2 * mu_a * mu_b + c1) * (2 * cov + c2)
    den = (mu_a**2 + mu_b**2 + c1) * (var_a + var_b + c2)
    return float(np.mean(num / den))


def ssim_matrix(images: list[np.ndarray]) -> np.ndarray:
    thumbs = [ssim_thumbnail(img) for img in images]
    flipped = [t[:, ::-1].copy() for t in thumbs]
    n = len(images)
    mat = np.eye(n)
    for i, j in itertools.combinations(range(n), 2):
        mat[i, j] = mat[j, i] = max(ssim(thumbs[i], thumbs[j]), ssim(thumbs[i], flipped[j]))
    return mat


def feature_matrix(images: list[np.ndarray]) -> np.ndarray:
    import torch
    from ultralytics import YOLO

    torch.set_num_threads(4)
    torch.use_deterministic_algorithms(True)
    weights = resolve(WEIGHTS)
    if not weights.is_file():
        raise FileNotFoundError(weights)
    layers = YOLO(str(weights)).model.float().eval().model
    # Backbone layers 0..10 are strictly sequential (each takes the previous output).
    if any(layers[i].f != -1 for i in range(1, max(FEATURE_LAYERS) + 1)):
        raise RuntimeError("Unexpected YOLO11 backbone topology")

    def embed(img: np.ndarray) -> np.ndarray:
        rgb = cv2.cvtColor(cv2.resize(img, (640, 480), interpolation=cv2.INTER_AREA), cv2.COLOR_BGR2RGB)
        x = torch.from_numpy(rgb).permute(2, 0, 1).float().unsqueeze(0) / 255.0
        parts = []
        with torch.no_grad():
            for idx in range(max(FEATURE_LAYERS) + 1):
                x = layers[idx](x)
                if idx in FEATURE_LAYERS:
                    v = x.mean(dim=(2, 3)).squeeze(0).double().numpy()
                    parts.append(v / np.linalg.norm(v))
        v = np.concatenate(parts)
        return v / np.linalg.norm(v)

    plain = np.stack([embed(img) for img in images])
    flipped = np.stack([embed(img[:, ::-1].copy()) for img in images])
    mat = np.maximum(plain @ plain.T, plain @ flipped.T)
    mat = np.maximum(mat, mat.T)
    np.fill_diagonal(mat, 1.0)
    return mat


def calibration(manifest: list[dict[str, Any]], scores: dict[str, np.ndarray]) -> dict[str, Any]:
    """Compare known same-group pairs with pairs from different groups."""
    groups = [rec["group"] for rec in manifest]
    out: dict[str, Any] = {}
    for metric, mat in scores.items():
        same, diff = [], []
        for i, j in itertools.combinations(range(len(manifest)), 2):
            (same if groups[i] == groups[j] else diff).append(mat[i, j])
        same_a, diff_a = np.array(same), np.array(diff)
        auc = float(np.mean(same_a[:, None] > diff_a[None, :]) + 0.5 * np.mean(same_a[:, None] == diff_a[None, :]))
        out[metric] = {
            "same_group_pairs": len(same),
            "different_group_pairs": len(diff),
            "same_median": round(float(np.median(same_a)), DECIMALS),
            "different_median": round(float(np.median(diff_a)), DECIMALS),
            "same_median_percentile_among_different": round(float(np.mean(diff_a < np.median(same_a)) * 100), 1),
            "different_p95": round(float(np.percentile(diff_a, 95)), DECIMALS),
            "different_p99": round(float(np.percentile(diff_a, 99)), DECIMALS),
            "auc_same_vs_different": round(auc, DECIMALS),
        }
    return out


def rank_percentiles(mat: np.ndarray) -> np.ndarray:
    """Percentile of every pair score among all off-diagonal pairs (0-100)."""
    iu = np.triu_indices(len(mat), 1)
    values = np.sort(mat[iu])
    pct = np.searchsorted(values, mat, side="right") / len(values) * 100.0
    return pct


def write_pairs_csv(path: Path, manifest: list[dict[str, Any]], scores: dict[str, np.ndarray]) -> None:
    pct = {m: rank_percentiles(mat) for m, mat in scores.items()}
    with path.open("w", newline="", encoding="utf-8") as fh:
        writer = csv.writer(fh)
        writer.writerow(["a", "b", "split_a", "split_b", "orig_a", "orig_b", "ssim", "feat", "ssim_pct", "feat_pct"])
        for i, j in itertools.combinations(range(len(manifest)), 2):
            a, b = manifest[i], manifest[j]
            writer.writerow([
                a["id"], b["id"], a["split"], b["split"], a["original_image"], b["original_image"],
                f"{scores['ssim'][i, j]:.{DECIMALS}f}", f"{scores['feat'][i, j]:.{DECIMALS}f}",
                f"{pct['ssim'][i, j]:.2f}", f"{pct['feat'][i, j]:.2f}",
            ])


def top_cross_pairs(manifest: list[dict[str, Any]], mat: np.ndarray, split_a: str, split_b: str, k: int) -> list[tuple[int, int]]:
    idx_a = [i for i, r in enumerate(manifest) if r["split"] == split_a]
    idx_b = [i for i, r in enumerate(manifest) if r["split"] == split_b]
    pairs = sorted(((mat[i, j], i, j) for i in idx_a for j in idx_b), key=lambda t: (-round(t[0], DECIMALS), t[1], t[2]))
    return [(i, j) for _, i, j in pairs[:k]]


def nearest_train(manifest: list[dict[str, Any]], scores: dict[str, np.ndarray]) -> list[dict[str, Any]]:
    train = [i for i, r in enumerate(manifest) if r["split"] == "train"]
    rows = []
    for q, rec in enumerate(manifest):
        if rec["split"] == "train":
            continue
        row: dict[str, Any] = {"id": rec["id"], "split": rec["split"], "orig": rec["original_image"]}
        for metric, mat in scores.items():
            best = max(train, key=lambda t: (round(mat[q, t], DECIMALS), -t))
            row[f"{metric}_nearest"] = manifest[best]["id"]
            row[f"{metric}_score"] = round(float(mat[q, best]), DECIMALS)
        rows.append(row)
    return rows


def caption(img: np.ndarray, text: str) -> np.ndarray:
    out = img.copy()
    cv2.rectangle(out, (0, 0), (out.shape[1], 22), (0, 0, 0), -1)
    cv2.putText(out, text, (4, 16), cv2.FONT_HERSHEY_SIMPLEX, 0.45, (255, 255, 255), 1, cv2.LINE_AA)
    return out


def render_sheets(path_prefix: Path, manifest, images, pairs: list[tuple[int, int]], scores, per_sheet: int = 5) -> list[str]:
    thumb = lambda i: cv2.resize(images[i], (384, 288), interpolation=cv2.INTER_AREA)  # noqa: E731
    files = []
    for s in range(0, len(pairs), per_sheet):
        rows = []
        for n, (i, j) in enumerate(pairs[s:s + per_sheet], start=s + 1):
            a, b = manifest[i], manifest[j]
            label = f"#{n} ssim={scores['ssim'][i, j]:.3f} feat={scores['feat'][i, j]:.3f}"
            left = caption(thumb(i), f"{label} | {a['id']} {a['split']} {a['original_image'].split('/')[-1]}")
            right = caption(thumb(j), f"{b['id']} {b['split']} {b['original_image'].split('/')[-1]}")
            rows.append(np.hstack([left, np.full((288, 6, 3), 255, np.uint8), right]))
            rows.append(np.full((6, rows[-1].shape[1], 3), 255, np.uint8))
        name = f"{path_prefix.name}_{s // per_sheet + 1:02d}.jpg"
        cv2.imwrite(str(path_prefix.parent / name), np.vstack(rows), [cv2.IMWRITE_JPEG_QUALITY, 85])
        files.append(name)
    return files


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--dataset", type=Path, default=DATASET_DIR, help="Dataset dir (relative to repo root)")
    parser.add_argument("--output", type=Path, required=True, help="Output dir (relative to repo root)")
    parser.add_argument("--top", type=int, default=20, help="Most similar pairs per split pair and metric")
    parser.add_argument("--sheets", action="store_true", help="Also render side-by-side contact sheets")
    args = parser.parse_args()

    dataset_dir, out_dir = resolve(args.dataset), resolve(args.output)
    out_dir.mkdir(parents=True, exist_ok=True)
    manifest = json.loads((dataset_dir / "manifest.json").read_text(encoding="utf-8"))
    images = load_images(dataset_dir, manifest)
    scores = {"ssim": ssim_matrix(images), "feat": feature_matrix(images)}
    scores = {m: np.round(mat, DECIMALS) for m, mat in scores.items()}

    write_pairs_csv(out_dir / "pairs.csv", manifest, scores)
    top: dict[str, list[list[str]]] = {}
    review_pairs: list[tuple[int, int]] = []
    for split_a, split_b in SPLIT_PAIRS:
        for metric in METRICS:
            pairs = top_cross_pairs(manifest, scores[metric], split_a, split_b, args.top)
            top[f"{split_a}-{split_b}:{metric}"] = [[manifest[i]["id"], manifest[j]["id"]] for i, j in pairs]
            review_pairs += [p for p in pairs if p not in review_pairs]
    nearest = nearest_train(manifest, scores)
    summary = {
        "images": len(manifest),
        "pairs": len(manifest) * (len(manifest) - 1) // 2,
        "calibration": calibration(manifest, scores),
        "top_cross_split": top,
        "review_pairs": len(review_pairs),
        "nearest_train": nearest,
    }

    if args.sheets:
        summary["sheets_top"] = render_sheets(out_dir / "top_pairs", manifest, images, review_pairs, scores)
        idx = {r["id"]: k for k, r in enumerate(manifest)}
        nn_pairs = []
        for row in nearest:
            for metric in METRICS:
                pair = (idx[row["id"]], idx[row[f"{metric}_nearest"]])
                if pair not in nn_pairs:
                    nn_pairs.append(pair)
        summary["sheets_nearest"] = render_sheets(out_dir / "nearest_train", manifest, images, nn_pairs, scores)

    (out_dir / "summary.json").write_text(json.dumps(summary, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(json.dumps(summary["calibration"], indent=2))
    print(f"review pairs: {len(review_pairs)}")
    return 0


if __name__ == "__main__":
    os.environ.setdefault("YOLO_VERBOSE", "False")
    # Keep the user's global Ultralytics settings untouched.
    os.environ.setdefault("YOLO_CONFIG_DIR", tempfile.mkdtemp(prefix="sawflaw_yolo_cfg_"))
    sys.exit(main())
