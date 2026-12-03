using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using PaGetto.Core.Entities;
using PaGetto.Core.Extensions;
using PaGetto.Core.Feeds;
using PaGetto.Core.Storage;

namespace PaGetto.Core.Oci;

/// <summary>
/// The blobs (configs and layers) of OCI feeds and the uploads in progress, in the storage below
/// <c>oci/{feedSlug}/</c>. Blobs are content-addressed and shared by every repository of a feed:
/// <c>blobs/sha256/{hex}</c>. An upload keeps each chunk a client sends as its own file below
/// <c>uploads/{id}/</c>, named by its offset and length, so uploads work on every storage
/// provider and on any replica; the chunks are joined when the upload is completed. The
/// manifests are not blobs: they are stored as the versions of the repositories.
/// </summary>
public partial class OciBlobStore
{
    /// <summary>
    /// The storage folder of OCI feeds.
    /// </summary>
    public const string RootFolder = "oci";

    private const string BlobContentType = "application/octet-stream";
    private const string StartMarker = "start";
    private const string UploadIdTimeFormat = "yyyyMMddHHmmss";

    private readonly IStorageService _storage;
    private readonly FeedGroupRouter _groups;
    private readonly SystemTime _time;

    public OciBlobStore(IStorageService storage, FeedGroupRouter groups, SystemTime time)
    {
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
        _groups = groups ?? throw new ArgumentNullException(nameof(groups));
        _time = time ?? throw new ArgumentNullException(nameof(time));
    }

    /// <summary>
    /// The storage path of a blob of a feed.
    /// </summary>
    public static string GetBlobPath(string feedSlug, string digest)
    {
        return $"{RootFolder}/{feedSlug}/blobs/sha256/{OciDigest.GetHex(digest)}";
    }

    /// <summary>
    /// Opens a blob of a feed, or of the first member of a group feed that has it.
    /// </summary>
    /// <returns>The blob, which can tell its length, or null if it is not stored.</returns>
    public async Task<Stream> OpenOrNullAsync(Feed feed, string digest, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(feed);

        foreach (var slug in GetReadSlugs(feed))
        {
            var stream = await TryGetAsync(GetBlobPath(slug, digest), cancellationToken);
            if (stream != null)
            {
                return stream;
            }
        }

        return null;
    }

    /// <summary>
    /// The length of a blob of a feed, or of the first member of a group feed that has it.
    /// </summary>
    /// <returns>The length, or null if the blob is not stored.</returns>
    public async Task<long?> GetSizeOrNullAsync(Feed feed, string digest, CancellationToken cancellationToken)
    {
        await using var stream = await OpenOrNullAsync(feed, digest, cancellationToken);
        return stream?.Length;
    }

    /// <summary>
    /// Stores a blob whose digest the caller has checked. Storing a blob that is already stored succeeds.
    /// </summary>
    public async Task PutAsync(string feedSlug, string digest, Stream content, CancellationToken cancellationToken)
    {
        var result = await _storage.PutAsync(GetBlobPath(feedSlug, digest), content, BlobContentType, cancellationToken);
        if (result == StoragePutResult.Conflict)
        {
            throw new InvalidOperationException($"The stored blob {digest} of feed {feedSlug} has other content than its digest.");
        }
    }

    public async Task DeleteAsync(string feedSlug, string digest, CancellationToken cancellationToken)
    {
        await _storage.DeleteAsync(GetBlobPath(feedSlug, digest), cancellationToken);
    }

    /// <summary>
    /// The digests of every blob stored for a feed.
    /// </summary>
    public async IAsyncEnumerable<string> ListDigestsAsync(string feedSlug, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var prefix = $"{RootFolder}/{feedSlug}/blobs/sha256/";
        await foreach (var path in _storage.ListAsync(prefix.TrimEnd('/'), cancellationToken))
        {
            if (path.StartsWith(prefix, StringComparison.Ordinal))
            {
                var digest = OciDigest.Sha256Prefix + path[prefix.Length..];
                if (OciDigest.IsValid(digest))
                {
                    yield return digest;
                }
            }
        }
    }

    /// <summary>
    /// Starts an upload to a feed.
    /// </summary>
    /// <returns>The upload's id, which names the time it was started.</returns>
    public async Task<string> StartUploadAsync(string feedSlug, CancellationToken cancellationToken)
    {
        var id = _time.UtcNow.ToString(UploadIdTimeFormat, CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N");

        using var empty = new MemoryStream();
        await _storage.PutAsync(GetUploadPath(feedSlug, id, StartMarker), empty, BlobContentType, cancellationToken);

        return id;
    }

    /// <summary>
    /// Whether a string is an upload id, which a client sends back in the upload's URL.
    /// </summary>
    public static bool IsValidUploadId(string id)
    {
        return id != null && UploadIdRegex().IsMatch(id);
    }

    /// <summary>
    /// When an upload was started.
    /// </summary>
    public static DateTime GetUploadStartedUtc(string id)
    {
        return DateTime.SpecifyKind(DateTime.ParseExact(id[..UploadIdTimeFormat.Length], UploadIdTimeFormat, CultureInfo.InvariantCulture), DateTimeKind.Utc);
    }

    /// <summary>
    /// The number of bytes an upload has received.
    /// </summary>
    /// <returns>The length, or null if there is no such upload.</returns>
    public async Task<long?> GetUploadLengthOrNullAsync(string feedSlug, string id, CancellationToken cancellationToken)
    {
        var chunks = await ListChunksOrNullAsync(feedSlug, id, cancellationToken);
        return chunks?.Sum(c => c.Length);
    }

    /// <summary>
    /// Adds a chunk at the end of an upload.
    /// </summary>
    public async Task AppendAsync(string feedSlug, string id, long offset, Stream chunk, long length, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(chunk);

        if (length == 0)
        {
            return;
        }

        var name = FormattableString.Invariant($"{offset:D16}-{length:D16}");
        await _storage.PutAsync(GetUploadPath(feedSlug, id, name), chunk, BlobContentType, cancellationToken);
    }

    /// <summary>
    /// Reads the content of an upload, its chunks one after another.
    /// </summary>
    /// <returns>The content, or null if there is no such upload.</returns>
    public async Task<Stream> OpenUploadOrNullAsync(string feedSlug, string id, CancellationToken cancellationToken)
    {
        var chunks = await ListChunksOrNullAsync(feedSlug, id, cancellationToken);
        return chunks == null ? null : new OciUploadStream(_storage, chunks.Select(c => c.Path));
    }

    /// <summary>
    /// Removes an upload with its chunks.
    /// </summary>
    public async Task DeleteUploadAsync(string feedSlug, string id, CancellationToken cancellationToken)
    {
        var paths = new List<string>();
        await foreach (var path in _storage.ListAsync(GetUploadPath(feedSlug, id, null), cancellationToken))
        {
            paths.Add(path);
        }

        // The marker goes last, so an upload that is half removed still counts as one and is
        // removed again by the next garbage collection.
        foreach (var path in paths.OrderBy(p => p.EndsWith("/" + StartMarker, StringComparison.Ordinal)))
        {
            await _storage.DeleteAsync(path, cancellationToken);
        }
    }

    /// <summary>
    /// The ids of the uploads of a feed, finished or not.
    /// </summary>
    public async Task<IReadOnlyList<string>> ListUploadIdsAsync(string feedSlug, CancellationToken cancellationToken)
    {
        var prefix = $"{RootFolder}/{feedSlug}/uploads/";
        var ids = new HashSet<string>(StringComparer.Ordinal);
        await foreach (var path in _storage.ListAsync(prefix.TrimEnd('/'), cancellationToken))
        {
            if (path.StartsWith(prefix, StringComparison.Ordinal))
            {
                var id = path[prefix.Length..].Split('/')[0];
                if (IsValidUploadId(id))
                {
                    ids.Add(id);
                }
            }
        }

        return ids.Order(StringComparer.Ordinal).ToList();
    }

    private async Task<List<(string Path, long Offset, long Length)>> ListChunksOrNullAsync(string feedSlug, string id, CancellationToken cancellationToken)
    {
        var folder = GetUploadPath(feedSlug, id, null);
        var started = false;
        var chunks = new List<(string Path, long Offset, long Length)>();
        await foreach (var path in _storage.ListAsync(folder, cancellationToken))
        {
            var name = path[(path.LastIndexOf('/') + 1)..];
            if (name == StartMarker)
            {
                started = true;
                continue;
            }

            var match = ChunkRegex().Match(name);
            if (match.Success)
            {
                chunks.Add((path, long.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture), long.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture)));
            }
        }

        return started ? chunks.OrderBy(c => c.Offset).ToList() : null;
    }

    private IEnumerable<string> GetReadSlugs(Feed feed)
    {
        if (!feed.IsGroup)
        {
            return [feed.Slug];
        }

        return (_groups.GetMembersOrNull(feed.Id) ?? []).Select(m => m.Slug);
    }

    private async Task<Stream> TryGetAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            return await _storage.GetAsync(path, cancellationToken);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Every storage provider reports missing content its own way.
            return null;
        }
    }

    private static string GetUploadPath(string feedSlug, string id, string name)
    {
        var folder = $"{RootFolder}/{feedSlug}/uploads/{id}";
        return name == null ? folder : $"{folder}/{name}";
    }

    [GeneratedRegex(@"\A\d{14}-[a-f0-9]{32}\z", RegexOptions.CultureInvariant)]
    private static partial Regex UploadIdRegex();

    [GeneratedRegex(@"\A(\d{16})-(\d{16})\z", RegexOptions.CultureInvariant)]
    private static partial Regex ChunkRegex();
}
