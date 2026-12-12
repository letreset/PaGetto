using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpZipLib.BZip2;
using Microsoft.Extensions.Logging;
using PaGetto.Core.Artifacts;
using PaGetto.Core.Entities;
using PaGetto.Core.Extensions;
using PaGetto.Core.Feeds;
using PaGetto.Core.MaliciousPackages;
using PaGetto.Core.Upstream;
using ZstdSharp;

namespace PaGetto.Core.Conda;

public partial class CondaChannelService : ICondaChannelService
{
    // The length of the description column.
    private const int MaxDescriptionLength = 4000;

    // Fast levels: the merged index of a mirror such as conda-forge is hundreds of MiB.
    private const int ZstdLevel = 3;
    private const int Bzip2BlockSize = 9;

    private readonly IArtifactDatabase _artifacts;
    private readonly IArtifactStorageService _storage;
    private readonly CondaUpstreamClient _upstream;
    private readonly CondaIndexFiles _files;
    private readonly ArtifactIndexCache _indexes;
    private readonly PackageMirrorLock _mirrorLock;
    private readonly IFeedSettingsResolver _feedSettings;
    private readonly SystemTime _time;
    private readonly MaliciousPackageGuard _malicious;
    private readonly ILogger<CondaChannelService> _logger;

    public CondaChannelService(
        IArtifactDatabase artifacts,
        IArtifactStorageService storage,
        CondaUpstreamClient upstream,
        CondaIndexFiles files,
        ArtifactIndexCache indexes,
        PackageMirrorLock mirrorLock,
        IFeedSettingsResolver feedSettings,
        SystemTime time,
        MaliciousPackageGuard malicious,
        ILogger<CondaChannelService> logger)
    {
        _artifacts = artifacts ?? throw new ArgumentNullException(nameof(artifacts));
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
        _upstream = upstream ?? throw new ArgumentNullException(nameof(upstream));
        _files = files ?? throw new ArgumentNullException(nameof(files));
        _indexes = indexes ?? throw new ArgumentNullException(nameof(indexes));
        _mirrorLock = mirrorLock ?? throw new ArgumentNullException(nameof(mirrorLock));
        _feedSettings = feedSettings ?? throw new ArgumentNullException(nameof(feedSettings));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _malicious = malicious ?? throw new ArgumentNullException(nameof(malicious));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<CondaIndexFile> GetIndexAsync(Feed feed, string subdir, CondaIndexFormat format, CancellationToken cancellationToken)
    {
        if (!CondaNames.KnownSubdirs.Contains(subdir))
        {
            return null;
        }

        var feedIndex = await GetFeedIndexAsync(feed, cancellationToken);
        var ownIndex = feedIndex.Subdirs.GetValueOrDefault(subdir) ?? CondaRepodata.Write(subdir, []);

        var mirrors = _feedSettings.GetMirrorOptions(feed).Count == 0
            ? []
            : await _upstream.GetIndexesAsync(feed, subdir, cancellationToken);

        if (mirrors.Count == 0)
        {
            // Small enough for memory, and cached with the feed's other indexes.
            var content = format == CondaIndexFormat.Json
                ? ownIndex
                : await _indexes.GetOrBuildAsync(
                    feed,
                    $"conda/{subdir}/{format}",
                    ArtifactIndexCache.LocalIndexDuration,
                    () => Task.FromResult(Compress(ownIndex, format)));

            return new CondaIndexFile { Content = content, ETag = $"{Hash(ownIndex)}-{format}".ToLowerInvariant() };
        }

        // The index of a mirror is too large for memory: the merged index is a file, built again
        // when the feed's packages or a mirror's index change.
        var buildKey = Hash(Encoding.UTF8.GetBytes($"{feedIndex.Hash}|{string.Join('|', mirrors.Select(m => m.Id))}"));
        var slot = $"merged/{feed.Id}/{subdir}/";

        var jsonPath = await _files.GetOrBuildAsync(
            slot + CondaIndexFormat.Json,
            buildKey,
            path => Task.Run(() => WriteMergedIndex(path, subdir, ownIndex, mirrors, feedIndex)),
            cancellationToken);

        var indexPath = format == CondaIndexFormat.Json
            ? jsonPath
            : await _files.GetOrBuildAsync(
                slot + format,
                buildKey,
                path => CompressFileAsync(jsonPath, path, format),
                cancellationToken);

        return new CondaIndexFile { Path = indexPath, ETag = $"{buildKey}-{format}".ToLowerInvariant() };
    }

    public async Task<CondaDownload> DownloadOrNullAsync(Feed feed, string subdir, string fileName, bool countDownload, CancellationToken cancellationToken)
    {
        if (!CondaNames.KnownSubdirs.Contains(subdir) || !CondaFileName.TryParse(fileName, out var parsed))
        {
            return null;
        }

        var name = parsed.Name;
        var local = await _artifacts.FindVersionOrNullAsync(feed.Id, name, parsed.Version.Text, cancellationToken);
        await _malicious.EnsureAllowedAsync(feed, name, parsed.Version.Text, local, cancellationToken);

        var path = CondaFileName.GetPath(subdir, fileName);
        var file = local == null ? null : await FindStoredFileAsync(feed, name, local.Version, path, cancellationToken);
        if (file == null && (local == null || local.CachedFrom != null) && _feedSettings.GetMirrorOptions(feed).Count > 0)
        {
            // The mirrors' packages of a name published to the feed are not served (dependency confusion).
            var feedIndex = await GetFeedIndexAsync(feed, cancellationToken);
            if (!feedIndex.PublishedNames.Contains(name))
            {
                file = await MirrorAsync(feed, subdir, parsed, cancellationToken);
            }
        }

        if (file == null)
        {
            return null;
        }

        var version = file.ArtifactVersion?.Version ?? local?.Version ?? parsed.Version.Text;
        var stream = await _storage.GetFileStreamAsync(feed.Slug, name, version, file.FileName, cancellationToken);
        if (stream == null)
        {
            LogStoredFileMissing(file.FileName, name, version, feed.Slug);
            return null;
        }

        if (countDownload)
        {
            await _artifacts.AddDownloadAsync(feed.Id, name, version, cancellationToken);
        }

        return new CondaDownload { Stream = stream, File = file };
    }

    public async Task<CondaUploadResult> UploadAsync(Feed feed, string subdir, string fileName, Stream content, long maxBytes, CancellationToken cancellationToken)
    {
        if (!CondaFileName.TryParse(fileName, out var parsed))
        {
            return Invalid(null, null, $"'{fileName}' is not the file name of a conda package: {{name}}-{{version}}-{{build}}.conda or .tar.bz2, with a lowercase name.");
        }

        var name = parsed.Name;
        var version = parsed.Version.Text;
        if (!CondaNames.KnownSubdirs.Contains(subdir))
        {
            return Invalid(name, version, $"'{subdir}' is not a subdir conda knows, such as noarch, linux-64 or win-64.");
        }

        ArtifactFileContent upload;
        try
        {
            upload = await ArtifactFileContent.ReadAsync(content, maxBytes, cancellationToken);
        }
        catch (ArtifactFileTooLargeException e)
        {
            return new CondaUploadResult { Status = CondaUploadStatus.TooLarge, Name = name, Version = version, Message = e.Message };
        }

        using (upload)
        {
            CondaArchive archive;
            try
            {
                archive = await CondaArchiveReader.ReadAsync(upload.Stream, parsed, cancellationToken);
                CheckIndex(archive.Index, parsed, subdir);
            }
            catch (InvalidCondaPackageException e)
            {
                LogUploadRejected(e, fileName, feed.Slug);
                return Invalid(name, version, e.Message);
            }

            var path = CondaFileName.GetPath(subdir, fileName);
            var local = await _artifacts.FindVersionOrNullAsync(feed.Id, name, version, cancellationToken);
            var existing = local == null ? null : await FindStoredFileAsync(feed, name, local.Version, path, cancellationToken);
            if (existing != null)
            {
                // Clients retry uploads, and the same file again changes nothing.
                if (string.Equals(existing.Sha256, upload.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    return new CondaUploadResult { Status = CondaUploadStatus.Success, Name = name, Version = version };
                }

                if (!_feedSettings.CanOverwrite(feed, parsed.Version.IsPrerelease))
                {
                    return new CondaUploadResult
                    {
                        Status = CondaUploadStatus.AlreadyExists,
                        Name = name,
                        Version = version,
                        Message = $"{path} already exists, and the feed does not allow overwriting it.",
                    };
                }
            }

            var entry = (JsonObject)archive.Index.DeepClone();
            entry["md5"] = upload.Md5;
            entry["sha256"] = upload.Sha256;
            entry["size"] = upload.Size;

            var stored = await StoreAsync(feed, parsed, subdir, upload, entry, archive.About, cachedFrom: null, published: _time.UtcNow, cancellationToken);
            if (stored == null)
            {
                return new CondaUploadResult
                {
                    Status = CondaUploadStatus.AlreadyExists,
                    Name = name,
                    Version = version,
                    Message = "The version was deleted or quarantined while the package was uploaded.",
                };
            }

            LogPublished(path, name, version, feed.Slug);
            return new CondaUploadResult { Status = CondaUploadStatus.Success, Name = name, Version = version };
        }
    }

    /// <summary>
    /// Stores a package file of the feed's mirrors in the feed.
    /// </summary>
    /// <returns>The stored file, or null if no mirror has it or it could not be stored.</returns>
    private async Task<ArtifactFile> MirrorAsync(Feed feed, string subdir, CondaFileName fileName, CancellationToken cancellationToken)
    {
        var found = await _upstream.FindEntryAsync(feed, subdir, fileName.FileName, cancellationToken);
        if (found is not { } upstream)
        {
            return null;
        }

        var path = CondaFileName.GetPath(subdir, fileName.FileName);
        using var mirrorLock = await _mirrorLock.AcquireAsync(feed.Id, fileName.Name, $"{fileName.Version.Text}/{path}", cancellationToken);

        // A concurrent request may have stored the file while we waited for the lock.
        var local = await _artifacts.FindVersionOrNullAsync(feed.Id, fileName.Name, fileName.Version.Text, cancellationToken);
        var stored = local == null ? null : await FindStoredFileAsync(feed, fileName.Name, local.Version, path, cancellationToken);
        if (stored != null)
        {
            return stored;
        }

        try
        {
            using var content = await _upstream.DownloadOrNullAsync(
                feed, upstream.Mirror, subdir, fileName.FileName, upstream.Entry, _feedSettings.GetMaxPackageSizeBytes(feed), cancellationToken);
            if (content == null)
            {
                return null;
            }

            // The metadata is only needed for the package page, so a file without it is still served.
            JsonObject about = null;
            try
            {
                about = (await CondaArchiveReader.ReadAsync(content.Stream, fileName, cancellationToken)).About;
            }
            catch (InvalidCondaPackageException e)
            {
                LogMirroredMetadataUnreadable(e, path, upstream.Mirror.PackageSource);
            }

            // The mirror's entry is kept as it is, since channels patch their entries (dependencies
            // found to be wrong after a build); only what it lacks is added.
            var entry = (JsonObject)upstream.Entry.DeepClone();
            entry["md5"] ??= content.Md5;
            entry["sha256"] ??= content.Sha256;
            entry["size"] ??= content.Size;

            var record = new CondaPackageRecord { Subdir = subdir, FileName = fileName.FileName, Entry = entry };
            var file = await StoreAsync(
                feed,
                fileName,
                subdir,
                content,
                entry,
                about,
                cachedFrom: upstream.Mirror.PackageSource.AbsoluteUri,
                published: record.Timestamp ?? _time.UtcNow,
                cancellationToken);

            if (file != null)
            {
                LogMirrored(path, upstream.Mirror.PackageSource);
            }

            return file;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            LogMirrorFailed(e, path, upstream.Mirror.PackageSource);
            return null;
        }
    }

    /// <summary>
    /// Stores a package file, creating its version or adding the file's entry to its manifest.
    /// </summary>
    /// <returns>The stored file, or null if its version was deleted or quarantined meanwhile.</returns>
    private async Task<ArtifactFile> StoreAsync(
        Feed feed,
        CondaFileName fileName,
        string subdir,
        ArtifactFileContent content,
        JsonObject entry,
        JsonObject about,
        string cachedFrom,
        DateTime published,
        CancellationToken cancellationToken)
    {
        var name = fileName.Name;
        var path = CondaFileName.GetPath(subdir, fileName.FileName);

        // The manifest has every file's entry, so the files of a version are added one at a time.
        using var versionLock = await _mirrorLock.AcquireAsync(feed.Id, name, "manifest/" + fileName.Version.Text, cancellationToken);

        var existing = await _artifacts.FindVersionOrNullAsync(feed.Id, name, fileName.Version.Text, cancellationToken);
        var version = existing?.Version ?? fileName.Version.Text;
        if (existing == null)
        {
            var manifest = CondaManifest.Create(name, version, about);
            var summary = CondaManifest.Parse(manifest.ToJsonString()).Summary;

            var readme = about?["description"] is JsonValue description && description.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text)
                ? text
                : null;
            if (readme != null)
            {
                using var readmeStream = new MemoryStream(Encoding.UTF8.GetBytes(readme));
                await _storage.SaveReadmeAsync(feed.Slug, name, version, readmeStream, cancellationToken);
            }

            await _artifacts.AddVersionAsync(
                feed.Id,
                name,
                new ArtifactVersion
                {
                    Version = version,
                    IsPrerelease = fileName.Version.IsPrerelease,
                    Listed = true,
                    Description = summary?.Length > MaxDescriptionLength ? summary[..MaxDescriptionLength] : summary,
                    MetadataJson = CondaManifest.AddFile(manifest, path, entry),
                    HasReadme = readme != null,
                    CachedFrom = cachedFrom,
                    Published = published,
                },
                cancellationToken);
        }
        else
        {
            var manifest = CondaManifest.ParseObjectOrNull(existing.MetadataJson) ?? CondaManifest.Create(name, version, about);
            await _artifacts.UpdateManifestAsync(feed.Id, name, version, existing.Description, CondaManifest.AddFile(manifest, path, entry), cancellationToken);
        }

        content.Stream.Position = 0;
        await _storage.SaveFileAsync(feed.Slug, name, version, path, content.Stream, cancellationToken);

        var file = content.ToArtifactFile(path, _time.UtcNow);
        return await _artifacts.AddOrReplaceFileAsync(feed.Id, name, version, file, cancellationToken) ? file : null;
    }

    /// <summary>
    /// What the feed's indexes are built from, cached until a package of the feed changes.
    /// </summary>
    private async Task<CondaFeedIndex> GetFeedIndexAsync(Feed feed, CancellationToken cancellationToken)
    {
        return await _indexes.GetOrBuildAsync(
            feed,
            "conda/feed-index",
            ArtifactIndexCache.LocalIndexDuration,
            async () => BuildFeedIndex(await _artifacts.FindAllVersionsAsync(feed.Id, cancellationToken)),
            index => index.Size);
    }

    private static CondaFeedIndex BuildFeedIndex(IReadOnlyList<ArtifactVersion> versions)
    {
        var listed = versions.Where(v => v.Listed).SelectMany(v => CondaManifest.Parse(v.MetadataJson).Files).ToList();
        var subdirs = listed
            .Select(r => r.Subdir)
            .Distinct(StringComparer.Ordinal)
            .Where(CondaNames.KnownSubdirs.Contains)
            .ToDictionary(s => s, s => CondaRepodata.Write(s, listed), StringComparer.Ordinal);

        var published = versions.Where(v => v.CachedFrom == null).Select(v => v.Artifact.Name).ToHashSet(StringComparer.Ordinal);
        var unlisted = versions.Where(v => !v.Listed).Select(v => $"{v.Artifact.Name}/{v.Version}".ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var (subdir, index) in subdirs.OrderBy(s => s.Key, StringComparer.Ordinal))
        {
            hash.AppendData(Encoding.UTF8.GetBytes(subdir + "\n"));
            hash.AppendData(index);
        }

        hash.AppendData(Encoding.UTF8.GetBytes("\n" + string.Join(',', published.Order(StringComparer.Ordinal))));
        hash.AppendData(Encoding.UTF8.GetBytes("\n" + string.Join(',', unlisted.Order(StringComparer.Ordinal))));

        return new CondaFeedIndex
        {
            Subdirs = subdirs,
            PublishedNames = published,
            UnlistedVersions = unlisted,
            Hash = Convert.ToHexStringLower(hash.GetHashAndReset()),
            Size = subdirs.Values.Sum(i => (long)i.Length) + ((published.Count + unlisted.Count) * 64L),
        };
    }

    private static void WriteMergedIndex(string path, string subdir, byte[] ownIndex, IReadOnlyList<CondaUpstreamIndex> mirrors, CondaFeedIndex feedIndex)
    {
        Func<string, bool> include = fileName =>
        {
            if (feedIndex.PublishedNames.Count == 0 && feedIndex.UnlistedVersions.Count == 0)
            {
                return true;
            }

            var nameAndVersion = CondaFileName.GetNameAndVersionOrNull(fileName);
            if (nameAndVersion == null)
            {
                return false;
            }

            return !feedIndex.PublishedNames.Contains(nameAndVersion[..nameAndVersion.IndexOf('/')])
                && !feedIndex.UnlistedVersions.Contains(nameAndVersion.ToLowerInvariant());
        };

        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1024 * 1024);
        CondaRepodata.Merge(output, subdir, ownIndex, mirrors.Select(m => (Func<Stream>)(() => CondaUpstreamClient.OpenIndex(m))).ToList(), include);
    }

    private static async Task CompressFileAsync(string source, string destination, CondaIndexFormat format)
    {
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1024 * 1024, useAsync: true);
        await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1024 * 1024, useAsync: true);
        await using (var compressed = CreateCompressionStream(output, format))
        {
            await input.CopyToAsync(compressed);
        }
    }

    private static byte[] Compress(byte[] content, CondaIndexFormat format)
    {
        using var output = new MemoryStream();
        using (var compressed = CreateCompressionStream(output, format))
        {
            compressed.Write(content);
        }

        return output.ToArray();
    }

    private static Stream CreateCompressionStream(Stream output, CondaIndexFormat format)
    {
        return format == CondaIndexFormat.Zstd
            ? new CompressionStream(output, ZstdLevel, leaveOpen: true)
            : new BZip2OutputStream(output, Bzip2BlockSize) { IsStreamOwner = false };
    }

    private static void CheckIndex(JsonObject index, CondaFileName fileName, string subdir)
    {
        static string Get(JsonObject index, string property)
        {
            return index[property] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
        }

        if (Get(index, "name") != fileName.Name || Get(index, "version") != fileName.Version.Text || Get(index, "build") != fileName.Build)
        {
            throw new InvalidCondaPackageException(
                $"info/index.json names {Get(index, "name")} {Get(index, "version")} build {Get(index, "build")}, which doesn't match the file name {fileName.FileName}.");
        }

        if (Get(index, "subdir") != subdir)
        {
            throw new InvalidCondaPackageException($"The package is built for the subdir {Get(index, "subdir") ?? "(none)"}, not {subdir}.");
        }
    }

    private async Task<ArtifactFile> FindStoredFileAsync(Feed feed, string name, string version, string path, CancellationToken cancellationToken)
    {
        var files = await _artifacts.FindFilesAsync(feed.Id, name, version, cancellationToken);
        return files.FirstOrDefault(f => string.Equals(f.FileName, path, StringComparison.Ordinal));
    }

    private static string Hash(byte[] content)
    {
        return Convert.ToHexStringLower(SHA256.HashData(content));
    }

    private static CondaUploadResult Invalid(string name, string version, string message)
    {
        return new CondaUploadResult { Status = CondaUploadStatus.Invalid, Name = name, Version = version, Message = message };
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Published conda package {FileName} of {PackageName} {PackageVersion} to feed {FeedSlug}")]
    private partial void LogPublished(string fileName, string packageName, string packageVersion, string feedSlug);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A conda package {FileName} uploaded to feed {FeedSlug} is invalid")]
    private partial void LogUploadRejected(Exception exception, string fileName, string feedSlug);

    [LoggerMessage(Level = LogLevel.Information, Message = "Mirrored conda package {FileName} from {PackageSource}")]
    private partial void LogMirrored(string fileName, Uri packageSource);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The metadata of the conda package {FileName} mirrored from {PackageSource} could not be read, storing it without")]
    private partial void LogMirroredMetadataUnreadable(Exception exception, string fileName, Uri packageSource);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to mirror conda package {FileName} from {PackageSource}")]
    private partial void LogMirrorFailed(Exception exception, string fileName, Uri packageSource);

    [LoggerMessage(Level = LogLevel.Error, Message = "The stored conda package {FileName} of {PackageName} {PackageVersion} in feed {FeedSlug} is missing from storage")]
    private partial void LogStoredFileMissing(string fileName, string packageName, string packageVersion, string feedSlug);
}
