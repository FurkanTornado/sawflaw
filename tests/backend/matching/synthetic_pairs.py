"""Builds same/different pothole pairs by warping and relighting synthetic photos.

A warped copy is a flat re-projection of one photo. It has no parallax, no new
surface detail and no change over time, so it does NOT stand in for a real
second photo taken from another angle.
"""

import hashlib
import json
from dataclasses import dataclass
from pathlib import Path

import cv2
import numpy as np

# yaw/pitch in degrees, scale as +/- ratio, light as +/- gamma exponent (log2),
# bend = local non-planar displacement as a share of the pothole size
LEVELS = {
    "easy": dict(angle=12, roll=4, scale=0.10, gamma=0.3, noise=3, blur=0.0, night=False, bend=0.0),
    "medium": dict(angle=28, roll=10, scale=0.25, gamma=0.7, noise=7, blur=0.8, night=False, bend=0.0),
    "hard": dict(angle=45, roll=15, scale=0.40, gamma=0.9, noise=12, blur=1.3, night=True, bend=0.0),
    # Bends the surface so that one flat homography no longer explains the pair.
    "stress": dict(angle=45, roll=15, scale=0.40, gamma=0.9, noise=12, blur=1.3, night=True, bend=0.05),
}
BOX_JITTER = 0.12


@dataclass(frozen=True)
class Pothole:
    key: str
    image_name: str
    box: tuple[float, float, float, float]


def load_potholes(dataset: Path, splits: tuple[str, ...]) -> list[Pothole]:
    potholes = []
    for split in splits:
        for line in (dataset / f"{split}.txt").read_text().split():
            name = Path(line).name
            height, width = cv2.imread(str(dataset / "images" / name), cv2.IMREAD_GRAYSCALE).shape
            label = dataset / "labels" / f"{Path(name).stem}.txt"
            for index, row in enumerate(label.read_text().splitlines() if label.exists() else []):
                _, cx, cy, w, h = map(float, row.split())
                box = ((cx - w / 2) * width, (cy - h / 2) * height, w * width, h * height)
                potholes.append(Pothole(f"{Path(name).stem}-{index}", name, box))
    return sorted(potholes, key=lambda item: item.key)


def _rng(seed: int, key: str, level: str) -> np.random.Generator:
    digest = hashlib.sha256(f"{seed}/{key}/{level}".encode()).digest()
    return np.random.default_rng(int.from_bytes(digest[:8], "big"))


def _signed(rng: np.random.Generator, limit: float) -> float:
    # Stay in the outer half so that "hard" never degenerates into an easy pair.
    return float(rng.choice([-1, 1]) * rng.uniform(0.5, 1.0) * limit)


def _homography(rng, level, center, size) -> np.ndarray:
    yaw, pitch = np.radians(_signed(rng, level["angle"])), np.radians(_signed(rng, level["angle"]) * 0.5)
    roll = np.radians(_signed(rng, level["roll"]))
    cos, sin = np.cos, np.sin
    rotation = (
        np.array([[cos(roll), -sin(roll), 0], [sin(roll), cos(roll), 0], [0, 0, 1]])
        @ np.array([[1, 0, 0], [0, cos(pitch), -sin(pitch)], [0, sin(pitch), cos(pitch)]])
        @ np.array([[cos(yaw), 0, sin(yaw)], [0, 1, 0], [-sin(yaw), 0, cos(yaw)]])
    )
    focal = float(max(size))
    scale = 1 + _signed(rng, level["scale"])
    to_plane = np.array([[1, 0, -center[0]], [0, 1, -center[1]], [0, 0, 1.0]])
    plane = np.column_stack([rotation[:, 0], rotation[:, 1], [0, 0, focal / scale]])
    to_image = np.array([[focal, 0, size[0] / 2], [0, focal, size[1] / 2], [0, 0, 1.0]])
    return to_image @ plane @ to_plane


def _bend(rng, amount, image, box) -> np.ndarray:
    height, width = image.shape[:2]
    extent = max(box[2], box[3])
    # A coarse random grid, upsampled, is a cheap smooth displacement field.
    cell = max(extent * 0.3, 8.0)
    grid = (max(2, int(height / cell)), max(2, int(width / cell)))
    dx, dy = (cv2.resize(rng.uniform(-1, 1, grid).astype(np.float32), (width, height), interpolation=cv2.INTER_CUBIC)
              * amount * extent for _ in range(2))
    xs, ys = np.meshgrid(np.arange(width, dtype=np.float32), np.arange(height, dtype=np.float32))
    return cv2.remap(image, xs + dx, ys + dy, cv2.INTER_LINEAR, borderMode=cv2.BORDER_REFLECT)


def _relight(rng, level, image) -> np.ndarray:
    value = image.astype(np.float32) / 255
    if level["night"] and rng.random() < 0.5:
        value = value * rng.uniform(0.25, 0.45) * np.float32([0.65, 0.9, 1.15])
    else:
        value = value ** float(2 ** _signed(rng, level["gamma"]))
        value = value * np.float32(1 + rng.uniform(-0.08, 0.08, 3))
    # Directional gradient imitates a low sun or a single street lamp.
    ramp = np.linspace(1 - level["gamma"] * 0.35, 1 + level["gamma"] * 0.35, image.shape[1], dtype=np.float32)
    value = value * (ramp if rng.random() < 0.5 else ramp[::-1])[None, :, None]
    if level["blur"]:
        value = cv2.GaussianBlur(value, (0, 0), level["blur"])
    value = value * 255 + rng.normal(0, level["noise"], image.shape)
    _, encoded = cv2.imencode(".jpg", np.clip(value, 0, 255).astype(np.uint8), [cv2.IMWRITE_JPEG_QUALITY, 80])
    return cv2.imdecode(encoded, cv2.IMREAD_COLOR)


def second_photo(image: np.ndarray, pothole: Pothole, level_name: str, seed: int):
    """Return (image, box) imitating another photo of the same pothole."""
    rng, level = _rng(seed, pothole.key, level_name), LEVELS[level_name]
    x, y, w, h = pothole.box
    size = (image.shape[1], image.shape[0])
    matrix = _homography(rng, level, (x + w / 2, y + h / 2), size)
    if level["bend"]:
        image = _bend(rng, level["bend"], image, pothole.box)
    warped = _relight(rng, level, cv2.warpPerspective(image, matrix, size, borderMode=cv2.BORDER_REFLECT))
    corners = cv2.perspectiveTransform(np.float32([[[x, y], [x + w, y], [x + w, y + h], [x, y + h]]]), matrix)[0]
    left, top = corners.min(axis=0)
    right, bottom = corners.max(axis=0)
    # A detector never draws exactly the same box twice.
    jitter = rng.uniform(-BOX_JITTER, BOX_JITTER, 4) * np.float32([right - left, bottom - top] * 2)
    left, top = max(0.0, left + jitter[0]), max(0.0, top + jitter[1])
    right, bottom = min(size[0], right + jitter[2]), min(size[1], bottom + jitter[3])
    return warped, (float(left), float(top), float(right - left), float(bottom - top))


def write_manifest(path: Path, dataset: Path, potholes_by_split: dict[str, list[Pothole]], seed: int) -> None:
    names = sorted({p.image_name for items in potholes_by_split.values() for p in items})
    path.write_text(json.dumps({
        "source": "dataset/sawflaw_100", "seed": seed, "levels": LEVELS, "box_jitter": BOX_JITTER,
        "splits": {split: [p.key for p in items] for split, items in potholes_by_split.items()},
        "sha256": {name: hashlib.sha256((dataset / "images" / name).read_bytes()).hexdigest() for name in names},
    }, indent=1))
