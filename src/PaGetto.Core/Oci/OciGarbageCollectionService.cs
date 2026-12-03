using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PaGetto.Core.BackgroundJobs;

namespace PaGetto.Core.Oci;

/// <summary>
/// Runs the <see cref="OciGarbageCollector"/> five minutes after startup and then every hour.
/// </summary>
public partial class OciGarbageCollectionService : BackgroundService
{
    /// <summary>
    /// The job's key in the <see cref="BackgroundJobMonitor"/>.
    /// </summary>
    public const string JobName = "oci-garbage-collection";

    private static readonly TimeSpan FirstRunDelay = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly BackgroundJobMonitor _jobs;
    private readonly ILogger<OciGarbageCollectionService> _logger;

    public OciGarbageCollectionService(IServiceScopeFactory scopeFactory, BackgroundJobMonitor jobs, ILogger<OciGarbageCollectionService> logger)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _jobs = jobs ?? throw new ArgumentNullException(nameof(jobs));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        _jobs.Register(JobName, "OCI garbage collection", "Five minutes after startup, then hourly", canRunNow: true);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var delay = FirstRunDelay;
        while (true)
        {
            try
            {
                await _jobs.WaitForNextRunAsync(JobName, delay, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }

            delay = Interval;

            try
            {
                await _jobs.RunAsync(JobName, RunOnceAsync, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // Never let a single failure kill the loop.
                LogCollectionFailed(ex, Interval);
            }
        }
    }

    private async Task<string> RunOnceAsync(CancellationToken cancellationToken)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var (blobs, uploads) = await scope.ServiceProvider.GetRequiredService<OciGarbageCollector>().RunAsync(cancellationToken);

        return FormattableString.Invariant($"Removed {blobs} blobs and {uploads} incomplete uploads");
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "OCI garbage collection failed; will retry after {Interval}.")]
    private partial void LogCollectionFailed(Exception exception, TimeSpan interval);
}
