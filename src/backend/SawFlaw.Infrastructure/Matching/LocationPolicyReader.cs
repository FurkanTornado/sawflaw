using System.Globalization;
using SawFlaw.Domain.Matching;

namespace SawFlaw.Infrastructure.Matching;

public static class LocationPolicyReader
{
    public const string Section = "LocationPolicy";

    /// <summary>
    /// Reads the policy from host configuration, e.g. <c>Read(key => configuration[key])</c>.
    /// A missing or malformed value stops startup; it is never replaced by a hidden default.
    /// </summary>
    public static LocationPolicy Read(Func<string, string?> configuration)
    {
        string Text(string key) => configuration($"{Section}:{key}") is { } value && !string.IsNullOrWhiteSpace(value)
            ? value.Trim()
            : throw new InvalidOperationException($"{Section}:{key} is not configured.");
        InvalidOperationException Malformed(string key) => new($"{Section}:{key} has an invalid value.");
        double Number(string key) => double.TryParse(Text(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            && double.IsFinite(value) ? value : throw Malformed(key);
        int Integer(string key) => int.TryParse(Text(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value : throw Malformed(key);
        bool Flag(string key) => bool.TryParse(Text(key), out var value) ? value : throw Malformed(key);

        return new LocationPolicy(
            Text("Version"),
            Flag("IsProvisional"),
            TimeSpan.FromSeconds(Number("MaxMeasurementAgeSeconds")),
            TimeSpan.FromSeconds(Number("MaxClockSkewSeconds")),
            Number("MaxAccuracyMeters"),
            Number("ProximityRadiusMeters"),
            Number("CandidateBaseRadiusMeters"),
            Number("CandidateMaxRadiusMeters"),
            Integer("MaxNearbyCandidates"));
    }
}
