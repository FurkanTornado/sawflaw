from __future__ import annotations

import sys
from pathlib import Path
import unittest


sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from sawflaw_inference.process import _primary_index


class PrimarySelectionTest(unittest.TestCase):
    def test_closest_center_beats_distant_higher_confidence_box(self) -> None:
        boxes = [
            {"confidence": 0.98, "x": 4.0, "y": 4.0, "width": 20.0, "height": 20.0},
            {"confidence": 0.72, "x": 45.0, "y": 45.0, "width": 10.0, "height": 10.0},
        ]
        self.assertEqual(_primary_index(boxes, 100, 100), 1)

    def test_equal_distance_uses_confidence_then_x_then_y(self) -> None:
        boxes = [
            {"confidence": 0.80, "x": 70.0, "y": 45.0, "width": 10.0, "height": 10.0},
            {"confidence": 0.80, "x": 20.0, "y": 45.0, "width": 10.0, "height": 10.0},
            {"confidence": 0.90, "x": 45.0, "y": 20.0, "width": 10.0, "height": 10.0},
        ]
        self.assertEqual(_primary_index(boxes, 100, 100), 2)

        boxes[2]["confidence"] = 0.80
        self.assertEqual(_primary_index(boxes, 100, 100), 1)

        vertical_tie = [
            {"confidence": 0.80, "x": 45.0, "y": 70.0, "width": 10.0, "height": 10.0},
            {"confidence": 0.80, "x": 45.0, "y": 20.0, "width": 10.0, "height": 10.0},
        ]
        self.assertEqual(_primary_index(vertical_tie, 100, 100), 1)


if __name__ == "__main__":
    unittest.main()
