using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PaGetto.Core.Extensions;

namespace PaGetto.Core.BackgroundJobs;

/// <summary>
/// Remembers the last run of each background job, for <c>/Admin/BackgroundJobs</c>, and lets an
/// administrator start a job that allows it. Singleton; each replica runs its own jobs and keeps
/// their runs in memory, so the page shows the replica that serves it, since its start.
/// </summary>
public class BackgroundJobMonitor
{
    private readonly SystemTime _time;
    private readonly List<Job> _jobs = [];

    public BackgroundJobMonitor(SystemTime time)
    {
        _time = time ?? throw new ArgumentNullException(nameof(time));
    }

    /// <summary>
    /// Adds a job to the list, in the order of registration. Registering a job again changes its
    /// title, schedule and whether it can be started, and keeps its last run.
    /// </summary>
    /// <param name="name">The job's key.</param>
    /// <param name="title">The job's display name.</param>
    /// <param name="schedule">When the job runs, in words.</param>
    /// <param name="canRunNow">Whether an administrator can start the job; it then waits through <see cref="WaitForNextRunAsync"/>.</param>
    public void Register(string name, string title, string schedule, bool canRunNow = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);

        lock (_jobs)
        {
            var job = Find(name);
            if (job == null)
            {
                job = new Job { Name = name };
                _jobs.Add(job);
            }

            job.Title = title;
            job.Schedule = schedule;
            job.CanRunNow = canRunNow;
        }
    }

    /// <summary>
    /// The registered jobs, in the order of registration.
    /// </summary>
    public IReadOnlyList<BackgroundJobStatus> List()
    {
        lock (_jobs)
        {
            return _jobs
                .Select(j => new BackgroundJobStatus(j.Name, j.Title, j.Schedule, j.CanRunNow, j.State, j.LastStartedUtc, j.LastDuration, j.Summary, j.RunRequested))
                .ToList();
        }
    }

    /// <summary>
    /// Records the start of a run.
    /// </summary>
    public BackgroundJobRun Start(string name)
    {
        lock (_jobs)
        {
            var job = GetJob(name);
            job.State = BackgroundJobState.Running;
            job.LastStartedUtc = _time.UtcNow;
            job.RunRequested = false;
        }

        return new BackgroundJobRun(this, name, Stopwatch.GetTimestamp());
    }

    /// <summary>
    /// Runs a job and records the run, which fails if <paramref name="run"/> throws; the
    /// exception is thrown again.
    /// </summary>
    /// <param name="name">The job's key.</param>
    /// <param name="run">The run, which returns what it did.</param>
    /// <param name="cancellationToken">Stops the run.</param>
    public async Task RunAsync(string name, Func<CancellationToken, Task<string>> run, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);

        var started = Start(name);
        string summary;
        try
        {
            summary = await run(cancellationToken);
        }
        catch (Exception e)
        {
            started.Failed(e);
            throw;
        }

        started.Succeeded(summary);
    }

    /// <summary>
    /// Records that the job is turned off.
    /// </summary>
    /// <param name="name">The job's key.</param>
    /// <param name="reason">Why, e.g. the setting that turns it off.</param>
    public void SetDisabled(string name, string reason)
    {
        lock (_jobs)
        {
            var job = GetJob(name);
            job.State = BackgroundJobState.Disabled;
            job.Summary = reason;
        }
    }

    /// <summary>
    /// Starts a job that can be started by an administrator: the job's wait in
    /// <see cref="WaitForNextRunAsync"/> ends now, or the job runs again right after the run it is in.
    /// </summary>
    /// <returns>False if there is no such job or it can't be started.</returns>
    public bool RequestRun(string name)
    {
        lock (_jobs)
        {
            var job = Find(name);
            if (job == null || !job.CanRunNow)
            {
                return false;
            }

            job.RunRequested = true;
            if (job.RunSignal.CurrentCount == 0)
            {
                job.RunSignal.Release();
            }

            return true;
        }
    }

    /// <summary>
    /// Ends the wait of a job in <see cref="WaitForNextRunAsync"/> because it has something to do,
    /// without an administrator's request. Does nothing when there is no such job.
    /// </summary>
    public void Wake(string name)
    {
        lock (_jobs)
        {
            var job = Find(name);
            if (job != null && job.RunSignal.CurrentCount == 0)
            {
                job.RunSignal.Release();
            }
        }
    }

    /// <summary>
    /// Whether an administrator asked for a run that has not started yet.
    /// </summary>
    public bool IsRunRequested(string name)
    {
        lock (_jobs)
        {
            return Find(name)?.RunRequested == true;
        }
    }

    /// <summary>
    /// Waits for <paramref name="delay"/>, or less if an administrator starts the job or
    /// <see cref="Wake"/> is called.
    /// </summary>
    /// <returns>True if the wait ended early.</returns>
    public async Task<bool> WaitForNextRunAsync(string name, TimeSpan delay, CancellationToken cancellationToken)
    {
        SemaphoreSlim signal;
        lock (_jobs)
        {
            signal = GetJob(name).RunSignal;
        }

        return await signal.WaitAsync(delay, cancellationToken);
    }

    internal void Finish(string name, long startTimestamp, BackgroundJobState state, string summary)
    {
        var duration = Stopwatch.GetElapsedTime(startTimestamp);
        lock (_jobs)
        {
            var job = GetJob(name);
            job.State = state;
            job.LastDuration = duration;
            job.Summary = summary;
        }
    }

    private Job GetJob(string name)
    {
        return Find(name) ?? throw new InvalidOperationException($"The background job '{name}' is not registered.");
    }

    private Job Find(string name)
    {
        return _jobs.Find(j => j.Name == name);
    }

    private sealed class Job
    {
        public string Name { get; init; }

        public string Title { get; set; }

        public string Schedule { get; set; }

        public bool CanRunNow { get; set; }

        public BackgroundJobState State { get; set; } = BackgroundJobState.NotRun;

        public DateTime? LastStartedUtc { get; set; }

        public TimeSpan? LastDuration { get; set; }

        public string Summary { get; set; }

        public bool RunRequested { get; set; }

        public SemaphoreSlim RunSignal { get; } = new(0, 1);
    }
}
