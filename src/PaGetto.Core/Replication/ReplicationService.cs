using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PaGetto.Core.BackgroundJobs;
using PaGetto.Core.Entities;
using PaGetto.Core.Extensions;

namespace PaGetto.Core.Replication;

/// <summary>
/// Runs the <see cref="FeedReplicator"/> for each replicated feed when its interval is over, or
/// when the <see cref="ReplicationTrigger"/> says it changed.
/// </summary>
public partial class ReplicationService : BackgroundService
{
    /// <summary>
    /// The job's key in the <see cref="BackgroundJobMonitor"/>.
    /// </summary>
    public const string JobName = "replication";

    private static readonly TimeSpan CheckInterval = TimeSpan.FromMinutes(1);

    // Collects the changes a client makes at once, e.g. a push of several packages.
    private static readonly TimeSpan SettleDelay = TimeSpan.FromSeconds(2);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly BackgroundJobMonitor _jobs;
    private readonly ReplicationTrigger _trigger;
    private readonly SystemTime _time;
    private readonly ILogger<ReplicationService> _logger;

    public ReplicationService(
        IServiceScopeFactory scopeFactory,
        BackgroundJobMonitor jobs,
        ReplicationTrigger trigger,
        SystemTime time,
        ILogger<ReplicationService> logger)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _jobs = jobs ?? throw new ArgumentNullException(nameof(jobs));
        _trigger = trigger ?? throw new ArgumentNullException(nameof(trigger));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        _jobs.Register(JobName, "Feed replication", "When a replicated feed changes, and at each feed's interval", canRunNow: true);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (true)
        {
            try
            {
                if (await _jobs.WaitForNextRunAsync(JobName, CheckInterval, stoppingToken))
                {
                    await Task.Delay(SettleDelay, stoppingToken);
                }

                await RunDueAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // Never let a single failure kill the loop.
                LogRunFailed(ex);
            }
        }
    }

    private async Task RunDueAsync(CancellationToken cancellationToken)
    {
        var all = _jobs.IsRunRequested(JobName);
        var requests = _trigger.Take();

        List<Feed> feeds;
        await using (var scope = _scopeFactory.CreateAsyncScope())
        {
            feeds = await scope.ServiceProvider.GetRequiredService<IContext>().Feeds
                .AsNoTracking()
                .Where(f => f.ReplicationMode != null && !f.IsGroup)
                .OrderBy(f => f.SortOrder)
                .ToListAsync(cancellationToken);
        }

        var now = _time.UtcNow;
        var due = feeds.Where(f => all || requests.Contains((f.Slug, f.ReplicationMode.Value)) || IsDue(f, now)).ToList();
        if (due.Count == 0 && !all)
        {
            return;
        }

        var run = _jobs.Start(JobName);
        var failed = new List<string>();
        foreach (var feed in due)
        {
            try
            {
                await using var scope = _scopeFactory.CreateAsyncScope();
                if (!await scope.ServiceProvider.GetRequiredService<FeedReplicator>().RunAsync(feed, cancellationToken))
                {
                    failed.Add(feed.Slug);
                }
            }
            catch (Exception e) when (!cancellationToken.IsCancellationRequested)
            {
                LogFeedFailed(e, feed.Slug);
                failed.Add(feed.Slug);
            }
        }

        if (failed.Count > 0)
        {
            run.Failed($"Failed for {string.Join(", ", failed)}; see the settings of the feed");
        }
        else
        {
            run.Succeeded(due.Count == 0 ? "No feed is replicated" : $"Replicated {string.Join(", ", due.Select(f => f.Slug))}");
        }
    }

    private static bool IsDue(Feed feed, DateTime now)
    {
        return feed.ReplicationLastRunUtc is not { } last
            || now - last >= TimeSpan.FromMinutes(feed.ReplicationIntervalMinutes ?? FeedReplicator.DefaultIntervalMinutes);
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The feed replication failed")]
    private partial void LogRunFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to replicate feed {Feed}")]
    private partial void LogFeedFailed(Exception exception, string feed);
}
