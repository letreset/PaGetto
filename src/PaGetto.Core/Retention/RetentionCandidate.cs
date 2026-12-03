namespace PaGetto.Core.Retention;

/// <summary>
/// A version that the <see cref="RetentionCleaner"/> removes on its next run.
/// </summary>
/// <param name="PackageId">The package id, or the artifact's normalized name.</param>
/// <param name="Version">The version as stored.</param>
/// <param name="Reason">Why the version is removed.</param>
/// <param name="Size">The size of the version's archive in bytes, or null when it is not known.</param>
public sealed record RetentionCandidate(string PackageId, string Version, RetentionReason Reason, long? Size);
