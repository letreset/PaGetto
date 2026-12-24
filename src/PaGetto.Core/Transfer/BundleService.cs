using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PaGetto.Core.Artifacts;
using PaGetto.Core.Entities;
using PaGetto.Core.FeedTypes;
using PaGetto.Core.Extensions;
using PaGetto.Core.Feeds;
using PaGetto.Core.Oci;
using PaGetto.Core.Quarantine;

namespace PaGetto.Core.Transfer;

/// <summary>
/// Exports package versions into a bundle, a zip archive with a manifest and checksums, and
/// imports one, to bring packages to a server without a network connection. Replication between
/// servers sends each version as a bundle of its own. Scoped.
/// </summary>
public partial class BundleService
{
    /// <summary>
    /// The audit and webhook event of a bundle imported into a feed.
    /// </summary>
    public const string ImportedEvent = "bundle_imported";

    private const string ManifestEntryName = "manifest.json";

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly IContext _context;
    private readonly IFeedService _feeds;
    private readonly OciBlobStore _blobs;
    private readonly QuarantinePolicy _events;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly SystemTime _time;
    private readonly ILogger<BundleService> _logger;

    public BundleService(
        IContext context,
        IFeedService feeds,
        OciBlobStore blobs,
        QuarantinePolicy events,
        IServiceScopeFactory scopeFactory,
        SystemTime time,
        ILogger<BundleService> logger)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _feeds = feeds ?? throw new ArgumentNullException(nameof(feeds));
        _blobs = blobs ?? throw new ArgumentNullException(nameof(blobs));
        _events = events ?? throw new ArgumentNullException(nameof(events));
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Writes the selected versions into a bundle. Quarantined and deleted versions are left out.
    /// </summary>
    /// <exception cref="ArgumentException">A selected feed doesn't exist or is a group.</exception>
    public async Task<BundleManifest> ExportAsync(BundleExportOptions options, Stream output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(output);

        var feeds = await GetFeedsAsync(options.Feeds, cancellationToken);
        var manifest = CreateManifest();
        manifest.ChangedSinceUtc = options.ChangedSinceUtc;

        using var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        var index = 0;
        foreach (var feed in feeds)
        {
            var bundled = CreateFeed(feed);
            var blobs = new HashSet<string>(StringComparer.Ordinal);

            foreach (var package in await FindVersionsAsync(feed, options, cancellationToken))
            {
                var versions = new List<BundleVersion>();
                foreach (var version in package.Value)
                {
                    BundleVersion exported = null;
                    await using (var scope = _scopeFactory.CreateAsyncScope())
                    {
                        if (feed.Type != FeedType.Oci || await ExportBlobsAsync(archive, feed, package.Key, version, bundled, blobs, cancellationToken))
                        {
                            exported = await scope.ServiceProvider.GetRequiredService<VersionTransfer>().ExportOrNullAsync(
                                archive,
                                FormattableString.Invariant($"{feed.Slug}/{index++}"),
                                feed,
                                package.Key,
                                version,
                                cancellationToken);
                        }
                    }

                    if (exported == null)
                    {
                        manifest.Skipped.Add($"{feed.Slug}: {package.Key} {version}");
                        LogVersionSkipped(package.Key, version, feed.Slug);
                        continue;
                    }

                    versions.Add(exported);
                }

                if (versions.Count > 0)
                {
                    bundled.Packages.Add(new BundlePackage
                    {
                        Name = package.Key,
                        Versions = versions,
                        Tags = await FindTagsAsync(feed, package.Key, cancellationToken),
                    });
                }
            }

            manifest.Feeds.Add(bundled);
        }

        await WriteManifestAsync(archive, manifest, cancellationToken);

        return manifest;
    }

    /// <summary>
    /// Stores the versions of a bundle in the feeds of the same slug. The feeds' quarantine
    /// policies apply as to any new version.
    /// </summary>
    /// <param name="input">The bundle, which must be seekable.</param>
    /// <param name="options">What to do with versions and feeds that are there or missing.</param>
    /// <param name="cancellationToken">A token to cancel the task.</param>
    /// <exception cref="InvalidDataException">The input is not a bundle, or its feeds don't fit this server's.</exception>
    public async Task<BundleImportResult> ImportAsync(Stream input, BundleImportOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(options);

        using var archive = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: true);
        var manifest = await ReadManifestAsync(archive, cancellationToken);
        var result = new BundleImportResult();

        // Every feed is checked before anything is stored.
        var targets = new List<(BundleFeed Bundled, Feed Feed)>();
        foreach (var bundled in manifest.Feeds)
        {
            var feed = await _context.Feeds.AsNoTracking().FirstOrDefaultAsync(f => f.Slug == bundled.Slug, cancellationToken);
            if (feed == null && !options.CreateFeeds)
            {
                throw new InvalidDataException($"This server has no feed '{bundled.Slug}'. Create it, or let the import create missing feeds.");
            }

            if (feed != null && (feed.IsGroup || feed.Type != bundled.Type))
            {
                throw new InvalidDataException($"The bundle's feed '{bundled.Slug}' is a {FeedTypeRegistry.GetKey(bundled.Type)} feed, but this server's is {(feed.IsGroup ? "a group" : $"a {FeedTypeRegistry.GetKey(feed.Type)} feed")}.");
            }

            targets.Add((bundled, feed));
        }

        foreach (var (bundled, existing) in targets)
        {
            var feed = existing;
            if (feed == null)
            {
                try
                {
                    feed = await _feeds.CreateFeedAsync(
                        new Feed { Slug = bundled.Slug ?? string.Empty, Name = bundled.Name ?? bundled.Slug, Description = bundled.Description, Type = bundled.Type },
                        cancellationToken);
                }
                catch (ArgumentException e)
                {
                    throw new InvalidDataException(e.Message, e);
                }

                result.CreatedFeeds.Add(feed.Slug);
            }

            await ImportFeedAsync(archive, bundled, feed, options, result, cancellationToken);
        }

        return result;
    }

    /// <summary>
    /// Writes a bundle with one version, without the blobs of an OCI image, which are replicated
    /// one by one since images share them.
    /// </summary>
    /// <returns>
    /// The bundle in a temporary file that is deleted when it is disposed, or null if the version
    /// or some of its content is not stored.
    /// </returns>
    public async Task<Stream> ExportVersionOrNullAsync(Feed feed, string name, string version, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(feed);

        var file = CreateTempFile();
        var complete = false;
        try
        {
            using (var archive = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
            {
                await using var scope = _scopeFactory.CreateAsyncScope();
                var exported = await scope.ServiceProvider.GetRequiredService<VersionTransfer>().ExportOrNullAsync(archive, "0", feed, name, version, cancellationToken);
                if (exported == null)
                {
                    return null;
                }

                var manifest = CreateManifest();
                var bundled = CreateFeed(feed);
                bundled.Packages.Add(new BundlePackage { Name = name, Versions = [exported] });
                manifest.Feeds.Add(bundled);
                await WriteManifestAsync(archive, manifest, cancellationToken);
            }

            file.Position = 0;
            complete = true;
            return file;
        }
        finally
        {
            if (!complete)
            {
                await file.DisposeAsync();
            }
        }
    }

    /// <summary>
    /// An empty temporary file that is deleted when it is disposed.
    /// </summary>
    public static FileStream CreateTempFile()
    {
        return new FileStream(
            Path.GetTempFileName(),
            FileMode.Create,
            FileAccess.ReadWrite,
            FileShare.None,
            bufferSize: 81920,
            FileOptions.DeleteOnClose | FileOptions.Asynchronous);
    }

    /// <summary>
    /// Stores the version of a bundle written by <see cref="ExportVersionOrNullAsync"/> in a feed,
    /// replacing the version if it is there with other content.
    /// </summary>
    /// <returns>The package and version.</returns>
    /// <exception cref="InvalidDataException">The input is not such a bundle, or not of the feed's type.</exception>
    public async Task<(string Name, string Version)> ImportVersionAsync(Feed feed, Stream input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(feed);

        using var archive = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: true);
        var (type, name, version) = await ReadVersionAsync(archive, cancellationToken);
        if (type != feed.Type)
        {
            throw new InvalidDataException($"A version of a {FeedTypeRegistry.GetKey(type)} feed can't be stored in a {FeedTypeRegistry.GetKey(feed.Type)} feed.");
        }

        await using var scope = _scopeFactory.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<VersionTransfer>().ImportAsync(archive, feed, name, version, overwrite: true, cancellationToken);

        return (name, version.Version);
    }

    /// <summary>
    /// The digests of the blobs the OCI image in a bundle written by
    /// <see cref="ExportVersionOrNullAsync"/> needs; none for other feed types.
    /// </summary>
    public static async Task<IReadOnlyList<string>> ReadBlobDigestsAsync(Stream bundle, CancellationToken cancellationToken)
    {
        bundle.Position = 0;
        using var archive = new ZipArchive(bundle, ZipArchiveMode.Read, leaveOpen: true);
        var (type, _, version) = await ReadVersionAsync(archive, cancellationToken);
        bundle.Position = 0;

        return type == FeedType.Oci ? GetBlobDigests(version.MetadataJson) : [];
    }

    private async Task ImportFeedAsync(ZipArchive archive, BundleFeed bundled, Feed feed, BundleImportOptions options, BundleImportResult result, CancellationToken cancellationToken)
    {
        foreach (var blob in bundled.Blobs)
        {
            if (!OciDigest.IsValid(blob.Name) || OciDigest.GetHex(blob.Name) != blob.Sha256)
            {
                throw new InvalidDataException($"'{blob.Name}' is not the digest of the bundle's {blob.Path}.");
            }

            using var content = await VersionTransfer.ReadContentAsync(archive, blob, cancellationToken);
            await _blobs.PutAsync(feed.Slug, blob.Name, content.Stream, cancellationToken);
        }

        var added = result.Added;
        var updated = result.Updated;
        foreach (var package in bundled.Packages)
        {
            foreach (var version in package.Versions)
            {
                var label = $"{feed.Slug}: {package.Name} {version.Version}";
                try
                {
                    await using var scope = _scopeFactory.CreateAsyncScope();
                    var imported = await scope.ServiceProvider.GetRequiredService<VersionTransfer>()
                        .ImportAsync(archive, feed, package.Name, version, options.Overwrite, cancellationToken);
                    switch (imported)
                    {
                        case VersionImportResult.Added:
                            result.Added++;
                            break;
                        case VersionImportResult.Updated:
                            result.Updated++;
                            break;
                        case VersionImportResult.Unchanged:
                            result.Unchanged++;
                            break;
                        default:
                            result.Conflicts.Add(label);
                            break;
                    }
                }
                catch (Exception e) when (!cancellationToken.IsCancellationRequested)
                {
                    LogVersionFailed(e, package.Name, version.Version, feed.Slug);
                    result.Failures.Add($"{label}: {e.Message}");
                }
            }

            await using var tagScope = _scopeFactory.CreateAsyncScope();
            var artifacts = tagScope.ServiceProvider.GetRequiredService<IArtifactDatabase>();
            foreach (var (tag, version) in package.Tags)
            {
                // A tag of a version that is in neither the bundle nor the feed is left out.
                await artifacts.SetTagAsync(feed.Id, package.Name, tag, version, cancellationToken);
            }
        }

        added = result.Added - added;
        updated = result.Updated - updated;
        if (added + updated > 0)
        {
            await _events.RecordAsync(
                ImportedEvent,
                feed.Slug,
                null,
                null,
                options.Actor,
                FormattableString.Invariant($"Added {added} and updated {updated} versions from a bundle."),
                null,
                cancellationToken);
        }
    }

    private async Task<List<Feed>> GetFeedsAsync(IReadOnlyCollection<string> slugs, CancellationToken cancellationToken)
    {
        var feeds = await _context.Feeds.AsNoTracking().OrderBy(f => f.SortOrder).ThenBy(f => f.Slug).ToListAsync(cancellationToken);
        if (slugs.Count == 0)
        {
            return feeds.Where(f => !f.IsGroup).ToList();
        }

        foreach (var slug in slugs)
        {
            var feed = feeds.Find(f => f.Slug == slug) ?? throw new ArgumentException($"There is no feed '{slug}'.");
            if (feed.IsGroup)
            {
                throw new ArgumentException($"Feed '{slug}' is a group, which has no packages of its own; export its members.");
            }
        }

        return feeds.Where(f => slugs.Contains(f.Slug)).ToList();
    }

    /// <summary>
    /// The selected versions of a feed by package, oldest first.
    /// </summary>
    private async Task<SortedDictionary<string, List<string>>> FindVersionsAsync(Feed feed, BundleExportOptions options, CancellationToken cancellationToken)
    {
        var since = options.ChangedSinceUtc ?? DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc);
        var found = feed.Type == FeedType.NuGet
            ? await _context.Packages
                .Where(p => p.FeedId == feed.Id && p.ChangedAtUtc >= since)
                .OrderBy(p => p.Published)
                .Select(p => new { Name = p.Id, Version = p.NormalizedVersionString })
                .ToListAsync(cancellationToken)
            : await _context.ArtifactVersions
                .Where(v => v.Artifact.FeedId == feed.Id && v.ChangedAtUtc >= since)
                .OrderBy(v => v.Published)
                .Select(v => new { v.Artifact.Name, v.Version })
                .ToListAsync(cancellationToken);

        var versions = new SortedDictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in found)
        {
            if (options.Packages.Count > 0 && !options.Packages.Contains(item.Name, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!versions.TryGetValue(item.Name, out var list))
            {
                versions.Add(item.Name, list = []);
            }

            list.Add(item.Version);
        }

        return versions;
    }

    private async Task<Dictionary<string, string>> FindTagsAsync(Feed feed, string name, CancellationToken cancellationToken)
    {
        return await _context.ArtifactTags
            .AsNoTracking()
            .Where(t => t.Artifact.FeedId == feed.Id && t.Artifact.Name == name)
            .ToDictionaryAsync(t => t.Name, t => t.Version, cancellationToken);
    }

    /// <summary>
    /// Writes the blobs of an image that are not in the bundle yet.
    /// </summary>
    /// <returns>False if one is not stored, e.g. a layer of a mirrored image nobody has downloaded.</returns>
    private async Task<bool> ExportBlobsAsync(ZipArchive archive, Feed feed, string name, string version, BundleFeed bundled, HashSet<string> written, CancellationToken cancellationToken)
    {
        var metadata = await _context.ArtifactVersions
            .Where(v => v.Artifact.FeedId == feed.Id && v.Artifact.Name == name && v.Version == version)
            .Select(v => v.MetadataJson)
            .FirstOrDefaultAsync(cancellationToken);

        var digests = GetBlobDigests(metadata).Where(d => !written.Contains(d)).ToList();
        foreach (var digest in digests)
        {
            if (await _blobs.GetSizeOrNullAsync(feed, digest, cancellationToken) == null)
            {
                return false;
            }
        }

        foreach (var digest in digests)
        {
            await using var content = await _blobs.OpenOrNullAsync(feed, digest, cancellationToken);
            if (content == null)
            {
                return false;
            }

            bundled.Blobs.Add(await VersionTransfer.WriteContentAsync(archive, $"{feed.Slug}/blobs/{OciDigest.GetHex(digest)}", digest, content, cancellationToken));
            written.Add(digest);
        }

        return true;
    }

    private static List<string> GetBlobDigests(string metadataJson)
    {
        return OciManifest.FromMetadataJson(metadataJson)?.BlobDigests.Distinct(StringComparer.Ordinal).ToList() ?? [];
    }

    private BundleManifest CreateManifest()
    {
        return new BundleManifest { FormatVersion = BundleManifest.CurrentFormatVersion, CreatedAtUtc = _time.UtcNow };
    }

    private static BundleFeed CreateFeed(Feed feed)
    {
        return new BundleFeed { Slug = feed.Slug, Name = feed.Name, Description = feed.Description, Type = feed.Type };
    }

    private static async Task WriteManifestAsync(ZipArchive archive, BundleManifest manifest, CancellationToken cancellationToken)
    {
        await using var stream = archive.CreateEntry(ManifestEntryName, CompressionLevel.Optimal).Open();
        await JsonSerializer.SerializeAsync(stream, manifest, _json, cancellationToken);
    }

    private static async Task<BundleManifest> ReadManifestAsync(ZipArchive archive, CancellationToken cancellationToken)
    {
        var entry = archive.GetEntry(ManifestEntryName)
            ?? throw new InvalidDataException($"The archive has no {ManifestEntryName}, so it is not a PaGetto bundle.");

        BundleManifest manifest;
        try
        {
            await using var stream = entry.Open();
            manifest = await JsonSerializer.DeserializeAsync<BundleManifest>(stream, _json, cancellationToken);
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"The archive's {ManifestEntryName} is not one of a PaGetto bundle.", e);
        }

        if (manifest is not { FormatVersion: >= 1 and <= BundleManifest.CurrentFormatVersion, Feeds: not null })
        {
            throw new InvalidDataException(
                $"The bundle has format version {manifest?.FormatVersion}; this version of PaGetto reads up to {BundleManifest.CurrentFormatVersion}.");
        }

        return manifest;
    }

    private static async Task<(FeedType Type, string Name, BundleVersion Version)> ReadVersionAsync(ZipArchive archive, CancellationToken cancellationToken)
    {
        var manifest = await ReadManifestAsync(archive, cancellationToken);
        if (manifest.Feeds is not [{ Packages: [{ Versions: [var version] } package] } feed])
        {
            throw new InvalidDataException("The bundle must have exactly one version.");
        }

        return (feed.Type, package.Name, version);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Left {PackageId} {PackageVersion} of feed {Feed} out of the bundle: some of its content is not stored")]
    private partial void LogVersionSkipped(string packageId, string packageVersion, string feed);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to import {PackageId} {PackageVersion} into feed {Feed}")]
    private partial void LogVersionFailed(Exception exception, string packageId, string packageVersion, string feed);
}
