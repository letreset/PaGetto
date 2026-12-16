using System;
using System.Collections.Generic;
using PaGetto.Core.BackgroundJobs;
using PaGetto.Core.Entities;

namespace PaGetto.Core.Replication;

/// <summary>
/// The feeds to replicate before their interval is over: one that is pushed, because it changed, or
/// one that follows another, because that one's webhook said it changed. Singleton.
/// </summary>
public class ReplicationTrigger
{
    private readonly BackgroundJobMonitor _jobs;
    private readonly HashSet<(string Slug, ReplicationMode Mode)> _requests = [];

    public ReplicationTrigger(BackgroundJobMonitor jobs)
    {
        _jobs = jobs ?? throw new ArgumentNullException(nameof(jobs));
    }

    /// <summary>
    /// Asks for a replication of a feed if it is replicated in that direction. Changes made
    /// before it starts are replicated together.
    /// </summary>
    public void Request(string feedSlug, ReplicationMode mode)
    {
        lock (_requests)
        {
            _requests.Add((feedSlug, mode));
        }

        _jobs.Wake(ReplicationService.JobName);
    }

    /// <summary>
    /// Takes the requests made since the last call.
    /// </summary>
    public IReadOnlySet<(string Slug, ReplicationMode Mode)> Take()
    {
        lock (_requests)
        {
            var taken = new HashSet<(string Slug, ReplicationMode Mode)>(_requests);
            _requests.Clear();

            return taken;
        }
    }
}
