"""Run: src/inference/.venv/bin/python -m unittest discover -s tests/backend/matching"""

import json
import sys
import tempfile
import unittest
from dataclasses import replace
from pathlib import Path

import cv2
import numpy as np

ROOT = Path(__file__).resolve().parents[3]
sys.path[:0] = [str(ROOT / "src/inference"), str(Path(__file__).parent)]

from sawflaw_inference.matching import OrbMatcher, load_policy  # noqa: E402
from sawflaw_inference.matching.orb import crop_with_context  # noqa: E402
from sawflaw_inference.matching.policy import PROVISIONAL_POLICY_PATH  # noqa: E402
from evaluate import rank_of_first, summarise  # noqa: E402
from synthetic_pairs import Pothole, second_photo  # noqa: E402


def textured(seed):
    noise = np.random.default_rng(seed).integers(0, 256, (60, 80, 3), dtype=np.uint8)
    return cv2.resize(noise, (640, 480), interpolation=cv2.INTER_CUBIC)


class OrbMatcherTests(unittest.TestCase):
    def setUp(self):
        self.matcher = OrbMatcher(load_policy())

    def score(self, first, second):
        return self.matcher.score(self.matcher.extract(first), self.matcher.extract(second))

    def test_same_surface_from_another_view_beats_different_surface(self):
        original = textured(1)
        photo, box = second_photo(original, Pothole("a", "a.png", (200, 150, 240, 180)), "medium", 7)
        query = crop_with_context(photo, box, 0.25)
        same = self.score(query, crop_with_context(original, (200, 150, 240, 180), 0.25))
        different = self.score(query, crop_with_context(textured(2), (200, 150, 240, 180), 0.25))
        self.assertGreaterEqual(same, self.matcher.policy.strong_score)
        self.assertLess(different, self.matcher.policy.strong_score)

    def test_score_is_repeatable_and_bounded(self):
        first, second = textured(1), textured(2)
        scores = {self.score(first, second) for _ in range(5)}
        self.assertEqual(len(scores), 1)
        self.assertTrue(0 <= self.score(first, first) < 1)

    def test_blank_crop_scores_zero(self):
        blank = np.full((200, 200, 3), 128, np.uint8)
        self.assertEqual(self.score(blank, textured(1)), 0)
        self.assertEqual(self.score(textured(1), blank), 0)

    def test_grayscale_and_tiny_crops_are_accepted(self):
        self.assertGreater(self.score(cv2.cvtColor(textured(1), cv2.COLOR_BGR2GRAY), textured(1)), 0.5)
        self.score(textured(1)[:12, :9], textured(1))

    def test_crop_is_limited_to_the_image(self):
        image = textured(1)
        self.assertEqual(crop_with_context(image, (0, 0, 100, 100), 0.5).shape[:2], (150, 150))
        self.assertEqual(crop_with_context(image, (600, 440, 40, 40), 1).shape[:2], (80, 80))
        with self.assertRaises(ValueError):
            crop_with_context(image, (900, 900, 10, 10), 0)


class PolicyTests(unittest.TestCase):
    def test_shipped_policy_is_provisional_and_versioned(self):
        policy = load_policy()
        self.assertTrue(policy.provisional)
        self.assertEqual(policy.version, "g06-orb-provisional-v1")

    def test_unknown_or_missing_key_is_refused(self):
        values = json.loads(PROVISIONAL_POLICY_PATH.read_text())
        for changed in ({**values, "typo": 1}, {k: v for k, v in values.items() if k != "ratio_test"}):
            with tempfile.TemporaryDirectory() as folder:
                path = Path(folder) / "policy.json"
                path.write_text(json.dumps(changed))
                with self.assertRaises(ValueError):
                    load_policy(path)

    def test_impossible_values_are_refused(self):
        for change in ({"ratio_test": 1.0}, {"crop_max_side": 0}, {"context_ratio": -0.1}, {"version": " "}, {"strong_score": 1}):
            with self.assertRaises(ValueError):
                replace(load_policy(), **change)


class MetricTests(unittest.TestCase):
    def test_ties_earn_no_automatic_first_place(self):
        rng = np.random.default_rng(0)
        ranks = [rank_of_first([0.0] * 10, rng) for _ in range(2000)]
        self.assertAlmostEqual(np.mean([rank <= 3 for rank in ranks]), 0.3, delta=0.04)

    def test_recall_and_precision_by_hand(self):
        rows = [
            {"rank": 1, "scores": [0.9, 0.5, 0.1], "same_photo": [True, True, False]},
            {"rank": 4, "scores": [0.2, 0.6, 0.6], "same_photo": [True, False, False]},
        ]
        result = summarise(rows, 0.5)
        self.assertEqual(result["recall@3"], 0.5)
        self.assertEqual(result["pair_precision"], 0.25)
        self.assertEqual(result["pair_precision_without_same_photo"], 0.333)
        self.assertEqual(result["new_pothole_false_alarm"], 0.5)


if __name__ == "__main__":
    unittest.main()
