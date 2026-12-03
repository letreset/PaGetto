using System.Collections.Generic;

namespace PaGetto.Core.Backup;

/// <summary>
/// The outcome of <see cref="StorageConsistencyChecker.CheckAsync"/>.
/// </summary>
public class StorageConsistencyReport
{
    /// <summary>
    /// The package versions in the database whose content is not in the storage, each as the
    /// missing path followed by the feed, package and version.
    /// </summary>
    public IReadOnlyList<string> MissingContent { get; init; } = [];

    /// <summary>
    /// The paths in the storage that no package version in the database points at.
    /// </summary>
    public IReadOnlyList<string> OrphanedContent { get; init; } = [];

    public bool IsConsistent => MissingContent.Count == 0 && OrphanedContent.Count == 0;
}
