using System;

namespace PaGetto.Core.BackgroundJobs;

/// <summary>
/// A background job as the admin page shows it.
/// </summary>
/// <param name="Name">The job's key, e.g. <c>retention-cleanup</c>.</param>
/// <param name="Title">The job's display name.</param>
/// <param name="Schedule">When the job runs, in words.</param>
/// <param name="CanRunNow">Whether an administrator can start the job.</param>
/// <param name="State">What the job is doing, or how its last run ended.</param>
/// <param name="LastStartedUtc">When the last run started, or null if it hasn't run.</param>
/// <param name="LastDuration">How long the last finished run took, or null.</param>
/// <param name="Summary">What the last run did, why it failed, or why the job is off.</param>
/// <param name="RunRequested">Whether an administrator started the job and it hasn't begun yet.</param>
public record BackgroundJobStatus(
    string Name,
    string Title,
    string Schedule,
    bool CanRunNow,
    BackgroundJobState State,
    DateTime? LastStartedUtc,
    TimeSpan? LastDuration,
    string Summary,
    bool RunRequested);
