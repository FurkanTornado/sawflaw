using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddHostedService<IdleWorker>();
await builder.Build().RunAsync();

internal sealed class IdleWorker(ILogger<IdleWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Worker scaffold started. No queue consumer is configured.");
        await Task.Delay(Timeout.InfiniteTimeSpan, stoppingToken);
    }
}
