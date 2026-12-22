from dataclasses import dataclass

import cv2
import numpy as np

from .policy import MatchingPolicy

# A homography always fits four points, so fewer than five inliers prove nothing.
MIN_INLIERS = 5


@dataclass(frozen=True)
class OrbFeatures:
    points: np.ndarray
    descriptors: np.ndarray | None


def crop_with_context(image: np.ndarray, box: tuple[float, float, float, float], context_ratio: float) -> np.ndarray:
    """Cut the detection box (x, y, width, height in pixels) plus surrounding road."""
    x, y, width, height = box
    image_height, image_width = image.shape[:2]
    left = max(0, int(x - width * context_ratio))
    top = max(0, int(y - height * context_ratio))
    right = min(image_width, int(np.ceil(x + width * (1 + context_ratio))))
    bottom = min(image_height, int(np.ceil(y + height * (1 + context_ratio))))
    if right <= left or bottom <= top:
        raise ValueError("Detection box lies outside the image.")
    return image[top:bottom, left:right]


class OrbMatcher:
    def __init__(self, policy: MatchingPolicy) -> None:
        self.policy = policy
        self._orb = cv2.ORB_create(nfeatures=policy.orb_features, fastThreshold=policy.orb_fast_threshold)
        self._clahe = cv2.createCLAHE(clipLimit=3.0, tileGridSize=(8, 8))
        self._matcher = cv2.BFMatcher(cv2.NORM_HAMMING)

    def extract(self, crop: np.ndarray) -> OrbFeatures:
        gray = cv2.cvtColor(crop, cv2.COLOR_BGR2GRAY) if crop.ndim == 3 else crop
        scale = self.policy.crop_max_side / max(gray.shape)
        gray = cv2.resize(gray, None, fx=scale, fy=scale, interpolation=cv2.INTER_AREA if scale < 1 else cv2.INTER_CUBIC)
        # Local contrast equalisation reduces the effect of day/night differences.
        keypoints, descriptors = self._orb.detectAndCompute(self._clahe.apply(gray), None)
        return OrbFeatures(np.float32([keypoint.pt for keypoint in keypoints]).reshape(-1, 2), descriptors)

    def count_inliers(self, query: OrbFeatures, candidate: OrbFeatures) -> int:
        if query.descriptors is None or candidate.descriptors is None or len(candidate.descriptors) < 2:
            return 0
        pairs = self._matcher.knnMatch(query.descriptors, candidate.descriptors, k=2)
        good = [pair[0] for pair in pairs if len(pair) == 2 and pair[0].distance < self.policy.ratio_test * pair[1].distance]
        if len(good) < MIN_INLIERS:
            return 0
        source = query.points[[match.queryIdx for match in good]]
        target = candidate.points[[match.trainIdx for match in good]]
        # Fixed seed: the same photos must always give the same candidate order.
        cv2.setRNGSeed(0)
        homography, mask = cv2.findHomography(source, target, cv2.RANSAC, self.policy.ransac_threshold_px)
        if homography is None or mask is None:
            return 0
        inliers = mask.ravel().astype(bool)
        # Repeated texture can send many points to one spot; count distinct targets.
        distinct = len(np.unique(target[inliers].round(), axis=0))
        return distinct if distinct >= MIN_INLIERS else 0

    def score(self, query: OrbFeatures, candidate: OrbFeatures) -> float:
        """Similarity in [0, 1). It is an ordering value, not a probability."""
        inliers = self.count_inliers(query, candidate)
        return inliers / (inliers + self.policy.score_half_inliers)
