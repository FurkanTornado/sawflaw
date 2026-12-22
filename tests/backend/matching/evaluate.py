"""D-06 matching experiment: recall@3, precision and speed on synthetic pairs.

Settings may only be chosen from --split dev (dataset "train" photos). The
holdout ("val" + "test" photos) is for the final reading.

  src/inference/.venv/bin/python tests/backend/matching/evaluate.py --split dev --out <dir>
"""

import argparse
import json
import sys
import time
from concurrent.futures import ProcessPoolExecutor
from dataclasses import replace
from pathlib import Path

import cv2
import numpy as np

ROOT = Path(__file__).resolve().parents[3]
sys.path[:0] = [str(ROOT / "src/inference"), str(Path(__file__).parent)]

from sawflaw_inference.matching import OrbMatcher, load_policy  # noqa: E402
from sawflaw_inference.matching.orb import crop_with_context  # noqa: E402
from synthetic_pairs import LEVELS, load_potholes, second_photo, write_manifest  # noqa: E402

SPLITS = {"dev": ("train",), "holdout": ("val", "test")}
SHOWN = 3


def candidate_pool(target, potholes, size, rng):
    """The true pothole plus others; holes from the same photo are always included."""
    neighbours = [p for p in potholes if p.image_name == target.image_name and p is not target]
    others = [p for p in potholes if p.image_name != target.image_name]
    fill = rng.choice(len(others), size - 1 - len(neighbours), replace=False)
    return [target, *neighbours, *(others[i] for i in fill)]


def rank_of_first(scores, rng):
    """Rank of item 0. Ties are broken randomly so equal scores earn no credit."""
    order = sorted(range(len(scores)), key=lambda i: (-scores[i], rng.random()))
    return order.index(0) + 1


def evaluate_level(level, dataset, potholes, policy, pool_size, seed):
    cv2.setNumThreads(2)
    matcher = OrbMatcher(policy)
    images = {p.image_name: cv2.imread(str(dataset / "images" / p.image_name)) for p in potholes}
    ratio = matcher.policy.context_ratio
    references = {p.key: matcher.extract(crop_with_context(images[p.image_name], p.box, ratio)) for p in potholes}
    rows, timings = [], []
    rng = np.random.default_rng(seed)
    for target in potholes:
        photo, box = second_photo(images[target.image_name], target, level, seed)
        started = time.perf_counter()
        query = matcher.extract(crop_with_context(photo, box, ratio))
        pool = candidate_pool(target, potholes, pool_size, rng)
        scores = [matcher.score(query, references[p.key]) for p in pool]
        timings.append((time.perf_counter() - started) * 1000)
        rows.append(dict(level=level, key=target.key, rank=rank_of_first(scores, rng), scores=scores,
                         same_photo=[p.image_name == target.image_name for p in pool]))
    return rows, timings


def summarise(rows, threshold):
    ranks = np.array([r["rank"] for r in rows])
    positive = np.array([r["scores"][0] for r in rows])
    other = np.array([s for r in rows for s, same in zip(r["scores"][1:], r["same_photo"][1:]) if not same])
    neighbour = np.array([s for r in rows for s, same in zip(r["scores"][1:], r["same_photo"][1:]) if same])
    tp, fp_other, fp_neighbour = (positive >= threshold).sum(), (other >= threshold).sum(), (neighbour >= threshold).sum()
    # For an unreported pothole the true record is absent: is anything still called similar?
    false_alarm = np.mean([max(s for s, same in zip(r["scores"][1:], r["same_photo"][1:]) if not same) >= threshold for r in rows])
    ratio = lambda a, b: round(float(a / b), 3) if b else None  # noqa: E731
    return {
        "queries": len(rows),
        "recall@1": round(float((ranks == 1).mean()), 3),
        "recall@3": round(float((ranks <= SHOWN).mean()), 3),
        "zero_score_true": int((positive == 0).sum()),
        "pair_recall": ratio(tp, len(positive)),
        "pair_precision": ratio(tp, tp + fp_other + fp_neighbour),
        "pair_precision_without_same_photo": ratio(tp, tp + fp_other),
        "false_pairs_other_photo": f"{fp_other}/{len(other)}",
        "false_pairs_same_photo": f"{fp_neighbour}/{len(neighbour)}",
        "new_pothole_false_alarm": round(float(false_alarm), 3),
    }


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--split", choices=SPLITS, required=True)
    parser.add_argument("--dataset", type=Path, default=ROOT / "dataset/sawflaw_100")
    parser.add_argument("--pool", type=int, default=10)
    parser.add_argument("--seed", type=int, default=20261222)
    parser.add_argument("--set", action="append", default=[], metavar="KEY=VALUE", help="override a policy value")
    parser.add_argument("--out", type=Path)
    args = parser.parse_args()

    overrides = {k: json.loads(v) for k, v in (item.split("=", 1) for item in args.set)}
    policy = replace(load_policy(), **overrides)
    potholes = load_potholes(args.dataset, SPLITS[args.split])
    with ProcessPoolExecutor(len(LEVELS)) as executor:
        jobs = [executor.submit(evaluate_level, level, args.dataset, potholes, policy, args.pool, args.seed) for level in LEVELS]
        parts = [job.result() for job in jobs]
    rows = [row for part, _ in parts for row in part]
    timings = [value for _, part in parts for value in part]
    result = {
        "split": args.split, "policy": policy.__dict__, "overrides": overrides, "seed": args.seed,
        "pool_size": args.pool, "random_recall@3": SHOWN / args.pool,
        "potholes": len(potholes), "photos": len({p.image_name for p in potholes}),
        "all": summarise(rows, policy.strong_score),
        **{level: summarise([r for r in rows if r["level"] == level], policy.strong_score) for level in LEVELS},
        "query_ms_median": round(float(np.median(timings)), 1), "query_ms_p95": round(float(np.percentile(timings, 95)), 1),
    }
    print(json.dumps(result, indent=1))
    if args.out:
        args.out.mkdir(parents=True, exist_ok=True)
        (args.out / f"orb-{args.split}.json").write_text(json.dumps(result, indent=1))
        (args.out / f"orb-{args.split}-rows.json").write_text(json.dumps(rows))
        write_manifest(args.out / "pair-manifest.json", args.dataset,
                       {name: load_potholes(args.dataset, parts) for name, parts in SPLITS.items()}, args.seed)


if __name__ == "__main__":
    main()
