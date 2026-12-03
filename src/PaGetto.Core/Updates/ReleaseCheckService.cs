using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using PaGetto.Core.BackgroundJobs;

namespace PaGetto.Core.Updates;

/// <summary>
/// Looks up the latest PaGetto release at startup and then once a day, through
/// <see cref="ReleaseChecker"/>, which does nothing while <c>UpdateCheck:Enabled</c> is false.
/// </summary>
public class ReleaseCheckService : BackgroundService
{
    /// <summary>
    /// The job's key in the <see cref="BackgroundJobMonitor"/>.
    /// </summary>
    public const string JobName = "release-check";

    private static readonly TimeSpan Interval = TimeSpan.FromDays(1);

    private readonly ReleaseChecker _checker;
    private readonly BackgroundJobMonitor _jobs;

    public ReleaseCheckService(ReleaseChecker checker, BackgroundJobMonitor jobs)
    {
        _checker = checker ?? throw new ArgumentNullException(nameof(checker));
        _jobs = jobs ?? throw new ArgumentNullException(nameof(jobs));

        _jobs.Register(JobName, "Release check", "At startup, then daily");
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (true)
            {
                await CheckAsync(stoppingToken);
                await Task.Delay(Interval, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private async Task CheckAsync(CancellationToken cancellationToken)
    {
        if (!_checker.IsEnabled)
        {
            _jobs.SetDisabled(JobName, "UpdateCheck:Enabled is false.");
            return;
        }

        var run = _jobs.Start(JobName);

        // Never throws but for the cancellation: a failed check is only logged.
        if (!await _checker.CheckAsync(cancellationToken))
        {
            run.Failed("The latest release could not be looked up; the server log has the error at debug level.");
            return;
        }

        var latest = _checker.LatestRelease;
        run.Succeeded(latest == null ? "No release found" : "Latest release: " + latest.Version.ToNormalizedString());
    }
}
