using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PaGetto.Core.Artifacts;
using PaGetto.Core.Entities;
using PaGetto.Core.Extensions;
using PaGetto.Core.Feeds;

namespace PaGetto.Core.Oci;

public class OciRegistryService : IOciRegistryService
{
    /// <summary>
    /// The largest manifest the registry accepts, the limit the distribution specification
    /// suggests registries accept at least.
    /// </summary>
    public const int MaxManifestBytes = 4 * 1024 * 1024;

    // The length of the database column of descriptions.
    private const int MaxDescriptionLength = 4000;

    private readonly IArtifactDatabase _artifacts;
    private readonly IArtifactStorageService _storage;
    private readonly OciBlobStore _blobs;
    private readonly IFeedSettingsResolver _feedSettings;
    private readonly SystemTime _time;

    public OciRegistryService(
        IArtifactDatabase artifacts,
        IArtifactStorageService storage,
        OciBlobStore blobs,
        IFeedSettingsResolver feedSettings,
        SystemTime time)
    {
        _artifacts = artifacts ?? throw new ArgumentNullException(nameof(artifacts));
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
        _blobs = blobs ?? throw new ArgumentNullException(nameof(blobs));
        _feedSettings = feedSettings ?? throw new ArgumentNullException(nameof(feedSettings));
        _time = time ?? throw new ArgumentNullException(nameof(time));
    }

    public async Task<OciStoredManifest> GetManifestOrNullAsync(Feed feed, string repository, string reference, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(feed);

        var digest = await ResolveOrNullAsync(feed, repository, reference, cancellationToken);
        if (digest == null)
        {
            return null;
        }

        var version = await _artifacts.FindVersionOrNullAsync(feed.Id, repository, digest, cancellationToken);
        var manifest = OciManifest.FromMetadataJson(version?.MetadataJson);
        if (manifest == null)
        {
            return null;
        }

        await using var archive = await _storage.GetArchiveStreamAsync(feed.Slug, repository, version.Version, cancellationToken);
        if (archive == null)
        {
            return null;
        }

        using var content = new MemoryStream();
        await archive.CopyToAsync(content, cancellationToken);

        return new OciStoredManifest
        {
            Digest = version.Version,
            MediaType = manifest.MediaType,
            Content = content.ToArray(),
        };
    }

    public async Task<OciManifestPushResult> PushManifestAsync(Feed feed, string repository, string reference, byte[] content, string contentType, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(feed);
        ArgumentNullException.ThrowIfNull(content);

        if (content.Length > MaxManifestBytes)
        {
            return Refused(OciManifestPushStatus.TooLarge, $"The manifest is larger than {MaxManifestBytes / (1024 * 1024)} MiB.");
        }

        var digest = OciDigest.Compute(content);
        if (OciDigest.IsValid(reference) && reference != digest)
        {
            return Refused(OciManifestPushStatus.DigestMismatch, $"The manifest's digest is {digest}, not {reference}.");
        }

        if (!OciManifest.TryParse(content, contentType, out var manifest, out var error))
        {
            return Refused(OciManifestPushStatus.Invalid, error);
        }

        // A manifest can only be served whole: what it references must be there.
        var blobs = manifest.BlobDigests.Distinct().ToList();
        if (blobs.Count > 0)
        {
            var stored = new HashSet<string>(StringComparer.Ordinal);
            await foreach (var blob in _blobs.ListDigestsAsync(feed.Slug, cancellationToken))
            {
                stored.Add(blob);
            }

            var missing = blobs.FirstOrDefault(b => !stored.Contains(b));
            if (missing != null)
            {
                return Refused(OciManifestPushStatus.BlobUnknown, $"The blob {missing} is not in the repository.", missing);
            }
        }

        foreach (var child in manifest.Manifests.Select(m => m.Digest).Distinct())
        {
            if (await _artifacts.FindVersionOrNullAsync(feed.Id, repository, child, cancellationToken) == null)
            {
                return Refused(OciManifestPushStatus.ManifestUnknown, $"The manifest {child} is not in the repository.", child);
            }
        }

        var description = manifest.Annotations.GetValueOrDefault(OciAnnotations.Description);
        var version = new ArtifactVersion
        {
            Version = digest,
            NormalizedVersion = digest,
            Listed = true,
            Description = description?.Length > MaxDescriptionLength ? description[..MaxDescriptionLength] : description,
            MetadataJson = manifest.ToMetadataJson(),
            ContentHash = OciDigest.GetHex(digest),
            Size = content.Length + manifest.BlobSize,
            Published = _time.UtcNow,
        };

        using (var archive = new MemoryStream(content, writable: false))
        {
            // Pushing a manifest that is already stored only moves the tag.
            await ArtifactPublisher.AddAsync(_artifacts, _storage, feed, repository, version, archive, readme: null, cancellationToken);
        }

        if (!OciDigest.IsValid(reference))
        {
            await _artifacts.SetTagAsync(feed.Id, repository, reference, digest, cancellationToken);
        }

        return new OciManifestPushResult
        {
            Status = OciManifestPushStatus.Success,
            Digest = digest,
            SubjectDigest = manifest.Subject?.Digest,
        };
    }

    public async Task<bool> DeleteManifestAsync(Feed feed, string repository, string digest, string deletedBy, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(feed);

        return await ArtifactPublisher.DeleteAsync(_artifacts, _storage, _feedSettings, feed, repository, digest, deletedBy, cancellationToken);
    }

    public async Task<bool> DeleteTagAsync(Feed feed, string repository, string tag, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(feed);

        // Tags are case-sensitive; the database may compare them regardless of case.
        var tags = await _artifacts.FindTagsAsync(feed.Id, repository, cancellationToken);
        if (!tags.Any(t => t.Name == tag))
        {
            return false;
        }

        return await _artifacts.RemoveTagAsync(feed.Id, repository, tag, cancellationToken);
    }

    public async Task<IReadOnlyList<string>> ListTagsOrNullAsync(Feed feed, string repository, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(feed);

        var versions = await _artifacts.FindVersionsAsync(feed.Id, repository, cancellationToken);
        if (versions.Count == 0)
        {
            return null;
        }

        // A tag of a manifest in the recycle bin or in quarantine is not served.
        var served = versions.Select(v => v.Version).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var tags = await _artifacts.FindTagsAsync(feed.Id, repository, cancellationToken);

        return tags
            .Where(t => served.Contains(t.Version))
            .Select(t => t.Name)
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    public async Task<IReadOnlyList<string>> ListRepositoriesAsync(Feed feed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(feed);

        return (await _artifacts.FindNamesAsync(feed.Id, cancellationToken)).Order(StringComparer.Ordinal).ToList();
    }

    public async Task<IReadOnlyList<OciDescriptor>> ListReferrersAsync(Feed feed, string repository, string digest, string artifactType, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(feed);

        var referrers = new List<OciDescriptor>();
        foreach (var version in await _artifacts.FindVersionsAsync(feed.Id, repository, cancellationToken))
        {
            var manifest = OciManifest.FromMetadataJson(version.MetadataJson);
            if (manifest?.Subject?.Digest != digest
                || (!string.IsNullOrEmpty(artifactType) && manifest.ArtifactType != artifactType))
            {
                continue;
            }

            referrers.Add(new OciDescriptor
            {
                MediaType = manifest.MediaType,
                Digest = version.Version,
                Size = version.Size - manifest.BlobSize,
                ArtifactType = manifest.ArtifactType,
                Annotations = manifest.Annotations,
            });
        }

        return referrers.OrderBy(r => r.Digest, StringComparer.Ordinal).ToList();
    }

    public async Task AddDownloadAsync(Feed feed, string repository, string digest, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(feed);

        await _artifacts.AddDownloadAsync(feed.Id, repository, digest, cancellationToken);
    }

    public async Task<Stream> OpenBlobOrNullAsync(Feed feed, string digest, CancellationToken cancellationToken)
    {
        return await _blobs.OpenOrNullAsync(feed, digest, cancellationToken);
    }

    public async Task<string> StartUploadAsync(Feed feed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(feed);

        return await _blobs.StartUploadAsync(feed.Slug, cancellationToken);
    }

    public async Task<long?> GetUploadLengthOrNullAsync(Feed feed, string id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(feed);

        return OciBlobStore.IsValidUploadId(id) ? await _blobs.GetUploadLengthOrNullAsync(feed.Slug, id, cancellationToken) : null;
    }

    public async Task<OciUploadResult> AppendUploadAsync(Feed feed, string id, Stream content, long? start, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);

        var length = await GetUploadLengthOrNullAsync(feed, id, cancellationToken);
        if (length == null)
        {
            return OciUploadResult.Of(OciUploadStatus.UploadUnknown);
        }

        if (start != null && start != length)
        {
            return OciUploadResult.Of(OciUploadStatus.RangeInvalid, length.Value);
        }

        return await AppendAsync(feed, id, length.Value, content, cancellationToken);
    }

    public async Task<OciUploadResult> CompleteUploadAsync(Feed feed, string id, string digest, Stream content, CancellationToken cancellationToken)
    {
        var length = await GetUploadLengthOrNullAsync(feed, id, cancellationToken);
        if (length == null)
        {
            return OciUploadResult.Of(OciUploadStatus.UploadUnknown);
        }

        try
        {
            if (content != null)
            {
                var appended = await AppendAsync(feed, id, length.Value, content, cancellationToken);
                if (appended.Status != OciUploadStatus.Success)
                {
                    return appended;
                }
            }

            await using var upload = await _blobs.OpenUploadOrNullAsync(feed.Slug, id, cancellationToken);
            if (upload == null)
            {
                return OciUploadResult.Of(OciUploadStatus.UploadUnknown);
            }

            return await StoreAsync(feed, digest, upload, cancellationToken);
        }
        finally
        {
            await _blobs.DeleteUploadAsync(feed.Slug, id, CancellationToken.None);
        }
    }

    public async Task<OciUploadResult> PutBlobAsync(Feed feed, string digest, Stream content, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(feed);
        ArgumentNullException.ThrowIfNull(content);

        return await StoreAsync(feed, digest, content, cancellationToken);
    }

    public async Task<bool> CanMountBlobAsync(Feed feed, string digest, CancellationToken cancellationToken)
    {
        await using var blob = await _blobs.OpenOrNullAsync(feed, digest, cancellationToken);
        return blob != null;
    }

    public async Task<bool> CancelUploadAsync(Feed feed, string id, CancellationToken cancellationToken)
    {
        if (await GetUploadLengthOrNullAsync(feed, id, cancellationToken) == null)
        {
            return false;
        }

        await _blobs.DeleteUploadAsync(feed.Slug, id, cancellationToken);
        return true;
    }

    private async Task<OciUploadResult> AppendAsync(Feed feed, string id, long length, Stream content, CancellationToken cancellationToken)
    {
        var maxBytes = _feedSettings.GetMaxPackageSizeBytes(feed);

        OciTempFile chunk;
        try
        {
            chunk = await OciTempFile.ReadAsync(content, maxBytes - length, maxBytes, cancellationToken);
        }
        catch (ArtifactFileTooLargeException)
        {
            return OciUploadResult.Of(OciUploadStatus.TooLarge, length);
        }

        using (chunk)
        {
            await _blobs.AppendAsync(feed.Slug, id, length, chunk.Stream, chunk.Size, cancellationToken);
            return OciUploadResult.Of(OciUploadStatus.Success, length + chunk.Size);
        }
    }

    private async Task<OciUploadResult> StoreAsync(Feed feed, string digest, Stream content, CancellationToken cancellationToken)
    {
        var maxBytes = _feedSettings.GetMaxPackageSizeBytes(feed);

        OciTempFile blob;
        try
        {
            blob = await OciTempFile.ReadAsync(content, maxBytes, maxBytes, cancellationToken);
        }
        catch (ArtifactFileTooLargeException)
        {
            return OciUploadResult.Of(OciUploadStatus.TooLarge);
        }

        using (blob)
        {
            if (blob.Digest != digest)
            {
                return OciUploadResult.Of(OciUploadStatus.DigestInvalid, blob.Size);
            }

            await _blobs.PutAsync(feed.Slug, digest, blob.Stream, cancellationToken);
            return OciUploadResult.Of(OciUploadStatus.Success, blob.Size);
        }
    }

    private async Task<string> ResolveOrNullAsync(Feed feed, string repository, string reference, CancellationToken cancellationToken)
    {
        if (OciDigest.IsValid(reference))
        {
            return reference;
        }

        var tags = await _artifacts.FindTagsAsync(feed.Id, repository, cancellationToken);
        return tags.FirstOrDefault(t => t.Name == reference)?.Version;
    }

    private static OciManifestPushResult Refused(OciManifestPushStatus status, string message, string digest = null)
    {
        return new OciManifestPushResult { Status = status, Message = message, Digest = digest };
    }
}
