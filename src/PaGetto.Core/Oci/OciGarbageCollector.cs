using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using PaGetto.Core.Entities;
using PaGetto.Core.Extensions;
using PaGetto.Core.Storage;

namespace PaGetto.Core.Oci;

/// <summary>
/// Removes the blobs of OCI feeds that no manifest references, and the uploads that were never
/// completed. Manifests in quarantine or in the recycle bin keep their blobs. A blob is removed
/// only when it was unreferenced at an earlier run too, at least <see cref="GracePeriod"/>
/// before: a client uploads the blobs of an image before its manifest, so a new blob has no
/// manifest yet. The blobs found unreferenced are remembered in the storage, at
/// <c>oci/{feedSlug}/gc-candidates.json</c>, so this works across restarts and replicas. Scoped.
/// </summary>
public partial class OciGarbageCollector
{
    /// <summary>
    /// How long a blob stays unreferenced before it is removed.
    /// </summary>
    public static readonly TimeSpan GracePeriod = TimeSpan.FromHours(1);

    /// <summary>
    /// How long an upload may stay incomplete.
    /// </summary>
    public static readonly TimeSpan UploadLifetime = TimeSpan.FromHours(24);

    private const string CandidatesFileName = "gc-candidates.json";

    private readonly IContext _context;
    private readonly IStorageService _storage;
    private readonly OciBlobStore _blobs;
    private readonly SystemTime _time;
    private readonly ILogger<OciGarbageCollector> _logger;

    public OciGarbageCollector(IContext context, IStorageService storage, OciBlobStore blobs, SystemTime time, ILogger<OciGarbageCollector> logger)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
        _blobs = blobs ?? throw new ArgumentNullException(nameof(blobs));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Collects the garbage of every OCI feed.
    /// </summary>
    /// <returns>The number of blobs and of uploads removed.</returns>
    public async Task<(int Blobs, int Uploads)> RunAsync(CancellationToken cancellationToken)
    {
        var feeds = await _context.Feeds
            .AsNoTracking()
            .Where(f => f.Type == FeedType.Oci && !f.IsGroup)
            .ToListAsync(cancellationToken);

        var blobs = 0;
        var uploads = 0;
        foreach (var feed in feeds)
        {
            uploads += await RemoveExpiredUploadsAsync(feed, cancellationToken);
            blobs += await RemoveUnreferencedBlobsAsync(feed, cancellationToken);
        }

        return (blobs, uploads);
    }

    private async Task<int> RemoveExpiredUploadsAsync(Feed feed, CancellationToken cancellationToken)
    {
        var cutoff = _time.UtcNow - UploadLifetime;
        var removed = 0;
        foreach (var id in await _blobs.ListUploadIdsAsync(feed.Slug, cancellationToken))
        {
            if (OciBlobStore.GetUploadStartedUtc(id) < cutoff)
            {
                await _blobs.DeleteUploadAsync(feed.Slug, id, cancellationToken);
                LogUploadRemoved(feed.Slug, id);
                removed++;
            }
        }

        return removed;
    }

    private async Task<int> RemoveUnreferencedBlobsAsync(Feed feed, CancellationToken cancellationToken)
    {
        var stored = new List<string>();
        await foreach (var digest in _blobs.ListDigestsAsync(feed.Slug, cancellationToken))
        {
            stored.Add(digest);
        }

        var candidates = await ReadCandidatesAsync(feed.Slug, cancellationToken);
        if (stored.Count == 0 && candidates.Count == 0)
        {
            return 0;
        }

        var referenced = await FindReferencedBlobsAsync(feed, cancellationToken);
        var now = _time.UtcNow;
        var removed = 0;
        var next = new Dictionary<string, DateTime>(StringComparer.Ordinal);

        foreach (var digest in stored.Where(d => !referenced.Contains(d)))
        {
            if (candidates.TryGetValue(digest, out var since) && now - since >= GracePeriod)
            {
                await _blobs.DeleteAsync(feed.Slug, digest, cancellationToken);
                LogBlobRemoved(feed.Slug, digest);
                removed++;
            }
            else
            {
                next[digest] = candidates.TryGetValue(digest, out since) ? since : now;
            }
        }

        await WriteCandidatesAsync(feed.Slug, next, cancellationToken);
        return removed;
    }

    /// <summary>
    /// The blobs the manifests of a feed reference, those in quarantine and in the recycle bin included.
    /// </summary>
    private async Task<HashSet<string>> FindReferencedBlobsAsync(Feed feed, CancellationToken cancellationToken)
    {
        var manifests = await _context.ArtifactVersions
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(v => v.Artifact.FeedId == feed.Id)
            .Select(v => v.MetadataJson)
            .ToListAsync(cancellationToken);

        var referenced = new HashSet<string>(StringComparer.Ordinal);
        foreach (var json in manifests)
        {
            var manifest = OciManifest.FromMetadataJson(json);
            if (manifest != null)
            {
                referenced.UnionWith(manifest.BlobDigests);
            }
        }

        return referenced;
    }

    private async Task<Dictionary<string, DateTime>> ReadCandidatesAsync(string feedSlug, CancellationToken cancellationToken)
    {
        var candidates = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        try
        {
            await using var stream = await _storage.GetAsync(GetCandidatesPath(feedSlug), cancellationToken);
            if (stream == null)
            {
                return candidates;
            }

            var stored = await JsonSerializer.DeserializeAsync<Dictionary<string, string>>(stream, cancellationToken: cancellationToken) ?? [];
            foreach (var (digest, since) in stored)
            {
                if (OciDigest.IsValid(digest)
                    && DateTime.TryParse(since, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var time))
                {
                    candidates[digest] = time;
                }
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Missing before the first run, which every storage provider reports its own way. A
            // file that can't be read only delays the removal by a run.
        }

        return candidates;
    }

    private async Task WriteCandidatesAsync(string feedSlug, Dictionary<string, DateTime> candidates, CancellationToken cancellationToken)
    {
        var path = GetCandidatesPath(feedSlug);

        // Storage providers don't overwrite, so the old file goes first.
        await _storage.DeleteAsync(path, cancellationToken);
        if (candidates.Count == 0)
        {
            return;
        }

        var json = candidates.ToDictionary(c => c.Key, c => c.Value.ToString("O", CultureInfo.InvariantCulture));
        using var content = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(json));
        await _storage.PutAsync(path, content, "application/json", cancellationToken);
    }

    private static string GetCandidatesPath(string feedSlug)
    {
        return $"{OciBlobStore.RootFolder}/{feedSlug}/{CandidatesFileName}";
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Removed the unreferenced blob {Digest} of feed {Feed}")]
    private partial void LogBlobRemoved(string feed, string digest);

    [LoggerMessage(Level = LogLevel.Information, Message = "Removed the incomplete upload {UploadId} of feed {Feed}")]
    private partial void LogUploadRemoved(string feed, string uploadId);
}
