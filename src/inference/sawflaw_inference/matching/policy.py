import json
import math
from dataclasses import dataclass, fields
from pathlib import Path

PROVISIONAL_POLICY_PATH = Path(__file__).with_name("policy.provisional.json")


@dataclass(frozen=True)
class MatchingPolicy:
    version: str
    provisional: bool
    context_ratio: float
    crop_max_side: int
    orb_features: int
    orb_fast_threshold: int
    ratio_test: float
    ransac_threshold_px: float
    score_half_inliers: float
    # Reporting boundary only. A weaker candidate is still offered to the user.
    strong_score: float

    def __post_init__(self) -> None:
        if not self.version.strip():
            raise ValueError("Matching policy needs a version.")
        for name in ("crop_max_side", "orb_features", "orb_fast_threshold", "ransac_threshold_px", "score_half_inliers"):
            value = getattr(self, name)
            if not math.isfinite(value) or value <= 0:
                raise ValueError(f"{name} must be a positive number.")
        if not math.isfinite(self.context_ratio) or self.context_ratio < 0:
            raise ValueError("context_ratio must not be negative.")
        if not 0 < self.ratio_test < 1:
            raise ValueError("ratio_test must be between 0 and 1.")
        if not 0 < self.strong_score < 1:
            raise ValueError("strong_score must be between 0 and 1.")


def load_policy(path: Path = PROVISIONAL_POLICY_PATH) -> MatchingPolicy:
    values = json.loads(Path(path).read_text(encoding="utf-8"))
    expected = {field.name for field in fields(MatchingPolicy)}
    if set(values) != expected:
        # A misspelled key must not silently fall back to another value.
        raise ValueError(f"Matching policy keys differ from the expected set: {sorted(set(values) ^ expected)}")
    return MatchingPolicy(**values)
