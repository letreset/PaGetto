using System;

namespace PaGetto.Core.Generic;

/// <summary>
/// A file or folder of a folder of a generic feed, as <see cref="IGenericRepositoryService.ListAsync"/> lists it.
/// </summary>
public sealed class GenericEntry
{
    /// <summary>
    /// The name of the file or folder, the last segment of <see cref="Path"/>.
    /// </summary>
    public string Name { get; init; }

    /// <summary>
    /// The path below <c>files/</c>, as it was uploaded, without a trailing slash.
    /// </summary>
    public string Path { get; init; }

    public bool IsFolder { get; init; }

    /// <summary>
    /// The size of a file in bytes; for a folder, the total of the files below it.
    /// </summary>
    public long Size { get; init; }

    /// <summary>
    /// When a file was last uploaded or mirrored; for a folder, the latest of the files below it.
    /// </summary>
    public DateTime LastModifiedUtc { get; init; }

    /// <summary>
    /// How often a file was downloaded. Zero for a folder.
    /// </summary>
    public long Downloads { get; init; }

    /// <summary>
    /// The mirror a file was stored from, or null when it was uploaded to the feed.
    /// </summary>
    public string CachedFrom { get; init; }
}
