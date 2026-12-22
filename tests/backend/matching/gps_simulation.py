"""Checks the provisional radii against simulated GPS error (not a field test).

Assumes a Gaussian error whose 68% radius equals the reported accuracy, for both the
stored issue position and the new measurement. Real phones can be worse near buildings.
"""

import json
from pathlib import Path

import numpy as np

POLICY = Path(__file__).resolve().parents[3] / "src/backend/SawFlaw.Infrastructure/Matching/location-policy.provisional.json"
STORED_ACCURACY = 15.0
SAMPLES = 200_000


def error(rng, accuracy):
    return rng.normal(0, accuracy / np.sqrt(-2 * np.log(1 - 0.68)), (SAMPLES, 2))


def main():
    policy = json.loads(POLICY.read_text())["LocationPolicy"]
    rng = np.random.default_rng(20261222)
    print(f"policy={policy['Version']} stored_accuracy={STORED_ACCURACY} m, share of simulated measurements")
    for accuracy in (5, 10, 15, 25, 50):
        offset = error(rng, STORED_ACCURACY) + error(rng, accuracy)
        radius = min(policy["CandidateBaseRadiusMeters"] + accuracy, policy["CandidateMaxRadiusMeters"])
        distance = lambda metres: np.hypot(offset[:, 0] + metres, offset[:, 1])  # noqa: B023,E731
        found = (distance(5) <= radius).mean()
        line = f"accuracy={accuracy:>2} m: same pothole in candidate radius ({radius:.0f} m)={found:.3f}"
        if accuracy <= policy["MaxAccuracyMeters"]:
            near, *far = ((distance(m) <= policy["ProximityRadiusMeters"]).mean() for m in (5, 60, 100))
            line += f"; proximity accepted at 5 m={near:.3f}, 60 m={far[0]:.3f}, 100 m={far[1]:.4f}"
        else:
            line += "; proximity check refuses this accuracy"
        print(line)


if __name__ == "__main__":
    main()
