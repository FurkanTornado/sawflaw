#!/usr/bin/env python3
"""Build and validate the reproducible SawFlaw v2 dataset (dataset/sawflaw_v2).

Merges the existing 100 synthetic images (dataset/sawflaw_100) and the 25
pothole-free synthetic hard-negative images (dataset/SawFlaw_Negatif_25) into a
uniform 1152x864 RGB JPEG dataset with deterministic, group-disjoint
train/val/test splits.

All paths are resolved relative to the repository root so the script contains
no machine-specific absolute paths. Runs single-threaded to avoid saturating
shared CPU resources.
"""

from __future__ import annotations

import argparse
import collections
import hashlib
import json
import math
import random
import shutil
import sys
from pathlib import Path
from typing import Any

from PIL import Image, ImageOps

TARGET_SIZE = (1152, 864)
TARGET_FORMAT = "JPEG"
JPEG_QUALITY = 92
JPEG_SUBSAMPLING = 2  # 4:2:0
DEFAULT_SEED = 42
SCRIPT_VERSION = "sawflaw_v2_prepare_v1"

# Explicit scene/template groups derived from perceptual similarity scans
# (dHash/aHash/pHash, mean-centered Pearson correlation, top-25% crop
# correlation, MAE, HSV histogram, ORB) and manual visual verification
# (including M01-W01-G02-P02 F02 pairs). Every group stays strictly inside a
# single split.
OLD_GROUPS: dict[str, str] = {
    # SawFlaw_synthetic_50 scene template groups (6-8 images each)
    **{f"{i:03d}": "g_s50_sehir_gunduz" for i in (1, 2, 10, 18, 26, 34, 42, 50)},
    **{f"{i:03d}": "g_s50_ana_yol_gunduz" for i in (3, 11, 19, 27, 35, 43)},
    **{f"{i:03d}": "g_s50_highway_day" for i in (5, 13, 21, 29, 37, 45, 54)},
    **{f"{i:03d}": "g_s50_sehir_gece" for i in (6, 14, 22, 30, 38, 46)},
    # Merged kirsal_gunduz (004..044) and kirsal_alacakaranlik (008..048) after
    # G05-P03 independent similarity scan showed cross-group scores matching or
    # exceeding within-group scores (feat med 0.9817 max 0.9907, ssim med 0.5292
    # max 0.6058) and visually matching narrow rural road compositions.
    **{f"{i:03d}": "g_s50_kirsal" for i in (4, 8, 12, 16, 20, 24, 28, 32, 36, 40, 44, 48)},
    # Rural/main night cluster merged to cover P02 F02 pairs:
    # 025-063, 031-049, 017-033, 049-063, 009-033, 039-063, 015-049, 017-063,
    # plus 007-033 and flipped-template similarity with 094.
    **{
        f"{i:03d}": "g_rural_main_night"
        for i in (7, 9, 15, 17, 23, 25, 31, 33, 39, 41, 47, 49, 63, 94)
    },
    # SawFlaw_Synthetic_25 sunset mountain highway pair
    "059": "g_sunset_highway",
    "070": "g_sunset_highway",
}

NEG_GROUPS: dict[str, str] = {
    # Shared Turkish residential street template (curb, sidewalk, wall, utility
    # box, parked dark car wheel) verified visually across lighting/conditions.
    **{f"{i:03d}": "g_neg_mahalle_street" for i in (1, 2, 4, 6, 8, 9, 10, 15, 16, 18)},
    # Shared parking lot template (white lines + dark stain)
    "013": "g_neg_parking_lot",
    "021": "g_neg_parking_lot",
    # Shared rural road edge template (weeds/dirt shoulder)
    **{f"{i:03d}": "g_neg_rural_edge" for i in (7, 11, 19, 25)},
}

# Groups pinned to train so large recurring synthetic templates are learned
# during training while val and test evaluate on unseen scene templates.
PIN_TO_TRAIN_GROUPS = frozenset(
    {
        "g_rural_main_night",
        "g_neg_mahalle_street",
        "g_s50_sehir_gunduz",
        "g_s50_kirsal",
        "g_s50_highway_day",
        "g_s50_sehir_gece",
    }
)

QA_NOTES: dict[str, str] = {
    "old:035": "source 1447x1087 (1px off 1448x1086); resized to 1152x864",
    "old:078": "large shallow fractured depression; single box retained",
    "old:083": "box touches right/bottom image border (valid)",
    "old:091": "one pothole partially filled with autumn leaves (valid)",
    "neg:013": "manifest category is 'su'; visually resembles dark oil/wet stain (no pothole)",
}

OLD_CATEGORY_BY_STEM: dict[str, str] = {
    "096": "yama",
    "097": "rogar",
    "098": "golge",
    "099": "su",
    "100": "duz_yol",
}


def sha256_file(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as fh:
        for chunk in iter(lambda: fh.read(65536), b""):
            digest.update(chunk)
    return digest.hexdigest()


def parse_and_validate_label(label_path: Path) -> list[tuple[int, float, float, float, float]]:
    if not label_path.is_file():
        raise ValueError(f"Missing label file: {label_path}")
    boxes: list[tuple[int, float, float, float, float]] = []
    for line_no, raw in enumerate(label_path.read_text(encoding="utf-8").splitlines(), start=1):
        line = raw.strip()
        if not line:
            continue
        parts = line.split()
        if len(parts) != 5:
            raise ValueError(f"Invalid label format at {label_path}:{line_no}: {raw!r}")
        cls_raw, xc_raw, yc_raw, w_raw, h_raw = parts
        try:
            cls_id = int(cls_raw)
            if str(cls_id) != cls_raw and float(cls_raw) != float(cls_id):
                raise ValueError("non-integer class id")
            xc, yc, bw, bh = map(float, (xc_raw, yc_raw, w_raw, h_raw))
        except ValueError as exc:
            raise ValueError(f"Non-numeric label at {label_path}:{line_no}: {raw!r}") from exc
        if cls_id != 0:
            raise ValueError(f"Unexpected class id {cls_id} at {label_path}:{line_no}")
        if not all(math.isfinite(v) for v in (xc, yc, bw, bh)):
            raise ValueError(f"Non-finite coordinate at {label_path}:{line_no}")
        if bw <= 0.0 or bh <= 0.0:
            raise ValueError(f"Non-positive box size at {label_path}:{line_no}")
        x1, y1 = xc - bw / 2.0, yc - bh / 2.0
        x2, y2 = xc + bw / 2.0, yc + bh / 2.0
        tol = 1e-6
        if x1 < -tol or y1 < -tol or x2 > 1.0 + tol or y2 > 1.0 + tol:
            raise ValueError(
                f"Out-of-bounds box at {label_path}:{line_no}: ({x1:.6f}, {y1:.6f}, {x2:.6f}, {y2:.6f})"
            )
        # Clamp tiny float rounding noise strictly into [0, 1].
        x1 = max(0.0, min(1.0, x1))
        y1 = max(0.0, min(1.0, y1))
        x2 = max(0.0, min(1.0, x2))
        y2 = max(0.0, min(1.0, y2))
        xc = (x1 + x2) / 2.0
        yc = (y1 + y2) / 2.0
        bw = x2 - x1
        bh = y2 - y1
        boxes.append((cls_id, xc, yc, bw, bh))
    return boxes


def format_boxes(boxes: list[tuple[int, float, float, float, float]]) -> str:
    if not boxes:
        return ""
    return "\n".join(f"{c} {x:.6f} {y:.6f} {w:.6f} {h:.6f}" for c, x, y, w, h in boxes) + "\n"


def check_no_exif(image_path: Path) -> tuple[int, int, str]:
    with Image.open(image_path) as im:
        im.verify()
    with Image.open(image_path) as im:
        exif = im.getexif()
        if exif and len(exif) > 0:
            raise ValueError(f"EXIF metadata present in {image_path}: keys={list(exif.keys())}")
        return im.size[0], im.size[1], str(im.format or "")


def normalize_image_to_jpeg(src_path: Path, dst_path: Path) -> None:
    with Image.open(src_path) as raw:
        oriented = ImageOps.exif_transpose(raw)
        rgb = oriented.convert("RGB")
        if rgb.size != TARGET_SIZE:
            rgb = rgb.resize(TARGET_SIZE, Image.Resampling.LANCZOS)
        # Save clean pixel buffer with no EXIF/ICC/DPI metadata chunks.
        clean = Image.frombytes("RGB", TARGET_SIZE, rgb.tobytes())
        clean.save(
            dst_path,
            format=TARGET_FORMAT,
            quality=JPEG_QUALITY,
            subsampling=JPEG_SUBSAMPLING,
            optimize=False,
        )


def load_sources(repo_root: Path) -> list[dict[str, Any]]:
    old_dir = repo_root / "dataset" / "sawflaw_100"
    neg_dir = repo_root / "dataset" / "SawFlaw_Negatif_25"
    old_manifest_path = old_dir / "manifest.json"
    neg_manifest_path = neg_dir / "manifest.json"
    if not old_manifest_path.is_file():
        raise FileNotFoundError(f"Missing manifest: {old_manifest_path}")
    if not neg_manifest_path.is_file():
        raise FileNotFoundError(f"Missing manifest: {neg_manifest_path}")

    records: list[dict[str, Any]] = []
    seen_orig_hashes: dict[str, str] = {}

    old_manifest = json.loads(old_manifest_path.read_text(encoding="utf-8"))
    for entry in sorted(old_manifest, key=lambda e: e["image"]):
        img_path = old_dir / entry["image"]
        lbl_path = old_dir / entry["label"]
        if not img_path.is_file():
            raise FileNotFoundError(f"Missing source image: {img_path}")
        stem = Path(entry["image"]).stem
        w, h, fmt = check_no_exif(img_path)
        boxes = parse_and_validate_label(lbl_path)
        if len(boxes) != int(entry["instances"]):
            raise ValueError(
                f"Instance count mismatch for {img_path}: manifest={entry['instances']} label={len(boxes)}"
            )
        orig_sha = sha256_file(img_path)
        key = f"old:{stem}"
        if orig_sha in seen_orig_hashes:
            raise ValueError(f"Duplicate source SHA-256: {key} == {seen_orig_hashes[orig_sha]}")
        seen_orig_hashes[orig_sha] = key
        has_pothole = len(boxes) > 0
        group = OLD_GROUPS.get(stem, f"g_old_{stem}")
        category = "pothole" if has_pothole else OLD_CATEGORY_BY_STEM.get(stem, "neg_other")
        records.append(
            {
                "source_key": key,
                "src_image_path": img_path,
                "boxes": boxes,
                "instances": len(boxes),
                "has_pothole": has_pothole,
                "source_set": entry["source_set"],
                "original_image": f"sawflaw_100/{entry['image']}",
                "original_name": entry.get("original_name"),
                "original_size": f"{w}x{h}",
                "original_format": fmt,
                "original_sha256": orig_sha,
                "scene": entry.get("scene") or "unknown",
                "category": category,
                "annotation": entry.get("annotation", "unknown"),
                "generator": "unknown_synthetic",
                "license": "unknown",
                "group": group,
                "qa_note": QA_NOTES.get(key, ""),
            }
        )

    neg_manifest = json.loads(neg_manifest_path.read_text(encoding="utf-8"))
    for entry in sorted(neg_manifest, key=lambda e: e["image"]):
        img_path = neg_dir / entry["image"]
        lbl_path = neg_dir / entry["label"]
        if not img_path.is_file():
            raise FileNotFoundError(f"Missing source image: {img_path}")
        stem = Path(entry["image"]).stem
        w, h, fmt = check_no_exif(img_path)
        boxes = parse_and_validate_label(lbl_path)
        if boxes:
            raise ValueError(f"Expected empty negative label for {lbl_path}, found {len(boxes)} boxes")
        orig_sha = sha256_file(img_path)
        if entry.get("sha256") and orig_sha != entry["sha256"]:
            raise ValueError(f"SHA-256 mismatch for {img_path}: manifest={entry['sha256']} actual={orig_sha}")
        key = f"neg:{stem}"
        if orig_sha in seen_orig_hashes:
            raise ValueError(f"Duplicate source SHA-256: {key} == {seen_orig_hashes[orig_sha]}")
        seen_orig_hashes[orig_sha] = key
        group = NEG_GROUPS.get(stem, f"g_neg_{stem}")
        records.append(
            {
                "source_key": key,
                "src_image_path": img_path,
                "boxes": boxes,
                "instances": 0,
                "has_pothole": False,
                "source_set": "SawFlaw_Negatif_25",
                "original_image": f"SawFlaw_Negatif_25/{entry['image']}",
                "original_name": entry.get("original_name"),
                "original_size": f"{w}x{h}",
                "original_format": fmt,
                "original_sha256": orig_sha,
                "scene": entry.get("scene") or "unknown",
                "category": entry.get("category") or "unknown",
                "annotation": "verified_negative_empty",
                "generator": "gemini_unknown_version",
                "license": "unknown",
                "group": group,
                "qa_note": QA_NOTES.get(key, ""),
            }
        )

    records.sort(key=lambda r: r["source_key"])
    for idx, rec in enumerate(records, start=1):
        rec["id"] = f"img_{idx:03d}"
    return records


def assign_splits(
    records: list[dict[str, Any]],
    seed: int,
    val_target: int = 20,
    test_target: int = 20,
    val_neg_target: int = 6,
    test_neg_target: int = 6,
) -> dict[str, str]:
    """Deterministically assign every group to exactly one split."""
    groups: dict[str, list[dict[str, Any]]] = collections.defaultdict(list)
    for rec in records:
        groups[rec["group"]].append(rec)

    # Ensure no group mixes positive and negative records silently (fine if it
    # doesn't, here we assert explicit homogeneity for clean stratification).
    for gname, members in groups.items():
        pos_flags = {m["has_pothole"] for m in members}
        if len(pos_flags) != 1:
            raise ValueError(f"Group {gname} mixes positive and negative images")

    assignment: dict[str, str] = {}
    for gname in sorted(PIN_TO_TRAIN_GROUPS):
        if gname in groups:
            assignment[gname] = "train"

    def pick_groups(
        pool: list[str],
        need_val: int,
        need_test: int,
        rng_local: random.Random,
    ) -> None:
        # Shuffle for seed-controlled tie-breaking, then prefer smaller groups
        # first so eval splits maximize hard-negative category diversity without
        # letting a single multi-image cluster crowd out other categories.
        ordered = sorted(pool)
        rng_local.shuffle(ordered)
        ordered.sort(key=lambda g: len(groups[g]))
        val_count = 0
        test_count = 0
        val_cats: set[str] = set()
        test_cats: set[str] = set()

        # Pass 1: maximize distinct categories in val and test
        remaining: list[str] = []
        for gname in ordered:
            members = groups[gname]
            member_cats = {m["category"] for m in members}
            sz = len(members)
            if val_count + sz <= need_val and not (member_cats & val_cats) and val_count <= test_count:
                assignment[gname] = "val"
                val_count += sz
                val_cats.update(member_cats)
            elif test_count + sz <= need_test and not (member_cats & test_cats):
                assignment[gname] = "test"
                test_count += sz
                test_cats.update(member_cats)
            elif val_count + sz <= need_val and not (member_cats & val_cats):
                assignment[gname] = "val"
                val_count += sz
                val_cats.update(member_cats)
            else:
                remaining.append(gname)

        # Pass 2: fill remaining budget for val/test without exceeding targets
        for gname in remaining:
            sz = len(groups[gname])
            if val_count + sz <= need_val and val_count <= test_count:
                assignment[gname] = "val"
                val_count += sz
            elif test_count + sz <= need_test:
                assignment[gname] = "test"
                test_count += sz
            elif val_count + sz <= need_val:
                assignment[gname] = "val"
                val_count += sz
            else:
                assignment[gname] = "train"

    rng = random.Random(seed)
    free_neg = [
        g for g in sorted(groups) if g not in assignment and not groups[g][0]["has_pothole"]
    ]
    free_pos = [
        g for g in sorted(groups) if g not in assignment and groups[g][0]["has_pothole"]
    ]

    # Reserve val/test hard-negative diversity first (keeps multi-image
    # groups whole; prefer smaller diverse negative groups for val/test).
    pick_groups(free_neg, val_neg_target, test_neg_target, rng)

    actual_val_neg = sum(len(groups[g]) for g, s in assignment.items() if s == "val" and not groups[g][0]["has_pothole"])
    actual_test_neg = sum(len(groups[g]) for g, s in assignment.items() if s == "test" and not groups[g][0]["has_pothole"])

    # Assign positive groups (keep large 6-8 image s50 groups mostly in train,
    # allowing at most one s50 template group per eval split if it fits cleanly).
    val_pos_target = val_target - actual_val_neg
    test_pos_target = test_target - actual_test_neg

    s50_pos = [g for g in free_pos if g.startswith("g_s50_")]
    other_pos = [g for g in free_pos if not g.startswith("g_s50_")]
    rng.shuffle(s50_pos)
    rng.shuffle(other_pos)

    val_pos = 0
    test_pos = 0
    # Place at most one remaining s50 template group into val and one into test
    # so unseen synthetic templates are represented in evaluation too.
    if s50_pos and len(groups[s50_pos[0]]) <= val_pos_target:
        assignment[s50_pos[0]] = "val"
        val_pos += len(groups[s50_pos[0]])
        s50_pos = s50_pos[1:]
    if s50_pos and len(groups[s50_pos[0]]) <= test_pos_target:
        assignment[s50_pos[0]] = "test"
        test_pos += len(groups[s50_pos[0]])
        s50_pos = s50_pos[1:]
    for g in s50_pos:
        assignment[g] = "train"

    # Fill remaining positive targets with distinct non-s50 groups.
    for g in other_pos:
        sz = len(groups[g])
        if val_pos + sz <= val_pos_target and val_pos <= test_pos:
            assignment[g] = "val"
            val_pos += sz
        elif test_pos + sz <= test_pos_target:
            assignment[g] = "test"
            test_pos += sz
        elif val_pos + sz <= val_pos_target:
            assignment[g] = "val"
            val_pos += sz
        else:
            assignment[g] = "train"

    if set(assignment) != set(groups):
        missing = set(groups) - set(assignment)
        raise RuntimeError(f"Unassigned groups: {sorted(missing)}")
    return assignment


def verify_dataset(out_dir: Path) -> dict[str, Any]:
    manifest_path = out_dir / "manifest.json"
    data_yaml_path = out_dir / "data.yaml"
    if not manifest_path.is_file() or not data_yaml_path.is_file():
        raise ValueError(f"Missing manifest.json or data.yaml in {out_dir}")

    yaml_text = data_yaml_path.read_text(encoding="utf-8")
    if "/Users/" in yaml_text or "/home/" in yaml_text or "C:\\" in yaml_text:
        raise ValueError(f"Machine-specific absolute path detected in {data_yaml_path}")

    manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    images_dir = out_dir / "images"
    labels_dir = out_dir / "labels"
    actual_images = sorted(p.name for p in images_dir.iterdir() if p.is_file())
    actual_labels = sorted(p.name for p in labels_dir.iterdir() if p.is_file())
    if len(actual_images) != len(actual_labels) or len(actual_images) != len(manifest):
        raise ValueError(
            f"Count mismatch: images={len(actual_images)} labels={len(actual_labels)} manifest={len(manifest)}"
        )

    expected_images = sorted(Path(r["image"]).name for r in manifest)
    expected_labels = sorted(Path(r["label"]).name for r in manifest)
    if actual_images != expected_images or actual_labels != expected_labels:
        raise ValueError("Manifest file list does not match images/ or labels/ directories")

    seen_sha: dict[str, str] = {}
    group_splits: dict[str, set[str]] = collections.defaultdict(set)
    file_splits: dict[str, set[str]] = collections.defaultdict(set)
    split_stats: dict[str, dict[str, int]] = {
        s: {"images": 0, "positive": 0, "negative": 0, "boxes": 0}
        for s in ("train", "val", "test")
    }
    by_image = {r["image"]: r for r in manifest}

    for rec in manifest:
        img_path = out_dir / rec["image"]
        lbl_path = out_dir / rec["label"]
        w, h, fmt = check_no_exif(img_path)
        if (w, h) != TARGET_SIZE or fmt != TARGET_FORMAT:
            raise ValueError(f"Non-uniform output image {img_path}: {w}x{h} {fmt}")
        out_sha = sha256_file(img_path)
        if out_sha != rec["output_sha256"]:
            raise ValueError(f"Output SHA-256 mismatch for {img_path}")
        if out_sha in seen_sha:
            raise ValueError(f"Duplicate output SHA-256: {rec['id']} == {seen_sha[out_sha]}")
        seen_sha[out_sha] = rec["id"]

        boxes = parse_and_validate_label(lbl_path)
        if len(boxes) != int(rec["instances"]):
            raise ValueError(f"Label instance mismatch for {lbl_path}")
        if rec["has_pothole"] != (len(boxes) > 0):
            raise ValueError(f"has_pothole flag mismatch for {rec['id']}")

        group_splits[rec["group"]].add(rec["split"])
        st = split_stats[rec["split"]]
        st["images"] += 1
        st["boxes"] += len(boxes)
        if boxes:
            st["positive"] += 1
        else:
            st["negative"] += 1

    # Verify split list files match manifest and have zero overlap.
    for split in ("train", "val", "test"):
        list_path = out_dir / f"{split}.txt"
        if not list_path.is_file():
            raise ValueError(f"Missing split file: {list_path}")
        entries = [ln.strip() for ln in list_path.read_text(encoding="utf-8").splitlines() if ln.strip()]
        if len(entries) != len(set(entries)):
            raise ValueError(f"Duplicate entries inside {list_path}")
        for rel in entries:
            norm = rel[2:] if rel.startswith("./") else rel
            if norm not in by_image:
                raise ValueError(f"Split entry {rel} in {list_path} missing from manifest")
            if by_image[norm]["split"] != split:
                raise ValueError(f"Split mismatch for {rel}: list={split} manifest={by_image[norm]['split']}")
            file_splits[norm].add(split)
        if len(entries) != split_stats[split]["images"]:
            raise ValueError(f"Split count mismatch for {split}")

    bad_files = {f: sorted(s) for f, s in file_splits.items() if len(s) > 1}
    if bad_files:
        raise ValueError(f"Cross-split file overlap: {bad_files}")
    bad_groups = {g: sorted(s) for g, s in group_splits.items() if len(s) > 1}
    if bad_groups:
        raise ValueError(f"Cross-split group overlap: {bad_groups}")

    for eval_split in ("val", "test"):
        st = split_stats[eval_split]
        if st["positive"] == 0 or st["negative"] == 0:
            raise ValueError(f"{eval_split} must contain both positive and negative images: {st}")

    return {
        "total_images": len(manifest),
        "total_groups": len(group_splits),
        "splits": split_stats,
        "hashes": {
            "manifest.json": sha256_file(manifest_path),
            "train.txt": sha256_file(out_dir / "train.txt"),
            "val.txt": sha256_file(out_dir / "val.txt"),
            "test.txt": sha256_file(out_dir / "test.txt"),
            "data.yaml": sha256_file(data_yaml_path),
        },
    }


def build_dataset(repo_root: Path, out_dir: Path, seed: int) -> dict[str, Any]:
    records = load_sources(repo_root)
    group_map = assign_splits(records, seed=seed)
    for rec in records:
        rec["split"] = group_map[rec["group"]]

    # Clean rebuild inside output directory only.
    if out_dir.exists():
        shutil.rmtree(out_dir)
    images_dir = out_dir / "images"
    labels_dir = out_dir / "labels"
    images_dir.mkdir(parents=True)
    labels_dir.mkdir(parents=True)

    manifest: list[dict[str, Any]] = []
    split_lists: dict[str, list[str]] = {"train": [], "val": [], "test": []}

    for rec in records:
        img_rel = f"images/{rec['id']}.jpg"
        lbl_rel = f"labels/{rec['id']}.txt"
        dst_img = out_dir / img_rel
        dst_lbl = out_dir / lbl_rel

        normalize_image_to_jpeg(rec["src_image_path"], dst_img)
        dst_lbl.write_text(format_boxes(rec["boxes"]), encoding="utf-8")
        out_sha = sha256_file(dst_img)

        split_lists[rec["split"]].append(f"./{img_rel}")
        manifest.append(
            {
                "id": rec["id"],
                "image": img_rel,
                "label": lbl_rel,
                "split": rec["split"],
                "group": rec["group"],
                "has_pothole": rec["has_pothole"],
                "instances": rec["instances"],
                "category": rec["category"],
                "scene": rec["scene"],
                "source_set": rec["source_set"],
                "original_image": rec["original_image"],
                "original_name": rec["original_name"],
                "original_size": rec["original_size"],
                "original_format": rec["original_format"],
                "original_sha256": rec["original_sha256"],
                "output_size": f"{TARGET_SIZE[0]}x{TARGET_SIZE[1]}",
                "output_format": TARGET_FORMAT,
                "output_sha256": out_sha,
                "annotation": rec["annotation"],
                "generator": rec["generator"],
                "license": rec["license"],
                "seed": seed,
                "script_version": SCRIPT_VERSION,
                "qa_note": rec["qa_note"],
            }
        )

    for split in ("train", "val", "test"):
        (out_dir / f"{split}.txt").write_text(
            "\n".join(split_lists[split]) + "\n", encoding="utf-8"
        )

    data_yaml = (
        "# Relative to repository root (no machine-specific absolute paths).\n"
        "path: dataset/sawflaw_v2\n"
        "train: train.txt\n"
        "val: val.txt\n"
        "test: test.txt\n"
        "names:\n"
        "  0: pothole\n"
    )
    (out_dir / "data.yaml").write_text(data_yaml, encoding="utf-8")
    (out_dir / "manifest.json").write_text(
        json.dumps(manifest, ensure_ascii=False, indent=2, sort_keys=False) + "\n",
        encoding="utf-8",
    )
    return verify_dataset(out_dir)


def main() -> int:
    parser = argparse.ArgumentParser(description="Prepare and validate dataset/sawflaw_v2")
    parser.add_argument("--seed", type=int, default=DEFAULT_SEED, help="Deterministic split seed")
    parser.add_argument(
        "--output",
        type=Path,
        default=Path("dataset/sawflaw_v2"),
        help="Output directory relative to repository root",
    )
    parser.add_argument(
        "--verify-only",
        action="store_true",
        help="Only validate an existing dataset without rebuilding",
    )
    args = parser.parse_args()

    repo_root = Path(__file__).resolve().parents[3]
    out_dir = args.output if args.output.is_absolute() else (repo_root / args.output)

    if args.verify_only:
        summary = verify_dataset(out_dir)
    else:
        summary = build_dataset(repo_root, out_dir, seed=args.seed)

    print(json.dumps(summary, ensure_ascii=False, indent=2))
    return 0


if __name__ == "__main__":
    sys.exit(main())
