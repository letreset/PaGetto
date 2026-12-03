using System;

namespace PaGetto.Core.Backup;

/// <summary>
/// What a backup archive holds, stored in the archive next to the content.
/// </summary>
public class BackupManifest
{
    /// <summary>
    /// The format of the archives this version of PaGetto writes.
    /// </summary>
    public const int CurrentFormatVersion = 1;

    public int FormatVersion { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    /// <summary>
    /// The <c>Database:Type</c> of the server that took the backup.
    /// </summary>
    public string DatabaseType { get; set; }

    /// <summary>
    /// Whether the archive holds the database. Only a SQLite database is backed up; a server
    /// database is backed up with its own tools.
    /// </summary>
    public bool IncludesDatabase { get; set; }

    /// <summary>
    /// The number of files of the storage in the archive.
    /// </summary>
    public int StorageFileCount { get; set; }

    /// <summary>
    /// The files of the storage that were listed but could not be read, usually because they
    /// were deleted while the backup ran.
    /// </summary>
    public int SkippedStorageFileCount { get; set; }
}
