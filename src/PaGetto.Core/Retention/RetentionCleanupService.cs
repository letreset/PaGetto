using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PaGetto.Core.BackgroundJobs;
using PaGetto.Core.RecycleBin;

namespace PaGetto.Core.Retention;

/// <summary>
/// Runs the <see cref="RetentionCleaner"/> a minute after startup and then every hour.
/// </summary>
public partial class RetentionCleanupService : BackgroundService
{
    /// <summary>
    /// The job's key in the <see cref="BackgroundJobMonitor"/>.
    /// </summary>
    public const string JobName = "retention-cleanup";

    private static readonly TimeSpan FirstRunDelay = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly BackgroundJobMonitor _jobs;
    private readonly ILogger<RetentionCleanupService> _logger;

    public RetentionCleanupService(IServiceScopeFactory scopeFactory, BackgroundJobMonitor jobs, ILogger<RetentionCleanupService> logger)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _jobs = jobs ?? throw new ArgumentNullException(nameof(jobs));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        _jobs.Register(JobName, "Retention cleanup", "A minute after startup, then hourly", canRunNow: true);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var delay = FirstRunDelay;
        while (true)
        {
            try
            {
                // An administrator can start the cleanup before the delay is over.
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
                LogCleanupFailed(ex, Interval);
            }
        }
    }

    private async Task<string> RunOnceAsync(CancellationToken cancellationToken)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var removed = await scope.ServiceProvider.GetRequiredService<RetentionCleaner>().RunAsync(cancellationToken);
        if (removed > 0)
        {
            LogCleanupCompleted(removed);
        }

        var purged = await scope.ServiceProvider.GetRequiredService<RecycleBinService>().PurgeExpiredAsync(cancellationToken);
        if (purged > 0)
        {
            LogRecycleBinPurged(purged);
        }

        return FormattableString.Invariant($"Removed {removed} versions, purged {purged} from the recycle bin");
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Retention cleanup removed {Count} package versions.")]
    private partial void LogCleanupCompleted(int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "Purged {Count} package versions from the recycle bin.")]
    private partial void LogRecycleBinPurged(int count);

    [LoggerMessage(Level = LogLevel.Error, Message = "Retention cleanup failed; will retry after {Interval}.")]
    private partial void LogCleanupFailed(Exception exception, TimeSpan interval);
}
