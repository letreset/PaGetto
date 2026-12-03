using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using PaGetto.Core.Entities;

namespace PaGetto.Core.Oci;

/// <summary>
/// The repositories, manifests, tags and blobs of OCI feeds. A repository is an
/// <see cref="Artifact"/> named by its repository name, a manifest one of its versions named by
/// its digest, and a tag an <see cref="ArtifactTag"/>. Blobs are kept by the <see cref="OciBlobStore"/>.
/// </summary>
public interface IOciRegistryService
{
    /// <summary>
    /// Finds a manifest by a tag or a digest. A feed with mirrors fetches a manifest it doesn't
    /// have from them, and follows the mirrors for the tags it stored from them.
    /// </summary>
    /// <returns>The manifest, or null if neither the repository nor a mirror has the tag or manifest.</returns>
    Task<OciStoredManifest> GetManifestOrNullAsync(Feed feed, string repository, string reference, CancellationToken cancellationToken);

    /// <summary>
    /// Stores a manifest, and points the tag at it when <paramref name="reference"/> is a tag.
    /// Pushing a manifest that is already stored succeeds.
    /// </summary>
    Task<OciManifestPushResult> PushManifestAsync(Feed feed, string repository, string reference, byte[] content, string contentType, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes a manifest by its digest: to the recycle bin when it is on. Its blobs are removed
    /// by the garbage collection once no manifest needs them.
    /// </summary>
    /// <returns>False if the repository has no such manifest.</returns>
    Task<bool> DeleteManifestAsync(Feed feed, string repository, string digest, string deletedBy, CancellationToken cancellationToken);

    /// <summary>
    /// Removes a tag; the manifest stays.
    /// </summary>
    /// <returns>False if the repository has no such tag.</returns>
    Task<bool> DeleteTagAsync(Feed feed, string repository, string tag, CancellationToken cancellationToken);

    /// <summary>
    /// The tags of a repository that point at a manifest it serves, in lexical order.
    /// </summary>
    /// <returns>The tags, or null if the repository does not exist.</returns>
    Task<IReadOnlyList<string>> ListTagsOrNullAsync(Feed feed, string repository, CancellationToken cancellationToken);

    /// <summary>
    /// The repositories of a feed, in lexical order.
    /// </summary>
    Task<IReadOnlyList<string>> ListRepositoriesAsync(Feed feed, CancellationToken cancellationToken);

    /// <summary>
    /// The manifests of a repository whose subject is <paramref name="digest"/>, optionally only
    /// those of one artifact type, as the descriptors of the referrers API.
    /// </summary>
    Task<IReadOnlyList<OciDescriptor>> ListReferrersAsync(Feed feed, string repository, string digest, string artifactType, CancellationToken cancellationToken);

    /// <summary>
    /// Counts a pull of a manifest.
    /// </summary>
    Task AddDownloadAsync(Feed feed, string repository, string digest, CancellationToken cancellationToken);

    /// <summary>
    /// Opens a blob of the feed, fetching it from the feed's mirrors when the feed doesn't have it.
    /// </summary>
    /// <returns>The blob, which can tell its length, or null if neither the feed nor a mirror has it.</returns>
    Task<Stream> OpenBlobOrNullAsync(Feed feed, string repository, string digest, CancellationToken cancellationToken);

    /// <summary>
    /// Starts a blob upload.
    /// </summary>
    /// <returns>The upload's id.</returns>
    Task<string> StartUploadAsync(Feed feed, CancellationToken cancellationToken);

    /// <returns>The number of bytes the upload has, or null if there is no such upload.</returns>
    Task<long?> GetUploadLengthOrNullAsync(Feed feed, string id, CancellationToken cancellationToken);

    /// <summary>
    /// Adds a chunk to an upload.
    /// </summary>
    /// <param name="feed">The feed.</param>
    /// <param name="id">The upload's id.</param>
    /// <param name="content">The chunk.</param>
    /// <param name="start">Where the client says the chunk starts, or null.</param>
    /// <param name="cancellationToken">A token to cancel the task.</param>
    Task<OciUploadResult> AppendUploadAsync(Feed feed, string id, Stream content, long? start, CancellationToken cancellationToken);

    /// <summary>
    /// Completes an upload with its last chunk, which may be empty, and stores the blob if its
    /// digest is <paramref name="digest"/>. The upload is removed either way, unless it is unknown.
    /// </summary>
    Task<OciUploadResult> CompleteUploadAsync(Feed feed, string id, string digest, Stream content, CancellationToken cancellationToken);

    /// <summary>
    /// Stores a blob sent in one request.
    /// </summary>
    Task<OciUploadResult> PutBlobAsync(Feed feed, string digest, Stream content, CancellationToken cancellationToken);

    /// <summary>
    /// Whether a blob another repository pushed can be used by the repository a client mounts it
    /// in: blobs are shared by the repositories of a feed, so whether the feed has it.
    /// </summary>
    Task<bool> CanMountBlobAsync(Feed feed, string digest, CancellationToken cancellationToken);

    /// <summary>
    /// Cancels an upload.
    /// </summary>
    /// <returns>False if there is no such upload.</returns>
    Task<bool> CancelUploadAsync(Feed feed, string id, CancellationToken cancellationToken);
}
