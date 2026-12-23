namespace SawFlaw.Domain.Matching;

/// <summary>
/// Produces a canonical freshness fingerprint of all active published nearby road issues
/// and their versions so stale candidate lists can be rejected deterministically (K04, ADR-006, ADR-008).
/// </summary>
public static class CandidateSnapshot
{
    public static string ComputeFingerprint(IEnumerable<NearbyIssue> issues)
    {
        return string.Join('|', issues
            .OrderBy(i => i.RoadIssueId.Value)
            .Select(i => $"{i.RoadIssueId.Value:N}:{i.Version}"));
    }
}
