using System;

namespace PaGetto.Core.BackgroundJobs;

/// <summary>
/// A run of a background job, started by <see cref="BackgroundJobMonitor.Start"/>. Call
/// <see cref="Succeeded"/> or <see cref="Failed(string)"/> when it ends.
/// </summary>
public class BackgroundJobRun
{
    private readonly BackgroundJobMonitor _monitor;
    private readonly string _name;
    private readonly long _startTimestamp;

    internal BackgroundJobRun(BackgroundJobMonitor monitor, string name, long startTimestamp)
    {
        _monitor = monitor;
        _name = name;
        _startTimestamp = startTimestamp;
    }

    /// <param name="summary">What the run did, e.g. <c>Removed 12 versions</c>.</param>
    public void Succeeded(string summary)
    {
        _monitor.Finish(_name, _startTimestamp, BackgroundJobState.Succeeded, summary);
    }

    /// <param name="error">Why the run failed.</param>
    public void Failed(string error)
    {
        _monitor.Finish(_name, _startTimestamp, BackgroundJobState.Failed, error);
    }

    /// <param name="exception">The exception that ended the run.</param>
    public void Failed(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        Failed(exception.Message);
    }
}
