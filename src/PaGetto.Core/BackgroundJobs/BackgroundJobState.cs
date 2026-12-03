namespace PaGetto.Core.BackgroundJobs;

/// <summary>
/// What a background job is doing, or how its last run ended.
/// </summary>
public enum BackgroundJobState
{
    /// <summary>
    /// The job hasn't run since the server started.
    /// </summary>
    NotRun,

    Running,

    Succeeded,

    Failed,

    /// <summary>
    /// The job is turned off by the configuration.
    /// </summary>
    Disabled,
}
