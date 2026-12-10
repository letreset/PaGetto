using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using PaGetto.Core.Artifacts;
using PaGetto.Core.Entities;
using PaGetto.Core.Extensions;
using PaGetto.Core.Feeds;
using PaGetto.Core.Maven;
using PaGetto.Core.Upstream;

namespace PaGetto.Core.Generic;

public partial class GenericRepositoryService : IGenericRepositoryService
{
    // What an uploaded checksum file may have.
    private const long MaxChecksumBytes = 1024;

    private readonly IArtifactDatabase _artifacts;
    private readonly IArtifactStorageService _storage;
    private readonly MavenUpstreamClient _upstream;
    private readonly PackageMirrorLock _mirrorLock;
    private readonly IFeedSettingsResolver _feedSettings;
    private readonly SystemTime _time;
    private readonly ILogger<GenericRepositoryService> _logger;

    public GenericRepositoryService(
        IArtifactDatabase artifacts,
        IArtifactStorageService storage,
        MavenUpstreamClient upstream,
        PackageMirrorLock mirrorLock,
        IFeedSettingsResolver feedSettings,
        SystemTime time,
        ILogger<GenericRepositoryService> logger)
    {
        _artifacts = artifacts ?? throw new ArgumentNullException(nameof(artifacts));
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
        _upstream = upstream ?? throw new ArgumentNullException(nameof(upstream));
        _mirrorLock = mirrorLock ?? throw new ArgumentNullException(nameof(mirrorLock));
        _feedSettings = feedSettings ?? throw new ArgumentNullException(nameof(feedSettings));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<MavenContent> GetAsync(Feed feed, GenericPath path, bool countDownload, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (path.IsDirectory)
        {
            return null;
        }

        var filePath = path.ChecksumOf ?? path;
        var file = await FindFileOrNullAsync(feed, filePath, cancellationToken)
            ?? await MirrorAsync(feed, filePath, cancellationToken);

        if (file == null)
        {
            return null;
        }

        if (path.Checksum is { } checksum)
        {
            var text = MavenChecksums.GetValue(file, checksum);
            return new MavenContent { Stream = new MemoryStream(Encoding.UTF8.GetBytes(text)), ContentType = "text/plain" };
        }

        var name = filePath.PackageName;
        var stream = await _storage.GetFileStreamAsync(feed.Slug, name, GenericPath.Version, file.FileName, cancellationToken);
        if (stream == null)
        {
            LogStoredFileMissing(name, feed.Slug);
            return null;
        }

        if (countDownload)
        {
            await _artifacts.AddDownloadAsync(feed.Id, name, GenericPath.Version, cancellationToken);
        }

        return new MavenContent { Stream = stream, ContentType = "application/octet-stream", File = file };
    }

    public async Task<ArtifactFile> FindFileOrNullAsync(Feed feed, GenericPath path, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(feed);
        ArgumentNullException.ThrowIfNull(path);
        if (path.IsDirectory || path.Checksum != null)
        {
            return null;
        }

        var version = await _artifacts.FindVersionOrNullAsync(feed.Id, path.PackageName, GenericPath.Version, cancellationToken);
        if (version == null)
        {
            return null;
        }

        var files = await _artifacts.FindFilesAsync(feed.Id, path.PackageName, GenericPath.Version, cancellationToken);
        var file = files.FirstOrDefault();
        if (file != null)
        {
            file.ArtifactVersion = version;
        }

        return file;
    }

    public async Task<IReadOnlyList<GenericEntry>> ListAsync(Feed feed, GenericPath path, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(feed);
        ArgumentNullException.ThrowIfNull(path);

        var prefix = path.FilePath.Length == 0 ? string.Empty : path.FilePath.ToLowerInvariant() + "/";
        var depth = prefix.Count(c => c == '/');

        var files = new List<GenericEntry>();
        var folders = new Dictionary<string, GenericEntry>(StringComparer.OrdinalIgnoreCase);

        var versions = await _artifacts.FindAllVersionsAsync(feed.Id, cancellationToken);
        foreach (var version in versions)
        {
            var name = version.Artifact.Name;
            if (!name.StartsWith(prefix, StringComparison.Ordinal)
                || !string.Equals(version.Version, GenericPath.Version, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // The path as uploaded, when it is the stored name in another case.
            var uploaded = GenericManifest.GetPath(version.MetadataJson, name);
            var segments = (string.Equals(uploaded, name, StringComparison.OrdinalIgnoreCase) ? uploaded : name).Split('/');

            if (segments.Length == depth + 1)
            {
                files.Add(new GenericEntry
                {
                    Name = segments[^1],
                    Path = string.Join('/', segments),
                    Size = version.Size,
                    LastModifiedUtc = version.Published,
                    Downloads = version.Downloads,
                    CachedFrom = version.CachedFrom,
                });

                continue;
            }

            var folderName = segments[depth];
            folders.TryGetValue(folderName, out var folder);
            folders[folderName] = new GenericEntry
            {
                Name = folder?.Name ?? folderName,
                Path = folder?.Path ?? string.Join('/', segments.Take(depth + 1)),
                IsFolder = true,
                Size = (folder?.Size ?? 0) + version.Size,
                LastModifiedUtc = folder == null || version.Published > folder.LastModifiedUtc ? version.Published : folder.LastModifiedUtc,
            };
        }

        if (path.FilePath.Length > 0 && files.Count == 0 && folders.Count == 0)
        {
            return null;
        }

        return folders.Values.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .Concat(files.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
            .ToList();
    }

    public async Task<MavenPutResult> PutAsync(Feed feed, GenericPath path, Stream content, long maxBytes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(feed);
        ArgumentNullException.ThrowIfNull(path);
        if (path.IsDirectory)
        {
            return Invalid("A folder can't be uploaded; upload the files in it.");
        }

        if (path.Checksum is { } checksum)
        {
            return await CheckUploadedChecksumAsync(feed, path, checksum, content, cancellationToken);
        }

        ArtifactFileContent file;
        try
        {
            file = await ArtifactFileContent.ReadAsync(content, maxBytes, cancellationToken);
        }
        catch (ArtifactFileTooLargeException e)
        {
            return new MavenPutResult { Status = MavenPutStatus.TooLarge, Message = e.Message };
        }

        using (file)
        {
            var conflict = await FindPathConflictOrNullAsync(feed, path, cancellationToken);
            if (conflict != null)
            {
                return new MavenPutResult { Status = MavenPutStatus.Conflict, Message = conflict };
            }

            var name = path.PackageName;
            var existing = await FindFileOrNullAsync(feed, path, cancellationToken);
            if (existing != null)
            {
                // Clients retry uploads, and the same content again changes nothing.
                if (string.Equals(existing.Sha256, file.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    return new MavenPutResult { Status = MavenPutStatus.Success, StoredFile = true };
                }

                if (!_feedSettings.CanOverwrite(feed, isPrerelease: false))
                {
                    return new MavenPutResult
                    {
                        Status = MavenPutStatus.Conflict,
                        Message = $"{path.FilePath} already exists, and the feed does not allow overwriting it.",
                    };
                }

                // The new content is a new version of the path: uploaded now, not downloaded yet.
                await ArtifactPublisher.RemoveAsync(_artifacts, _storage, feed, name, GenericPath.Version, cancellationToken);
            }

            if (!await StoreAsync(feed, path, file, cachedFrom: null, published: _time.UtcNow, cancellationToken))
            {
                return new MavenPutResult { Status = MavenPutStatus.Conflict, Message = $"{path.FilePath} was uploaded by another request at the same time." };
            }

            LogPublished(path.FilePath, feed.Slug);

            return new MavenPutResult { Status = MavenPutStatus.Success, StoredFile = true };
        }
    }

    public async Task<bool> DeleteAsync(Feed feed, GenericPath path, string deletedBy, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(feed);
        ArgumentNullException.ThrowIfNull(path);
        if (path.IsDirectory || path.Checksum != null)
        {
            return false;
        }

        return await ArtifactPublisher.DeleteAsync(
            _artifacts, _storage, _feedSettings, feed, path.PackageName, GenericPath.Version, deletedBy, cancellationToken);
    }

    /// <summary>
    /// Adds a file's version and stores its content.
    /// </summary>
    /// <returns>False if another request added the file meanwhile.</returns>
    private async Task<bool> StoreAsync(
        Feed feed,
        GenericPath path,
        ArtifactFileContent content,
        string cachedFrom,
        DateTime published,
        CancellationToken cancellationToken)
    {
        var name = path.PackageName;

        // A file in the recycle bin makes room for the new one.
        await ArtifactPublisher.PurgeDeletedAsync(_artifacts, _storage, feed, name, GenericPath.Version, cancellationToken);

        var added = await _artifacts.AddVersionAsync(
            feed.Id,
            name,
            new ArtifactVersion
            {
                Version = GenericPath.Version,
                Listed = true,
                MetadataJson = GenericManifest.Create(path),
                ContentHash = content.Sha256,
                CachedFrom = cachedFrom,
                Published = published,
            },
            cancellationToken);

        if (added != ArtifactAddResult.Success)
        {
            return false;
        }

        content.Stream.Position = 0;
        await _storage.SaveFileAsync(feed.Slug, name, GenericPath.Version, path.FileName, content.Stream, cancellationToken);

        return await _artifacts.AddOrReplaceFileAsync(feed.Id, name, GenericPath.Version, content.ToArtifactFile(path.FileName, _time.UtcNow), cancellationToken);
    }

    /// <summary>
    /// Stores a file from the feed's mirrors in the feed.
    /// </summary>
    /// <returns>The stored file, or null if no mirror has it or it could not be stored.</returns>
    private async Task<ArtifactFile> MirrorAsync(Feed feed, GenericPath path, CancellationToken cancellationToken)
    {
        if (_feedSettings.GetMirrorOptions(feed).Count == 0)
        {
            return null;
        }

        using var mirrorLock = await _mirrorLock.AcquireAsync(feed.Id, path.PackageName, GenericPath.Version, cancellationToken);

        // A concurrent request may have stored the file while we waited for the lock.
        var stored = await FindFileOrNullAsync(feed, path, cancellationToken);
        if (stored != null)
        {
            return stored;
        }

        // A file can't be stored where the feed has a folder, or below one of its files.
        if (await FindPathConflictOrNullAsync(feed, path, cancellationToken) != null)
        {
            return null;
        }

        try
        {
            var maxBytes = _feedSettings.GetMaxPackageSizeBytes(feed);
            using var downloaded = await _upstream.DownloadFileOrNullAsync(feed, path.FilePath, maxBytes, cancellationToken);
            if (downloaded == null)
            {
                return null;
            }

            var source = downloaded.Mirror.PackageSource.AbsoluteUri;
            if (!await StoreAsync(feed, path, downloaded.Content, source, downloaded.LastModified ?? _time.UtcNow, cancellationToken))
            {
                return null;
            }

            LogMirrored(path.FilePath, downloaded.Mirror.PackageSource);

            return await FindFileOrNullAsync(feed, path, cancellationToken);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            LogMirrorFailed(e, path.FilePath);

            return null;
        }
    }

    /// <summary>
    /// Why a file can't be stored at a path, as a file system would refuse it: the path is a folder
    /// of the feed, or a folder above it is a file.
    /// </summary>
    /// <returns>The reason, or null if the path is free.</returns>
    private async Task<string> FindPathConflictOrNullAsync(Feed feed, GenericPath path, CancellationToken cancellationToken)
    {
        foreach (var folder in path.ParentFolders)
        {
            if (await _artifacts.FindVersionOrNullAsync(feed.Id, folder.ToLowerInvariant(), GenericPath.Version, cancellationToken) != null)
            {
                return $"{folder} is a file, so it can't have {path.FilePath}.";
            }
        }

        var folderPrefix = path.PackageName + "/";
        var names = await _artifacts.FindNamesAsync(feed.Id, cancellationToken);
        if (names.Any(n => n.StartsWith(folderPrefix, StringComparison.Ordinal)))
        {
            return $"{path.FilePath} is a folder.";
        }

        return null;
    }

    /// <summary>
    /// Checks an uploaded checksum against the stored file. A checksum of a file the feed doesn't
    /// have is ignored, since there is nothing to check it against.
    /// </summary>
    private async Task<MavenPutResult> CheckUploadedChecksumAsync(
        Feed feed,
        GenericPath path,
        MavenChecksum checksum,
        Stream content,
        CancellationToken cancellationToken)
    {
        string text;
        try
        {
            using var reader = new StreamReader(new LimitedReadStream(content, MaxChecksumBytes, () => new InvalidDataException()));
            text = await reader.ReadToEndAsync(cancellationToken);
        }
        catch (InvalidDataException)
        {
            return Invalid("The checksum file is too large.");
        }

        // The file is the hex checksum, sometimes followed by the file name.
        var uploaded = text.Trim().Split((char[])null, 2, StringSplitOptions.RemoveEmptyEntries) is [var first, ..] ? first : string.Empty;

        var file = await FindFileOrNullAsync(feed, path.ChecksumOf, cancellationToken);
        if (file == null)
        {
            return MavenPutResult.Success;
        }

        var expected = MavenChecksums.GetValue(file, checksum);
        if (!string.Equals(uploaded, expected, StringComparison.OrdinalIgnoreCase))
        {
            return Invalid($"The {checksum.ToString().ToUpperInvariant()} checksum {uploaded} does not match {path.ChecksumOf.FilePath}, which has {expected}.");
        }

        return MavenPutResult.Success;
    }

    private static MavenPutResult Invalid(string message)
    {
        return new MavenPutResult { Status = MavenPutStatus.Invalid, Message = message };
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Published generic file {Path} to feed {FeedSlug}")]
    private partial void LogPublished(string path, string feedSlug);

    [LoggerMessage(Level = LogLevel.Information, Message = "Mirrored generic file {Path} from {PackageSource}")]
    private partial void LogMirrored(string path, Uri packageSource);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to mirror generic file {Path}")]
    private partial void LogMirrorFailed(Exception exception, string path);

    [LoggerMessage(Level = LogLevel.Error, Message = "The stored generic file {PackageName} in feed {FeedSlug} is missing from storage")]
    private partial void LogStoredFileMissing(string packageName, string feedSlug);
}
