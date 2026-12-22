using Microsoft.Extensions.Configuration;
using SawFlaw.Domain;
using SawFlaw.Domain.Matching;
using SawFlaw.Infrastructure.Matching;

internal static class MatchingChecks
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    // Test limits are deliberately different from the shipped provisional file.
    private static readonly LocationPolicy Policy = new("test-v1", true, TimeSpan.FromSeconds(40), TimeSpan.FromSeconds(5),
        maxAccuracyMeters: 20, proximityRadiusMeters: 30, candidateBaseRadiusMeters: 10, candidateMaxRadiusMeters: 50, maxNearbyCandidates: 5);

    public static IEnumerable<(string Name, bool Passed)> All() =>
    [
        ("fresh accurate GPS nearby is accepted", Check(Gps(), 12) == ProximityResult.Accepted),
        ("distance exactly on the radius is accepted", Check(Gps(), 30) == ProximityResult.Accepted),
        ("distance just beyond the radius is too far", Check(Gps(), 30.01) == ProximityResult.TooFar),
        ("age exactly on the limit is accepted", Check(Gps(ageSeconds: 40), 5) == ProximityResult.Accepted),
        ("older measurement is stale", Check(Gps(ageSeconds: 41), 5) == ProximityResult.Stale),
        ("small clock difference is tolerated", Check(Gps(ageSeconds: -5), 5) == ProximityResult.Accepted),
        ("measurement from the future is refused", Check(Gps(ageSeconds: -6), 5) == ProximityResult.MeasuredInFuture),
        ("accuracy exactly on the limit is accepted", Check(Gps(accuracy: 20), 5) == ProximityResult.Accepted),
        ("poor accuracy is refused even at zero distance", Check(Gps(accuracy: 21), 0) == ProximityResult.TooInaccurate),
        ("pin never proves proximity", Check(Gps() with { Source = LocationSource.Pin }, 0) == ProximityResult.NotLiveGps),
        ("photo metadata never proves proximity", Check(Gps() with { Source = LocationSource.Exif }, 0) == ProximityResult.NotLiveGps),
        ("missing accuracy is invalid", Check(Gps() with { AccuracyMeters = null }, 0) == ProximityResult.InvalidMeasurement),
        ("negative accuracy is invalid", Check(Gps(accuracy: -1), 0) == ProximityResult.InvalidMeasurement),
        ("missing time is invalid", Check(Gps() with { MeasuredAt = null }, 0) == ProximityResult.InvalidMeasurement),
        ("impossible latitude is invalid", Check(Gps() with { Latitude = 91 }, 0) == ProximityResult.InvalidMeasurement),
        ("NaN distance is invalid", Check(Gps(), double.NaN) == ProximityResult.InvalidMeasurement),

        ("candidate radius grows with accuracy", Policy.CandidateRadiusMeters(Gps(accuracy: 15)) == 25),
        ("candidate radius is capped", Policy.CandidateRadiusMeters(Gps(accuracy: 500)) == 50),
        ("pin without accuracy searches the widest radius", Policy.CandidateRadiusMeters(Gps() with { Source = LocationSource.Pin, AccuracyMeters = null }) == 50),
        ("candidate search refuses invalid coordinates", Throws<ArgumentException>(() => Policy.CandidateRadiusMeters(Gps() with { Longitude = double.NaN }))),

        ("at most three candidates are shown", Rank([Issue(1, 1), Issue(2, 2), Issue(3, 3), Issue(4, 4)], []).Count == 3),
        ("higher visual score beats shorter distance", Ids(Rank([Issue(1, 1), Issue(2, 20)], new() { [1] = 0.2, [2] = 0.7 })) is [2, 1]),
        ("equal scores fall back to distance", Ids(Rank([Issue(1, 9), Issue(2, 3)], new() { [1] = 0.5, [2] = 0.5 })) is [2, 1]),
        ("equal score and distance fall back to id", Ids(Rank([Issue(2, 3), Issue(1, 3)], [])) is [1, 2]),
        ("unscored issue is kept after scored ones", Ids(Rank([Issue(1, 1), Issue(2, 20)], new() { [2] = 0.1 })) is [2, 1]),
        ("without any score the nearest come first", Ids(Rank([Issue(1, 30), Issue(2, 10), Issue(3, 20)], [])) is [2, 3, 1]),
        ("NaN score counts as unscored", Rank([Issue(1, 1)], new() { [1] = double.NaN })[0].VisualScore is null),
        ("zero score is still offered", Rank([Issue(1, 1)], new() { [1] = 0 }).Count == 1),
        ("positions start at one", Rank([Issue(1, 1), Issue(2, 2)], []).Select(item => item.Position).SequenceEqual([1, 2])),
        ("no nearby issue gives an empty list", Rank([], []).Count == 0),

        ("shipped policy file is readable and provisional", ReadFile() is { IsProvisional: true, Version: "g06-location-provisional-v1" }),
        ("configuration can override one value", ReadFile(("LocationPolicy:ProximityRadiusMeters", "12.5")).ProximityRadiusMeters == 12.5),
        ("missing value stops startup", Throws<InvalidOperationException>(() => ReadFile(("LocationPolicy:MaxAccuracyMeters", "")))),
        ("malformed value stops startup", Throws<InvalidOperationException>(() => ReadFile(("LocationPolicy:MaxAccuracyMeters", "25m")))),
        ("negative radius stops startup", Throws<ArgumentOutOfRangeException>(() => ReadFile(("LocationPolicy:ProximityRadiusMeters", "-1")))),
        ("maximum radius below base radius stops startup", Throws<ArgumentOutOfRangeException>(() => ReadFile(("LocationPolicy:CandidateMaxRadiusMeters", "1"))))
    ];

    private static LocationMeasurement Gps(double accuracy = 8, double ageSeconds = 3) =>
        new(41.0, 29.0, accuracy, Now.AddSeconds(-ageSeconds), LocationSource.Gps);

    private static ProximityResult Check(LocationMeasurement measurement, double distance) => Policy.CheckProximity(measurement, distance, Now);

    private static RoadIssueId Id(int value) => new(new Guid(value, 0, 0, new byte[8]));

    private static NearbyIssue Issue(int id, double distance) => new(Id(id), 1, distance, null);

    private static IReadOnlyList<RankedCandidate> Rank(NearbyIssue[] issues, Dictionary<int, double> scores) =>
        CandidateRanking.Rank(issues, scores.ToDictionary(item => Id(item.Key), item => item.Value));

    private static int[] Ids(IReadOnlyList<RankedCandidate> ranked) =>
        ranked.Select(item => BitConverter.ToInt32(item.Issue.RoadIssueId.Value.ToByteArray())).ToArray();

    private static LocationPolicy ReadFile(params (string Key, string Value)[] overrides)
    {
        var configuration = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "location-policy.provisional.json"))
            .AddInMemoryCollection(overrides.Select(item => new KeyValuePair<string, string?>(item.Key, item.Value)))
            .Build();
        return LocationPolicyReader.Read(key => configuration[key]);
    }

    private static bool Throws<T>(Action action) where T : Exception
    {
        try { action(); return false; }
        catch (T) { return true; }
    }
}
