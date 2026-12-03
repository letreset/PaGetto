using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PaGetto.Core.BackgroundJobs;

namespace PaGetto.Core.MaliciousPackages;

/// <summary>
/// Runs the <see cref="MaliciousPackageUpdater"/> a minute after startup and then every minute;
/// the updater only refreshes an ecosystem when its copy is due. Nothing is refreshed while no
/// mirroring feed blocks malicious packages.
/// </summary>
public partial class MaliciousPackageRefreshService : BackgroundService
{
    /// <summary>
    /// The job's key in the <see cref="BackgroundJobMonitor"/>.
    /// </summary>
    public const string JobName = "malicious-package-refresh";

    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly BackgroundJobMonitor _jobs;
    private readonly ILogger<MaliciousPackageRefreshService> _logger;

    public MaliciousPackageRefreshService(IServiceScopeFactory scopeFactory, BackgroundJobMonitor jobs, ILogger<MaliciousPackageRefreshService> logger)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _jobs = jobs ?? throw new ArgumentNullException(nameof(jobs));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        _jobs.Register(JobName, "Malicious package refresh", "Every minute; each ecosystem is refreshed when its copy is due");
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (true)
        {
            try
            {
                await Task.Delay(Interval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }

            try
            {
                await _jobs.RunAsync(JobName, RunOnceAsync, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e)
            {
                // Never let a single failure kill the loop.
                LogRefreshFailed(e);
            }
        }
    }

    private async Task<string> RunOnceAsync(CancellationToken cancellationToken)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var refreshed = await scope.ServiceProvider.GetRequiredService<MaliciousPackageUpdater>().RunAsync(cancellationToken);
        return FormattableString.Invariant($"Refreshed {refreshed} ecosystems");
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Refreshing the malicious packages failed.")]
    private partial void LogRefreshFailed(Exception exception);
}
