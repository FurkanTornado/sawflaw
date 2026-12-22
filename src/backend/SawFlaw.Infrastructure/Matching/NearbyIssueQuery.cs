using Npgsql;
using NpgsqlTypes;
using SawFlaw.Domain;
using SawFlaw.Domain.Matching;

namespace SawFlaw.Infrastructure.Matching;

public sealed record NearbyIssues(IReadOnlyList<NearbyIssue> Issues, double RadiusMeters, bool WasTruncated, string PolicyVersion);

/// <summary>Finds active, publicly visible issues around a point. Read-only.</summary>
public sealed class NearbyIssueQuery(LocationPolicy policy)
{
    private const string ActivePublished = """
        FROM road_issues ri
        JOIN reports r ON r.road_issue_id = ri.id AND r.is_current AND r.visibility = 'public'
        WHERE ri.status IN ('New','Investigating')
        """;

    private const string Point = "ST_SetSRID(ST_MakePoint(@longitude, @latitude), 4326)::geography";

    /// <summary>
    /// The connection (and optional transaction) comes from the caller, so the same query can also
    /// run inside the short final write transaction required by ADR-006.
    /// </summary>
    public async Task<NearbyIssues> FindAsync(
        LocationMeasurement measurement, NpgsqlConnection connection, NpgsqlTransaction? transaction, CancellationToken cancellationToken)
    {
        var radius = policy.CandidateRadiusMeters(measurement);
        await using var command = new NpgsqlCommand($"""
            SELECT ri.id, ri.version, ST_Distance(ri.location, {Point}) AS distance_m, r.safe_media_asset_id
            {ActivePublished}
              AND ST_DWithin(ri.location, {Point}, @radius)
            ORDER BY distance_m, ri.id
            LIMIT @limit
            """, connection, transaction);
        AddPoint(command, measurement);
        command.Parameters.AddWithValue("radius", NpgsqlDbType.Double, radius);
        // One extra row reveals that the limit cut off candidates.
        command.Parameters.AddWithValue("limit", policy.MaxNearbyCandidates + 1);

        var issues = new List<NearbyIssue>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            issues.Add(new NearbyIssue(new RoadIssueId(reader.GetGuid(0)), reader.GetInt64(1), reader.GetDouble(2),
                reader.IsDBNull(3) ? null : reader.GetGuid(3)));
        }

        var truncated = issues.Count > policy.MaxNearbyCandidates;
        if (truncated) issues.RemoveAt(issues.Count - 1);
        return new NearbyIssues(issues, radius, truncated, policy.Version);
    }

    /// <summary>Distance to one issue, or null when it is not active and published.</summary>
    public async Task<double?> FindDistanceAsync(
        RoadIssueId issueId, LocationMeasurement measurement, NpgsqlConnection connection, NpgsqlTransaction? transaction,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand($"""
            SELECT ST_Distance(ri.location, {Point})
            {ActivePublished}
              AND ri.id = @issue
            """, connection, transaction);
        AddPoint(command, measurement);
        command.Parameters.AddWithValue("issue", issueId.Value);
        return await command.ExecuteScalarAsync(cancellationToken) as double?;
    }

    private static void AddPoint(NpgsqlCommand command, LocationMeasurement measurement)
    {
        command.Parameters.AddWithValue("longitude", NpgsqlDbType.Double, measurement.Longitude);
        command.Parameters.AddWithValue("latitude", NpgsqlDbType.Double, measurement.Latitude);
    }
}
