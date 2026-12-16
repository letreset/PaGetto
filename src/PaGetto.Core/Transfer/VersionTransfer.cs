using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using NuGet.Packaging;
using NuGet.Versioning;
using PaGetto.Core.Artifacts;
using PaGetto.Core.Backup;
using PaGetto.Core.Entities;
using PaGetto.Core.Extensions;
using PaGetto.Core.Indexing;
using PaGetto.Core.Oci;
using PaGetto.Core.Storage;

namespace PaGetto.Core.Transfer;

/// <summary>
/// Writes one version of a feed into a bundle as it is stored, and stores one from a bundle, for
/// every feed type. Scoped: a transfer of many versions uses a scope for each, so the database
/// context doesn't keep them all.
/// </summary>
public class VersionTransfer
{
    private readonly IContext _context;
    private readonly IArtifactDatabase _artifacts;
    private readonly IArtifactStorageService _artifactStorage;
    private readonly IPackageDatabase _packages;
    private readonly IPackageStorageService _packageStorage;
    private readonly IPackageIndexingService _indexer;
    private readonly SystemTime _time;

    public VersionTransfer(
        IContext context,
        IArtifactDatabase artifacts,
        IArtifactStorageService artifactStorage,
        IPackageDatabase packages,
        IPackageStorageService packageStorage,
        IPackageIndexingService indexer,
        SystemTime time)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _artifacts = artifacts ?? throw new ArgumentNullException(nameof(artifacts));
        _artifactStorage = artifactStorage ?? throw new ArgumentNullException(nameof(artifactStorage));
        _packages = packages ?? throw new ArgumentNullException(nameof(packages));
        _packageStorage = packageStorage ?? throw new ArgumentNullException(nameof(packageStorage));
        _indexer = indexer ?? throw new ArgumentNullException(nameof(indexer));
        _time = time ?? throw new ArgumentNullException(nameof(time));
    }

    /// <summary>
    /// Writes a version's content into the archive, below <paramref name="folder"/>.
    /// </summary>
    /// <returns>The version, or null if it or some of its content is not stored.</returns>
    public async Task<BundleVersion> ExportOrNullAsync(ZipArchive archive, string folder, Feed feed, string name, string version, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(archive);
        ArgumentNullException.ThrowIfNull(feed);

        return feed.Type == FeedType.NuGet
            ? await ExportNuGetAsync(archive, folder, feed, name, version, cancellationToken)
            : await ExportArtifactAsync(archive, folder, feed, name, version, cancellationToken);
    }

    /// <summary>
    /// Stores a version of a bundle. A version that is there with the same content only gets the
    /// bundle's metadata and listing.
    /// </summary>
    /// <param name="archive">The bundle.</param>
    /// <param name="feed">The feed, of the type of the bundle's.</param>
    /// <param name="name">The package's stored name.</param>
    /// <param name="version">The version.</param>
    /// <param name="overwrite">Whether a version with other content is replaced.</param>
    /// <param name="cancellationToken">A token to cancel the task.</param>
    /// <exception cref="InvalidDataException">The version is not valid or doesn't match its checksums.</exception>
    public async Task<VersionImportResult> ImportAsync(ZipArchive archive, Feed feed, string name, BundleVersion version, bool overwrite, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(archive);
        ArgumentNullException.ThrowIfNull(feed);
        ArgumentNullException.ThrowIfNull(version);

        CheckName(name, AbstractContext<DbContext>.MaxPackageIdLength);
        CheckName(version.Version, AbstractContext<DbContext>.MaxArtifactVersionLength);

        return feed.Type == FeedType.NuGet
            ? await ImportNuGetAsync(archive, feed, name, version, overwrite, cancellationToken)
            : await ImportArtifactAsync(archive, feed, name, version, overwrite, cancellationToken);
    }

    /// <summary>
    /// Writes content into a bundle and computes its checksum.
    /// </summary>
    public static async Task<BundleContent> WriteContentAsync(ZipArchive archive, string path, string name, Stream content, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(archive);
        ArgumentNullException.ThrowIfNull(content);

        // Packages are compressed already.
        var entry = archive.CreateEntry(path, CompressionLevel.NoCompression);
        using var sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        long size = 0;
        int read;

        await using var target = entry.Open();
        while ((read = await content.ReadAsync(buffer, cancellationToken)) > 0)
        {
            sha256.AppendData(buffer.AsSpan(0, read));
            await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            size += read;
        }

        return new BundleContent { Name = name, Path = path, Size = size, Sha256 = Convert.ToHexStringLower(sha256.GetHashAndReset()) };
    }

    /// <summary>
    /// Reads content of a bundle into a temporary file and checks its checksum.
    /// </summary>
    /// <exception cref="InvalidDataException">The content is missing or doesn't match its checksum.</exception>
    public static async Task<ArtifactFileContent> ReadContentAsync(ZipArchive archive, BundleContent content, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(archive);
        ArgumentNullException.ThrowIfNull(content);

        await using var source = OpenEntry(archive, content);
        var file = await ArtifactFileContent.ReadAsync(source, long.MaxValue, cancellationToken);
        if (!string.Equals(file.Sha256, content.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            file.Dispose();
            throw CreateChecksumException(content);
        }

        return file;
    }

    private async Task<BundleVersion> ExportNuGetAsync(ZipArchive archive, string folder, Feed feed, string id, string versionText, CancellationToken cancellationToken)
    {
        if (!NuGetVersion.TryParse(versionText, out var version))
        {
            return null;
        }

        var package = await _packages.FindOrNullAsync(feed.Id, id, version, includeUnlisted: true, cancellationToken);
        if (package == null)
        {
            return null;
        }

        await using var content = await OpenOrNullAsync(() => _packageStorage.GetPackageStreamAsync(feed.Slug, package.Id, version, cancellationToken));
        if (content == null)
        {
            return null;
        }

        return new BundleVersion
        {
            Version = package.NormalizedVersionString,
            Listed = package.Listed,
            Published = AsUtc(package.Published),
            IsPrerelease = package.IsPrerelease,
            Archive = await WriteContentAsync(archive, folder + "/package.nupkg", null, content, cancellationToken),
        };
    }

    private async Task<BundleVersion> ExportArtifactAsync(ZipArchive archive, string folder, Feed feed, string name, string versionText, CancellationToken cancellationToken)
    {
        var stored = await _artifacts.FindVersionOrNullAsync(feed.Id, name, versionText, cancellationToken);
        if (stored == null)
        {
            return null;
        }

        var version = new BundleVersion
        {
            Version = stored.Version,
            Listed = stored.Listed,
            Published = AsUtc(stored.Published),
            IsPrerelease = stored.IsPrerelease,
            Description = stored.Description,
            MetadataJson = stored.MetadataJson,
            ContentHash = stored.ContentHash,
            Size = stored.Size,
        };

        if (HasArchive(feed, stored.ContentHash))
        {
            await using var content = await OpenOrNullAsync(() => _artifactStorage.GetArchiveStreamAsync(feed.Slug, name, stored.Version, cancellationToken));
            if (content == null)
            {
                return null;
            }

            version.Archive = await WriteContentAsync(archive, folder + "/archive", null, content, cancellationToken);
        }

        if (stored.HasReadme)
        {
            await using var content = await OpenOrNullAsync(() => _artifactStorage.GetReadmeStreamAsync(feed.Slug, name, stored.Version, cancellationToken));
            if (content != null)
            {
                version.Readme = await WriteContentAsync(archive, folder + "/readme", null, content, cancellationToken);
            }
        }

        var files = await _artifacts.FindFilesAsync(feed.Id, name, stored.Version, cancellationToken);
        for (var i = 0; i < files.Count; i++)
        {
            var fileName = files[i].FileName;
            await using var content = await OpenOrNullAsync(() => _artifactStorage.GetFileStreamAsync(feed.Slug, name, stored.Version, fileName, cancellationToken));
            if (content == null)
            {
                return null;
            }

            var file = await WriteContentAsync(archive, FormattableString.Invariant($"{folder}/files/{i}"), fileName, content, cancellationToken);
            file.CreatedAtUtc = AsUtc(files[i].CreatedAtUtc);
            version.Files.Add(file);
        }

        return version;
    }

    private async Task<VersionImportResult> ImportNuGetAsync(ZipArchive archive, Feed feed, string id, BundleVersion bundled, bool overwrite, CancellationToken cancellationToken)
    {
        if (bundled.Archive == null || !NuGetVersion.TryParse(bundled.Version, out var version))
        {
            throw new InvalidDataException($"{id} {bundled.Version} has no .nupkg or no valid version.");
        }

        using var content = await ReadContentAsync(archive, bundled.Archive, cancellationToken);
        CheckIdentity(content.Stream, id, version);

        var normalizedVersion = version.ToNormalizedString();
        var stored = _context.Packages
            .IgnoreQueryFilters()
            .Where(p => p.FeedId == feed.Id && p.Id == id && p.NormalizedVersionString == normalizedVersion && p.DeletedAtUtc == null);
        var existing = await stored
            .AsNoTracking()
            .Select(p => new { p.Id, p.Listed })
            .FirstOrDefaultAsync(cancellationToken);

        var now = _time.UtcNow;
        if (existing != null)
        {
            if (await HasContentAsync(() => _packageStorage.GetPackageStreamAsync(feed.Slug, existing.Id, version, cancellationToken), content.Sha256, cancellationToken))
            {
                if (existing.Listed == bundled.Listed)
                {
                    return VersionImportResult.Unchanged;
                }

                await stored.ExecuteUpdateAsync(s => s.SetProperty(p => p.Listed, bundled.Listed).SetProperty(p => p.ChangedAtUtc, now), cancellationToken);
                return VersionImportResult.Updated;
            }

            if (!overwrite)
            {
                return VersionImportResult.Conflict;
            }

            await _packages.HardDeletePackageAsync(feed.Id, existing.Id, version, cancellationToken);
            await _packageStorage.DeleteAsync(feed.Slug, existing.Id, version, cancellationToken);
        }

        content.Stream.Position = 0;
        var indexed = await _indexer.IndexAsync(feed.Id, feed.Slug, content.Stream, cacheFeedUrl: null, AsUtc(bundled.Published), cancellationToken);
        if (indexed != PackageIndexingResult.Success)
        {
            throw new InvalidDataException($"The feed refused {id} {bundled.Version}: {indexed}.");
        }

        if (!bundled.Listed)
        {
            await stored.ExecuteUpdateAsync(s => s.SetProperty(p => p.Listed, false), cancellationToken);
        }

        return existing == null ? VersionImportResult.Added : VersionImportResult.Updated;
    }

    private async Task<VersionImportResult> ImportArtifactAsync(ZipArchive archive, Feed feed, string name, BundleVersion bundled, bool overwrite, CancellationToken cancellationToken)
    {
        CheckArtifact(feed, name, bundled);

        var normalizedVersion = bundled.Version.ToLowerInvariant();
        var existing = await _context.ArtifactVersions
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Include(v => v.Files)
            .Where(v => v.Artifact.FeedId == feed.Id && v.Artifact.Name == name)
            .FirstOrDefaultAsync(v => v.NormalizedVersion == normalizedVersion && v.DeletedAtUtc == null, cancellationToken);

        if (existing == null)
        {
            await AddArtifactAsync(archive, feed, name, bundled, cancellationToken);
            return VersionImportResult.Added;
        }

        if (HasSameContent(existing, bundled))
        {
            if (existing.Listed == bundled.Listed && existing.MetadataJson == bundled.MetadataJson && existing.Description == bundled.Description)
            {
                return VersionImportResult.Unchanged;
            }

            await _artifacts.UpdateVersionAsync(feed.Id, name, bundled.Version, bundled.Listed, bundled.MetadataJson, cancellationToken);
            await _artifacts.UpdateManifestAsync(feed.Id, name, bundled.Version, bundled.Description, bundled.MetadataJson, cancellationToken);
            return VersionImportResult.Updated;
        }

        if (!overwrite)
        {
            return VersionImportResult.Conflict;
        }

        // The stored version is only removed for content that is known to be complete.
        foreach (var content in new[] { bundled.Archive, bundled.Readme }.Where(c => c != null).Concat(bundled.Files))
        {
            await CheckContentAsync(archive, content, cancellationToken);
        }

        // The tags of the version are removed with it.
        var tags = await _context.ArtifactTags
            .AsNoTracking()
            .Where(t => t.ArtifactKey == existing.ArtifactKey)
            .ToListAsync(cancellationToken);

        await ArtifactPublisher.RemoveAsync(_artifacts, _artifactStorage, feed, name, existing.Version, cancellationToken);
        await AddArtifactAsync(archive, feed, name, bundled, cancellationToken);

        foreach (var tag in tags.Where(t => string.Equals(t.Version, existing.Version, StringComparison.OrdinalIgnoreCase)))
        {
            await _artifacts.SetTagAsync(feed.Id, name, tag.Name, bundled.Version, cancellationToken);
        }

        return VersionImportResult.Updated;
    }

    private async Task AddArtifactAsync(ZipArchive archive, Feed feed, string name, BundleVersion bundled, CancellationToken cancellationToken)
    {
        string readme = null;
        if (bundled.Readme != null)
        {
            using var content = await ReadContentAsync(archive, bundled.Readme, cancellationToken);
            using var reader = new StreamReader(content.Stream);
            readme = await reader.ReadToEndAsync(cancellationToken);
        }

        var version = new ArtifactVersion
        {
            Version = bundled.Version,
            IsPrerelease = bundled.IsPrerelease,
            Listed = bundled.Listed,
            Description = bundled.Description,
            MetadataJson = bundled.MetadataJson,
            ContentHash = bundled.ContentHash,
            Size = bundled.Size,
            Published = AsUtc(bundled.Published),
        };

        using (var content = bundled.Archive == null ? null : await ReadContentAsync(archive, bundled.Archive, cancellationToken))
        {
            var added = await ArtifactPublisher.AddAsync(_artifacts, _artifactStorage, feed, name, version, content?.Stream, readme, cancellationToken);
            if (added != ArtifactAddResult.Success)
            {
                throw new InvalidOperationException($"{name} {bundled.Version} was added by another request meanwhile.");
            }
        }

        try
        {
            // The readme is stored with the archive; without one it is stored on its own.
            if (bundled.Archive == null && readme != null)
            {
                using var stream = new MemoryStream(Encoding.UTF8.GetBytes(readme));
                await _artifactStorage.SaveReadmeAsync(feed.Slug, name, bundled.Version, stream, cancellationToken);
            }

            foreach (var file in bundled.Files)
            {
                using var content = await ReadContentAsync(archive, file, cancellationToken);
                await _artifactStorage.SaveFileAsync(feed.Slug, name, bundled.Version, file.Name, content.Stream, cancellationToken);
                await _artifacts.AddOrReplaceFileAsync(
                    feed.Id,
                    name,
                    bundled.Version,
                    content.ToArtifactFile(file.Name, AsUtc(file.CreatedAtUtc ?? bundled.Published)),
                    cancellationToken);
            }
        }
        catch
        {
            // Not a version without some of its files: the next import would take it for another one.
            await ArtifactPublisher.RemoveAsync(_artifacts, _artifactStorage, feed, name, bundled.Version, CancellationToken.None);
            throw;
        }
    }

    private static bool HasArchive(Feed feed, string contentHash)
    {
        // A generic file or a Terraform module has a content hash too, but its content is a file.
        return contentHash != null && !StorageConsistencyChecker.FileFeedTypes.Contains(feed.Type);
    }

    private static bool HasSameContent(ArtifactVersion stored, BundleVersion bundled)
    {
        return string.Equals(stored.ContentHash, bundled.ContentHash, StringComparison.OrdinalIgnoreCase)
            && stored.HasReadme == (bundled.Readme != null)
            && stored.Files.Select(f => (f.FileName, f.Sha256)).ToHashSet().SetEquals(bundled.Files.Select(f => (f.Name, f.Sha256)));
    }

    private static void CheckArtifact(Feed feed, string name, BundleVersion bundled)
    {
        foreach (var file in bundled.Files)
        {
            CheckName(file.Name, AbstractContext<DbContext>.MaxArtifactFileNameLength);
        }

        if (HasArchive(feed, bundled.ContentHash) != (bundled.Archive != null)
            || (bundled.Archive != null && !string.Equals(bundled.Archive.Sha256, bundled.ContentHash, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidDataException($"The archive of {name} {bundled.Version} is missing or not the one its content hash names.");
        }

        if (feed.Type == FeedType.Oci
            && (bundled.Archive == null || bundled.Version != OciDigest.FromSha256Hex(bundled.Archive.Sha256.ToLowerInvariant())))
        {
            throw new InvalidDataException($"The manifest of {name} doesn't have the digest {bundled.Version}.");
        }
    }

    /// <summary>
    /// Refuses a name that is not one path below a folder: names become folders of the storage,
    /// and a bundle may come from anyone who may push.
    /// </summary>
    private static void CheckName(string name, int maxLength)
    {
        if (string.IsNullOrEmpty(name)
            || name.Length > maxLength
            || name.Any(c => char.IsControl(c) || c == '\\')
            || name.Split('/', ':').Any(s => s.Length == 0 || s.All(c => c == '.' || c == ' ')))
        {
            throw new InvalidDataException($"'{name}' is not a valid package, version or file name.");
        }
    }

    private static void CheckIdentity(Stream package, string id, NuGetVersion version)
    {
        NuGet.Packaging.Core.PackageIdentity identity;
        try
        {
            using var reader = new PackageArchiveReader(package, leaveStreamOpen: true);
            identity = reader.GetIdentity();
        }
        catch (Exception e)
        {
            throw new InvalidDataException($"The .nupkg of {id} {version} is not a NuGet package.", e);
        }

        if (!string.Equals(identity.Id, id, StringComparison.OrdinalIgnoreCase) || identity.Version != version)
        {
            throw new InvalidDataException($"The .nupkg of {id} {version} is of {identity}.");
        }
    }

    private static async Task CheckContentAsync(ZipArchive archive, BundleContent content, CancellationToken cancellationToken)
    {
        await using var source = OpenEntry(archive, content);
        if (!string.Equals(Convert.ToHexStringLower(await SHA256.HashDataAsync(source, cancellationToken)), content.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            throw CreateChecksumException(content);
        }
    }

    private static Stream OpenEntry(ZipArchive archive, BundleContent content)
    {
        var entry = archive.GetEntry(content.Path ?? string.Empty)
            ?? throw new InvalidDataException($"The bundle has no {content.Path}.");

        return entry.Open();
    }

    private static InvalidDataException CreateChecksumException(BundleContent content)
    {
        return new InvalidDataException($"{content.Path} doesn't match its checksum; the bundle is damaged.");
    }

    private static async Task<bool> HasContentAsync(Func<Task<Stream>> open, string sha256, CancellationToken cancellationToken)
    {
        await using var stored = await OpenOrNullAsync(open);
        return stored != null && Convert.ToHexStringLower(await SHA256.HashDataAsync(stored, cancellationToken)) == sha256;
    }

    private static async Task<Stream> OpenOrNullAsync(Func<Task<Stream>> open)
    {
        try
        {
            return await open();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Every storage provider reports missing content its own way.
            return null;
        }
    }

    private static DateTime AsUtc(DateTime value)
    {
        return DateTime.SpecifyKind(value, DateTimeKind.Utc);
    }
}
