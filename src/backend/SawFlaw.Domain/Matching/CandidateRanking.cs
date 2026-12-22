namespace SawFlaw.Domain.Matching;

/// <summary>An active published issue near a submission. Version supports the later freshness check (K04).</summary>
public sealed record NearbyIssue(RoadIssueId RoadIssueId, long Version, double DistanceMeters, Guid? SafeMediaAssetId);

public sealed record RankedCandidate(int Position, NearbyIssue Issue, double? VisualScore);

/// <summary>Orders suggestions for the user. It never links or merges records.</summary>
public static class CandidateRanking
{
    /// <summary>Product rule K02, not a tunable limit.</summary>
    public const int MaxShown = 3;

    /// <summary>
    /// Most similar first. Issues without a score follow by distance, so an unreadable photo or an
    /// unavailable scoring service does not hide a nearby issue. Ties resolve by distance, then id.
    /// </summary>
    public static IReadOnlyList<RankedCandidate> Rank(
        IEnumerable<NearbyIssue> issues, IReadOnlyDictionary<RoadIssueId, double> visualScores)
    {
        double? ScoreOf(NearbyIssue issue) =>
            visualScores.TryGetValue(issue.RoadIssueId, out var score) && double.IsFinite(score) ? score : null;

        return issues
            .Select(issue => (Issue: issue, Score: ScoreOf(issue)))
            .OrderByDescending(item => item.Score.HasValue)
            .ThenByDescending(item => item.Score)
            .ThenBy(item => item.Issue.DistanceMeters)
            .ThenBy(item => item.Issue.RoadIssueId.Value)
            .Take(MaxShown)
            .Select((item, index) => new RankedCandidate(index + 1, item.Issue, item.Score))
            .ToList();
    }
}
