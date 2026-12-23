using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using SawFlaw.Application;
using SawFlaw.Infrastructure;
using SawFlaw.Infrastructure.Inference;
using SawFlaw.Infrastructure.Matching;
using SawFlaw.Infrastructure.Media;
using SawFlaw.Worker.Jobs;

var builder = Host.CreateApplicationBuilder(args);
builder.Configuration.AddJsonFile(
    Path.Combine(AppContext.BaseDirectory, "location-policy.provisional.json"),
    optional: false,
    reloadOnChange: false);
builder.Configuration.AddEnvironmentVariables();
builder.Configuration.AddCommandLine(args);

var locationPolicy = LocationPolicyReader.Read(key => builder.Configuration[key]);

var connectionString = builder.Configuration.GetConnectionString("SawFlaw")
    ?? throw new InvalidOperationException("ConnectionStrings:SawFlaw is required.");
var mediaRootPath = builder.Configuration["Media:RootPath"]
    ?? throw new InvalidOperationException("Media:RootPath is required for SawFlaw.Worker.");
var inferenceBaseUrl = builder.Configuration["Inference:BaseUrl"]
    ?? throw new InvalidOperationException("Inference:BaseUrl is required for SawFlaw.Worker.");
if (!Uri.TryCreate(inferenceBaseUrl, UriKind.Absolute, out var inferenceUri)
    || (inferenceUri.Scheme != Uri.UriSchemeHttp && inferenceUri.Scheme != Uri.UriSchemeHttps))
{
    throw new InvalidOperationException("Inference:BaseUrl must be an absolute HTTP/HTTPS URI.");
}

var workerId = string.IsNullOrWhiteSpace(builder.Configuration["Worker:Id"])
    ? $"sawflaw-worker-{Environment.ProcessId}-{Guid.NewGuid():N}"[..32]
    : builder.Configuration["Worker:Id"]!.Trim();

var workerOptions = new WorkerRuntimeOptions(
    WorkerId: workerId,
    ContractVersion: builder.Configuration["Inference:ContractVersion"] ?? "g04-mock-v1",
    PollInterval: TimeSpan.FromMilliseconds(ReadInt(builder.Configuration, "Worker:PollIntervalMs", 200)),
    LeaseDuration: TimeSpan.FromMilliseconds(ReadInt(builder.Configuration, "Worker:LeaseDurationMs", 30_000)),
    RequestTimeout: TimeSpan.FromMilliseconds(ReadInt(builder.Configuration, "Worker:RequestTimeoutMs", 15_000)),
    MaxAttempts: ReadInt(builder.Configuration, "Worker:MaxAttempts", 3),
    RetryBaseDelay: TimeSpan.FromMilliseconds(ReadInt(builder.Configuration, "Worker:RetryBaseDelayMs", 500)),
    OrphanGracePeriod: TimeSpan.FromMilliseconds(Math.Max(1000, ReadInt(builder.Configuration, "Worker:OrphanGraceMs", 300_000))),
    ReconcileInterval: TimeSpan.FromMilliseconds(ReadInt(builder.Configuration, "Worker:ReconcileIntervalMs", 60_000)));
if (workerOptions.RequestTimeout >= workerOptions.LeaseDuration)
{
    throw new InvalidOperationException("Worker:RequestTimeoutMs must be shorter than Worker:LeaseDurationMs so service-side execution ends before an abandoned lease can be reclaimed.");
}

var internalToken = builder.Configuration["Inference:InternalToken"];
var visualScoringBaseUrl = builder.Configuration["VisualScoring:BaseUrl"];
var visualScoringTimeoutMs = ReadInt(builder.Configuration, "VisualScoring:TimeoutMs", 5_000);
var visualScoringToken = builder.Configuration["VisualScoring:InternalToken"] ?? internalToken;

var dataSource = NpgsqlDataSource.Create(connectionString);

builder.Services.AddSingleton(locationPolicy);
builder.Services.AddSingleton(dataSource);
builder.Services.AddSingleton<ISawFlawStore, PostgresSawFlawStore>();
builder.Services.AddSingleton<IPrivateMediaStorage>(_ => new PrivateVolumeMediaStorage(mediaRootPath));
builder.Services.AddSingleton<IImageCropProcessor, SkiaImageCropProcessor>();
builder.Services.AddSingleton(workerOptions);
builder.Services.AddSingleton<IInferenceClient>(_ =>
{
    var client = new HttpClient
    {
        BaseAddress = inferenceUri,
        Timeout = Timeout.InfiniteTimeSpan // Per-attempt timeout is enforced explicitly by AnalysisQueueWorker.
    };
    return new HttpInferenceClient(client, internalToken);
});

if (!string.IsNullOrWhiteSpace(visualScoringBaseUrl))
{
    if (!Uri.TryCreate(visualScoringBaseUrl, UriKind.Absolute, out var visualUri)
        || (visualUri.Scheme != Uri.UriSchemeHttp && visualUri.Scheme != Uri.UriSchemeHttps))
    {
        throw new InvalidOperationException("VisualScoring:BaseUrl must be an absolute HTTP/HTTPS URI when configured.");
    }

    builder.Services.AddSingleton<IVisualSimilarityScorer>(_ =>
    {
        var client = new HttpClient
        {
            BaseAddress = visualUri,
            Timeout = TimeSpan.FromMilliseconds(visualScoringTimeoutMs)
        };
        return new HttpVisualSimilarityScorer(client, visualScoringToken);
    });
}
else
{
    builder.Services.AddSingleton<IVisualSimilarityScorer, NoOpVisualSimilarityScorer>();
}

// Exactly one BackgroundService processes queued analysis and rescore jobs sequentially.
builder.Services.AddHostedService<AnalysisQueueWorker>();

var host = builder.Build();
await host.RunAsync();

static int ReadInt(IConfiguration config, string key, int fallback) =>
    int.TryParse(config[key], NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value > 0
        ? value
        : fallback;
