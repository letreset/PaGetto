using System.Collections.Generic;

namespace PaGetto.Core.Backup;

/// <summary>
/// The outcome of <see cref="BackupService.RestoreAsync"/>.
/// </summary>
public class BackupRestoreResult
{
    public BackupManifest Manifest { get; init; }

    public bool DatabaseRestored { get; init; }

    /// <summary>
    /// The files written to the storage, or already there with the same content.
    /// </summary>
    public int StorageFileCount { get; init; }

    /// <summary>
    /// The files the storage already had with other content, and kept.
    /// </summary>
    public IReadOnlyList<string> ConflictingFiles { get; init; } = [];
}
