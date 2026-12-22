namespace SawFlaw.Domain.Matching;

public enum LocationSource { Gps, Exif, Pin }

public sealed record LocationMeasurement(
    double Latitude,
    double Longitude,
    double? AccuracyMeters,
    DateTimeOffset? MeasuredAt,
    LocationSource Source);

public enum ProximityResult
{
    Accepted,
    /// <summary>A map pin or photo metadata does not show where the user is standing.</summary>
    NotLiveGps,
    InvalidMeasurement,
    MeasuredInFuture,
    Stale,
    TooInaccurate,
    TooFar
}

/// <summary>
/// Location limits supplied by configuration. No limit has a value in code, because
/// none of them has been confirmed by a field test yet.
/// </summary>
public sealed record LocationPolicy
{
    public LocationPolicy(
        string version,
        bool isProvisional,
        TimeSpan maxMeasurementAge,
        TimeSpan maxClockSkew,
        double maxAccuracyMeters,
        double proximityRadiusMeters,
        double candidateBaseRadiusMeters,
        double candidateMaxRadiusMeters,
        int maxNearbyCandidates)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(maxMeasurementAge, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxClockSkew, TimeSpan.Zero);
        RequirePositive(maxAccuracyMeters, nameof(maxAccuracyMeters));
        RequirePositive(proximityRadiusMeters, nameof(proximityRadiusMeters));
        RequirePositive(candidateBaseRadiusMeters, nameof(candidateBaseRadiusMeters));
        RequirePositive(candidateMaxRadiusMeters, nameof(candidateMaxRadiusMeters));
        ArgumentOutOfRangeException.ThrowIfLessThan(candidateMaxRadiusMeters, candidateBaseRadiusMeters);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxNearbyCandidates, CandidateRanking.MaxShown);

        Version = version;
        IsProvisional = isProvisional;
        MaxMeasurementAge = maxMeasurementAge;
        MaxClockSkew = maxClockSkew;
        MaxAccuracyMeters = maxAccuracyMeters;
        ProximityRadiusMeters = proximityRadiusMeters;
        CandidateBaseRadiusMeters = candidateBaseRadiusMeters;
        CandidateMaxRadiusMeters = candidateMaxRadiusMeters;
        MaxNearbyCandidates = maxNearbyCandidates;
    }

    public string Version { get; }
    public bool IsProvisional { get; }
    public TimeSpan MaxMeasurementAge { get; }
    public TimeSpan MaxClockSkew { get; }
    public double MaxAccuracyMeters { get; }
    public double ProximityRadiusMeters { get; }
    public double CandidateBaseRadiusMeters { get; }
    public double CandidateMaxRadiusMeters { get; }
    public int MaxNearbyCandidates { get; }

    /// <summary>Decides whether a user may confirm a pothole without a photo (K05).</summary>
    public ProximityResult CheckProximity(LocationMeasurement measurement, double distanceMeters, DateTimeOffset now)
    {
        if (measurement.Source != LocationSource.Gps) return ProximityResult.NotLiveGps;
        if (!HasValidCoordinates(measurement)
            || measurement.MeasuredAt is not { } measuredAt
            || measurement.AccuracyMeters is not { } accuracy || !IsValidAccuracy(accuracy)
            || !double.IsFinite(distanceMeters) || distanceMeters < 0)
            return ProximityResult.InvalidMeasurement;

        var age = now - measuredAt;
        if (age < -MaxClockSkew) return ProximityResult.MeasuredInFuture;
        if (age > MaxMeasurementAge) return ProximityResult.Stale;
        if (accuracy > MaxAccuracyMeters) return ProximityResult.TooInaccurate;
        return distanceMeters <= ProximityRadiusMeters ? ProximityResult.Accepted : ProximityResult.TooFar;
    }

    /// <summary>
    /// Radius of the candidate search. Unlike a proximity check, a poor measurement widens
    /// the search instead of failing: missing a candidate would create a duplicate record.
    /// </summary>
    public double CandidateRadiusMeters(LocationMeasurement measurement)
    {
        if (!HasValidCoordinates(measurement))
            throw new ArgumentException("Candidate search needs valid coordinates.", nameof(measurement));
        return measurement.AccuracyMeters is { } accuracy && IsValidAccuracy(accuracy)
            ? Math.Min(CandidateBaseRadiusMeters + accuracy, CandidateMaxRadiusMeters)
            : CandidateMaxRadiusMeters;
    }

    private static bool HasValidCoordinates(LocationMeasurement measurement) =>
        double.IsFinite(measurement.Latitude) && measurement.Latitude is >= -90 and <= 90
        && double.IsFinite(measurement.Longitude) && measurement.Longitude is >= -180 and <= 180;

    private static bool IsValidAccuracy(double accuracy) => double.IsFinite(accuracy) && accuracy >= 0;

    private static void RequirePositive(double value, string name)
    {
        if (!double.IsFinite(value) || value <= 0)
            throw new ArgumentOutOfRangeException(name, value, "Value must be positive and finite.");
    }
}
