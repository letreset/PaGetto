using System;

namespace PaGetto.Core.Conda;

/// <summary>
/// A mirror's index of one subdir, kept as a file by <see cref="CondaIndexFiles"/>.
/// </summary>
public sealed class CondaUpstreamIndex
{
    /// <summary>
    /// The index, uncompressed; null when the mirror has no such subdir or could not be read.
    /// </summary>
    public string Path { get; init; }

    /// <summary>
    /// Identifies the content of <see cref="Path"/>, so indexes built from it can be reused.
    /// </summary>
    public string Id { get; init; }

    /// <summary>
    /// The mirror's <c>ETag</c> of the index, to revalidate it.
    /// </summary>
    public string ETag { get; init; }

    /// <summary>
    /// The feed settings the index was read with (<see cref="Entities.Feed.UpdatedAtUtc"/>).
    /// </summary>
    public DateTime FeedUpdatedAtUtc { get; init; }

    /// <summary>
    /// When the index expires and is revalidated.
    /// </summary>
    public DateTime ExpiresAtUtc { get; init; }
}
