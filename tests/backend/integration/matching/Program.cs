// Runs the candidate query against a real, disposable PostgreSQL/PostGIS database.
// G06_CONNECTION_STRING must point to an EMPTY database whose name starts with "g06_test".
using Npgsql;
using SawFlaw.Domain;
using SawFlaw.Domain.Matching;
using SawFlaw.Infrastructure;
using SawFlaw.Infrastructure.Matching;

var connectionString = Environment.GetEnvironmentVariable("G06_CONNECTION_STRING")
    ?? throw new InvalidOperationException("G06_CONNECTION_STRING is required.");
if (new NpgsqlConnectionStringBuilder(connectionString).Database?.StartsWith("g06_test", StringComparison.Ordinal) != true)
    throw new InvalidOperationException("Refusing to write to a database whose name does not start with g06_test.");

const double Latitude = 41.0082, Longitude = 28.9784;
var policy = new LocationPolicy("integration-v1", true, TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(5),
    maxAccuracyMeters: 25, proximityRadiusMeters: 30, candidateBaseRadiusMeters: 25, candidateMaxRadiusMeters: 75, maxNearbyCandidates: 4);
var now = DateTimeOffset.UtcNow;
var here = new LocationMeasurement(Latitude, Longitude, 10, now, LocationSource.Gps); // radius 35 m
var results = new List<(string Name, bool Passed)>();
void Check(string name, bool passed) => results.Add((name, passed));

await using var dataSource = NpgsqlDataSource.Create(connectionString);
await new DatabaseMigrator(dataSource).ApplyAsync();
await using var connection = await dataSource.OpenConnectionAsync();
var query = new NearbyIssueQuery(policy);
Task<NearbyIssues> Find(LocationMeasurement at) => query.FindAsync(at, connection, null, CancellationToken.None);

Check("empty database gives no candidate", (await Find(here)).Issues.Count == 0);

var near = await Seed(10);
var middle = await Seed(30, status: "Investigating");
var outside = await Seed(44);
await Seed(5, status: "Resolved");
await Seed(6, status: "Archived");
var hidden = await Seed(7, visibility: "private");
await Seed(8, isCurrent: false);
await Seed(9, withReport: false);

var found = await Find(here);
Check("only active published issues inside the radius, nearest first", Ids(found).SequenceEqual([near, middle]));
Check("PostGIS distance is in metres", Math.Abs(found.Issues[0].DistanceMeters - 10) < 0.05 && Math.Abs(found.Issues[1].DistanceMeters - 30) < 0.05);
Check("policy version and radius are reported", found is { PolicyVersion: "integration-v1", RadiusMeters: 35, WasTruncated: false });
Check("poor accuracy widens the search", Ids(await Find(here with { AccuracyMeters = 20 })).SequenceEqual([near, middle, outside]));
Check("pin without accuracy uses the widest radius", (await Find(here with { AccuracyMeters = null, Source = LocationSource.Pin })).RadiusMeters == 75);

await Execute("UPDATE road_issues SET version = version + 1 WHERE id = @id", near);
Check("issue version is returned for the later freshness check", (await Find(here)).Issues[0].Version == 2);

async Task<ProximityResult?> Proximity(Guid issue, LocationMeasurement at) =>
    await query.FindDistanceAsync(new RoadIssueId(issue), at, connection, null, CancellationToken.None) is { } distance
        ? policy.CheckProximity(at, distance, now) : null;
Check("AC-10 near user is accepted", await Proximity(near, here) == ProximityResult.Accepted);
Check("AC-10 distant user is refused", await Proximity(outside, here) == ProximityResult.TooFar);
Check("AC-10 old measurement is refused", await Proximity(near, here with { MeasuredAt = now.AddMinutes(-5) }) == ProximityResult.Stale);
Check("AC-10 inaccurate measurement is refused", await Proximity(near, here with { AccuracyMeters = 80 }) == ProximityResult.TooInaccurate);
Check("AC-10 pin on the pothole is refused", await Proximity(near, here with { Source = LocationSource.Pin }) == ProximityResult.NotLiveGps);
Check("unpublished issue has no distance", await Proximity(hidden, here) is null);
Check("unknown issue has no distance", await Proximity(Guid.NewGuid(), here) is null);

await using (var transaction = await connection.BeginTransactionAsync())
{
    var added = await Seed(1, transaction: transaction);
    var inside = await query.FindAsync(here, connection, transaction, CancellationToken.None);
    Check("query sees the caller's transaction (needed for ADR-006)", Ids(inside)[0] == added);
    await using var other = await dataSource.OpenConnectionAsync();
    var separate = await query.FindAsync(here, other, null, CancellationToken.None);
    Check("uncommitted issue is invisible to other connections", !Ids(separate).Contains(added));
    await transaction.RollbackAsync();
}

await Execute("UPDATE road_issues SET status = 'Resolved' WHERE id = @id", near);
Check("resolved issue stops being a candidate", Ids(await Find(here)).SequenceEqual([middle]));
Check("resolved issue cannot be confirmed", await Proximity(near, here) is null);

for (var i = 0; i < 3; i++) await Seed(12 + i);
Check("exactly the limit is not reported as truncated", await Find(here) is { Issues.Count: 4, WasTruncated: false });
await Seed(20);
var crowded = await Find(here);
Check("over the limit keeps the nearest and reports truncation", crowded is { Issues.Count: 4, WasTruncated: true } && !Ids(crowded).Contains(middle));

var ranked = CandidateRanking.Rank(crowded.Issues, new Dictionary<RoadIssueId, double> { [crowded.Issues[3].RoadIssueId] = 0.8 });
Check("ranking shows three, best visual score first", ranked.Count == 3 && ranked[0].Issue == crowded.Issues[3]);

// A wrong axis order or planar distance would only be visible away from the equator / near the date line.
var fiji = new LocationMeasurement(-17.0, 179.99995, 10, now, LocationSource.Gps);
var acrossDateLine = await Seed(0, latitude: -17.0, longitude: -179.99995);
Check("candidate across the date line is found", Ids(await Find(fiji)).SequenceEqual([acrossDateLine]));

await Execute("""
    WITH points AS (
        SELECT gen_random_uuid() AS id, ST_SetSRID(ST_MakePoint(28.5 + random(), 40.8 + random() * 0.4), 4326)::geography AS location
        FROM generate_series(1, 20000)
    ), issues AS (INSERT INTO road_issues(id, location) SELECT id, location FROM points)
    INSERT INTO reports(id, road_issue_id, version, visibility, location, published_at)
    SELECT gen_random_uuid(), id, 1, 'public', location, now() FROM points
    """);
await Execute("ANALYZE road_issues");
await Execute("ANALYZE reports");
var plan = await Explain();
Console.WriteLine(plan);
Check("20,000 issues: spatial index is used", plan.Contains("ix_road_issues_location", StringComparison.Ordinal));
var watch = System.Diagnostics.Stopwatch.StartNew();
for (var i = 0; i < 50; i++) await Find(here);
Console.WriteLine($"INFO mean query time with 20,000 issues: {watch.Elapsed.TotalMilliseconds / 50:F2} ms");

foreach (var (name, passed) in results) Console.WriteLine($"{(passed ? "PASS" : "FAIL")} {name}");
Console.WriteLine($"RESULT {results.Count(item => item.Passed)}/{results.Count}");
return results.All(item => item.Passed) ? 0 : 1;

static Guid[] Ids(NearbyIssues found) => found.Issues.Select(issue => issue.RoadIssueId.Value).ToArray();

// Places an issue the given number of metres away, using PostGIS's own geodesic projection.
async Task<Guid> Seed(double metres, string status = "New", string visibility = "public", bool isCurrent = true, bool withReport = true,
    double latitude = Latitude, double longitude = Longitude, NpgsqlTransaction? transaction = null)
{
    var id = Guid.NewGuid();
    await using var command = new NpgsqlCommand("""
        WITH place AS (SELECT ST_Project(ST_SetSRID(ST_MakePoint(@lon, @lat), 4326)::geography, @metres, radians(70)) AS location),
        issue AS (INSERT INTO road_issues(id, status, location) SELECT @id, @status, location FROM place)
        INSERT INTO reports(id, road_issue_id, version, is_current, visibility, location, published_at)
        SELECT gen_random_uuid(), @id, 1, @current, @visibility, location, CASE WHEN @visibility = 'public' THEN now() END
        FROM place WHERE @withReport
        """, connection, transaction);
    command.Parameters.AddWithValue("id", id);
    command.Parameters.AddWithValue("lat", latitude);
    command.Parameters.AddWithValue("lon", longitude);
    command.Parameters.AddWithValue("metres", metres);
    command.Parameters.AddWithValue("status", status);
    command.Parameters.AddWithValue("visibility", visibility);
    command.Parameters.AddWithValue("current", isCurrent);
    command.Parameters.AddWithValue("withReport", withReport);
    await command.ExecuteNonQueryAsync();
    return id;
}

async Task Execute(string sql, Guid? id = null)
{
    await using var command = new NpgsqlCommand(sql, connection);
    if (id is { } value) command.Parameters.AddWithValue("id", value);
    await command.ExecuteNonQueryAsync();
}

// auto_explain reports the plan of the query the product code really sends.
async Task<string> Explain()
{
    var notices = new List<string>();
    void Capture(object sender, NpgsqlNoticeEventArgs args) => notices.Add(args.Notice.MessageText);
    connection.Notice += Capture;
    await Execute("LOAD 'auto_explain'");
    await Execute("SET auto_explain.log_min_duration = 0; SET auto_explain.log_level = 'notice'");
    await Find(here);
    await Execute("SET auto_explain.log_min_duration = -1");
    connection.Notice -= Capture;
    return string.Join('\n', notices.Where(text => text.Contains("ST_DWithin", StringComparison.OrdinalIgnoreCase) || text.Contains("road_issues")));
}
