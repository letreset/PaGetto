using System;
using System.Collections.Generic;
using System.Data.Common;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using PaGetto.Core.Configuration;
using PaGetto.Core.Entities;
using PaGetto.Core.Extensions;
using PaGetto.Core.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace PaGetto.Core.Backup;

/// <summary>
/// Writes the database and the storage into one archive, and restores them from it. The
/// database is copied first, as one snapshot, and the storage after it: content added
/// meanwhile is then only extra content, which <see cref="StorageConsistencyChecker"/> reports
/// as orphaned. Only a SQLite database goes into the archive. Scoped.
/// </summary>
public partial class BackupService
{
    private const string ManifestEntryName = "manifest.json";
    private const string DatabaseEntryName = "database/pagetto.db";
    private const string StorageEntryPrefix = "storage/";
    private const string ContentType = "binary/octet-stream";

    // A file up to this size is restored from memory, a larger one through a temporary file.
    private const long MaxBufferedFileSize = 16 * 1024 * 1024;

    private static readonly JsonSerializerOptions ManifestJsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    private readonly IContext _context;
    private readonly IStorageService _storage;
    private readonly IOptionsSnapshot<DatabaseOptions> _database;
    private readonly SystemTime _time;
    private readonly ILogger<BackupService> _logger;

    public BackupService(
        IContext context,
        IStorageService storage,
        IOptionsSnapshot<DatabaseOptions> database,
        SystemTime time,
        ILogger<BackupService> logger)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(storage);
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);

        _context = context;
        _storage = storage;
        _database = database;
        _time = time;
        _logger = logger;
    }

    /// <summary>
    /// Whether the configured database is SQLite, so the backup holds it.
    /// </summary>
    public bool IncludesDatabase => IsSqlite(_database.Value);

    /// <summary>
    /// Writes a backup of the running server into <paramref name="output"/>.
    /// </summary>
    public async Task<BackupManifest> CreateAsync(Stream output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(output);

        var manifest = new BackupManifest
        {
            FormatVersion = BackupManifest.CurrentFormatVersion,
            CreatedAtUtc = _time.UtcNow,
            DatabaseType = _database.Value.Type,
            IncludesDatabase = IncludesDatabase,
        };

        using var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);

        if (manifest.IncludesDatabase)
        {
            await WriteDatabaseAsync(archive, cancellationToken);
        }

        await foreach (var path in _storage.ListAsync(string.Empty, cancellationToken))
        {
            if (await WriteStorageFileAsync(archive, path, cancellationToken))
            {
                manifest.StorageFileCount++;
            }
            else
            {
                manifest.SkippedStorageFileCount++;
            }
        }

        var entry = archive.CreateEntry(ManifestEntryName, CompressionLevel.Optimal);
        await using (var stream = entry.Open())
        {
            await JsonSerializer.SerializeAsync(stream, manifest, ManifestJsonOptions, cancellationToken);
        }

        return manifest;
    }

    /// <summary>
    /// Restores a backup written by <see cref="CreateAsync"/>. The server must be stopped.
    /// </summary>
    /// <param name="input">The archive.</param>
    /// <param name="overwrite">
    /// Whether to replace an existing SQLite database file and storage files that have other content.
    /// </param>
    /// <param name="cancellationToken">A token to cancel the task.</param>
    /// <exception cref="InvalidDataException">The input is not a backup this version can read.</exception>
    /// <exception cref="InvalidOperationException">The backup does not fit the configured database.</exception>
    public async Task<BackupRestoreResult> RestoreAsync(Stream input, bool overwrite, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);

        using var archive = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: true);
        var manifest = await ReadManifestAsync(archive, cancellationToken);

        if (manifest.IncludesDatabase)
        {
            await RestoreDatabaseAsync(archive, overwrite, cancellationToken);
        }

        var stored = 0;
        var conflicts = new List<string>();
        foreach (var entry in archive.Entries)
        {
            if (!entry.FullName.StartsWith(StorageEntryPrefix, StringComparison.Ordinal) || entry.FullName.EndsWith('/'))
            {
                continue;
            }

            var path = entry.FullName[StorageEntryPrefix.Length..];
            if (await RestoreStorageFileAsync(entry, path, overwrite, cancellationToken))
            {
                stored++;
            }
            else
            {
                conflicts.Add(path);
                LogRestoreConflict(path);
            }
        }

        return new BackupRestoreResult
        {
            Manifest = manifest,
            DatabaseRestored = manifest.IncludesDatabase,
            StorageFileCount = stored,
            ConflictingFiles = conflicts,
        };
    }

    private async Task WriteDatabaseAsync(ZipArchive archive, CancellationToken cancellationToken)
    {
        // VACUUM INTO copies the database as one read transaction, so the copy is consistent
        // while the server keeps writing.
        var snapshot = Path.Combine(Path.GetTempPath(), $"pagetto-backup-{Guid.NewGuid():N}.db");
        try
        {
            await _context.Database.ExecuteSqlAsync($"VACUUM INTO {snapshot}", cancellationToken);

            var entry = archive.CreateEntry(DatabaseEntryName, CompressionLevel.Fastest);
            await using var target = entry.Open();
            await using var source = File.OpenRead(snapshot);
            await source.CopyToAsync(target, cancellationToken);
        }
        finally
        {
            File.Delete(snapshot);
        }
    }

    private async Task<bool> WriteStorageFileAsync(ZipArchive archive, string path, CancellationToken cancellationToken)
    {
        Stream content;
        try
        {
            content = await _storage.GetAsync(path, cancellationToken);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Usually deleted since it was listed.
            LogStorageFileSkipped(e, path);
            return false;
        }

        if (content == null)
        {
            LogStorageFileSkipped(null, path);
            return false;
        }

        await using (content)
        {
            // Packages are compressed already.
            var entry = archive.CreateEntry(StorageEntryPrefix + path, CompressionLevel.NoCompression);
            await using var target = entry.Open();
            await content.CopyToAsync(target, cancellationToken);
        }

        return true;
    }

    private static async Task<BackupManifest> ReadManifestAsync(ZipArchive archive, CancellationToken cancellationToken)
    {
        var entry = archive.GetEntry(ManifestEntryName)
            ?? throw new InvalidDataException($"The archive has no {ManifestEntryName}, so it is not a PaGetto backup.");

        await using var stream = entry.Open();
        var manifest = await JsonSerializer.DeserializeAsync<BackupManifest>(stream, ManifestJsonOptions, cancellationToken)
            ?? throw new InvalidDataException($"The archive's {ManifestEntryName} is empty.");

        if (manifest.FormatVersion is < 1 or > BackupManifest.CurrentFormatVersion)
        {
            throw new InvalidDataException(
                $"The backup has format version {manifest.FormatVersion}; this version of PaGetto reads up to {BackupManifest.CurrentFormatVersion}.");
        }

        return manifest;
    }

    private async Task RestoreDatabaseAsync(ZipArchive archive, bool overwrite, CancellationToken cancellationToken)
    {
        if (!IsSqlite(_database.Value))
        {
            throw new InvalidOperationException(
                $"The backup holds a SQLite database, but Database:Type is {_database.Value.Type}.");
        }

        var entry = archive.GetEntry(DatabaseEntryName)
            ?? throw new InvalidDataException($"The archive has no {DatabaseEntryName}.");

        var path = GetSqliteFilePath(_database.Value.ConnectionString);
        if (File.Exists(path) && !overwrite)
        {
            throw new InvalidOperationException(
                $"The database {path} exists. Restore into a new location, or allow the restore to replace it.");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path));

        var temporary = path + ".restoring";
        await using (var target = File.Create(temporary))
        await using (var source = entry.Open())
        {
            await source.CopyToAsync(target, cancellationToken);
        }

        // The journal files belong to the replaced database.
        File.Delete(path + "-wal");
        File.Delete(path + "-shm");
        File.Delete(path + "-journal");
        File.Move(temporary, path, overwrite: true);
    }

    private async Task<bool> RestoreStorageFileAsync(ZipArchiveEntry entry, string path, bool overwrite, CancellationToken cancellationToken)
    {
        // The storage providers read the content again to compare it with stored content.
        await using Stream content = entry.Length <= MaxBufferedFileSize
            ? new MemoryStream()
            : new FileStream(Path.GetTempFileName(), FileMode.Create, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose);

        await using (var source = entry.Open())
        {
            await source.CopyToAsync(content, cancellationToken);
        }

        content.Position = 0;
        var result = await _storage.PutAsync(path, content, ContentType, cancellationToken);
        if (result != StoragePutResult.Conflict)
        {
            return true;
        }

        if (!overwrite)
        {
            return false;
        }

        await _storage.DeleteAsync(path, cancellationToken);
        content.Position = 0;
        return await _storage.PutAsync(path, content, ContentType, cancellationToken) != StoragePutResult.Conflict;
    }

    private static bool IsSqlite(DatabaseOptions options)
    {
        return string.Equals(options.Type, "Sqlite", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The file of a SQLite connection string, from its <c>Data Source</c> (or <c>DataSource</c>,
    /// <c>Filename</c>).
    /// </summary>
    internal static string GetSqliteFilePath(string connectionString)
    {
        var builder = new DbConnectionStringBuilder { ConnectionString = connectionString };
        foreach (var key in new[] { "Data Source", "DataSource", "Filename" })
        {
            if (builder.TryGetValue(key, out var value) && value is string file && !string.IsNullOrWhiteSpace(file))
            {
                if (file == ":memory:")
                {
                    break;
                }

                return Path.GetFullPath(file);
            }
        }

        throw new InvalidOperationException("Database:ConnectionString names no SQLite database file.");
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Skipped {Path}, which could not be read from the storage")]
    private partial void LogStorageFileSkipped(Exception exception, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Kept {Path}, which the storage already has with other content")]
    private partial void LogRestoreConflict(string path);
}
