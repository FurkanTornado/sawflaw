"""Visual similarity between a new pothole crop and nearby existing ones.

Scores only order candidates for a person to choose from. Nothing here links,
merges or publishes records.
"""

from .orb import OrbMatcher
from .policy import MatchingPolicy, load_policy

__all__ = ["MatchingPolicy", "OrbMatcher", "load_policy"]
