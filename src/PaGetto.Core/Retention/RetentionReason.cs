namespace PaGetto.Core.Retention;

/// <summary>
/// Why the <see cref="RetentionCleaner"/> removes a version.
/// </summary>
public enum RetentionReason
{
    /// <summary>
    /// The version was stored from a mirror and not downloaded for the feed's
    /// <see cref="Entities.Feed.MirrorCacheRetentionDays"/>.
    /// </summary>
    UnusedMirror,

    /// <summary>
    /// The version is beyond the feed's retention limits.
    /// </summary>
    VersionLimits,
}
