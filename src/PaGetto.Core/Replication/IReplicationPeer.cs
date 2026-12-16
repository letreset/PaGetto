using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace PaGetto.Core.Replication;

/// <summary>
/// One side of a replication: a feed of this server or of another one.
/// </summary>
public interface IReplicationPeer
{
    Task<FeedInventory> GetInventoryAsync(bool includeQuarantined, CancellationToken cancellationToken);

    /// <summary>
    /// A version as a bundle (see <see cref="Transfer.BundleService.ExportVersionOrNullAsync"/>), in a
    /// temporary file that is deleted when the stream is disposed.
    /// </summary>
    /// <returns>The bundle, or null if the version or some of its content is not stored.</returns>
    Task<Stream> ExportVersionOrNullAsync(string name, string version, CancellationToken cancellationToken);

    Task ImportVersionAsync(Stream bundle, CancellationToken cancellationToken);

    /// <returns>False if the feed doesn't have the version.</returns>
    Task<bool> SetListedAsync(string name, string version, bool listed, CancellationToken cancellationToken);

    /// <returns>False if the feed doesn't have the version.</returns>
    Task<bool> DeleteVersionAsync(string name, string version, CancellationToken cancellationToken);

    /// <returns>False if the feed doesn't have the version.</returns>
    Task<bool> SetTagAsync(string name, string tag, string version, CancellationToken cancellationToken);

    /// <returns>False if the package doesn't have the tag.</returns>
    Task<bool> RemoveTagAsync(string name, string tag, CancellationToken cancellationToken);

    Task<bool> HasBlobAsync(string digest, CancellationToken cancellationToken);

    /// <returns>A blob of an OCI feed, or null if it is not stored.</returns>
    Task<Stream> OpenBlobOrNullAsync(string digest, CancellationToken cancellationToken);

    /// <summary>
    /// Stores a blob whose digest the caller has checked.
    /// </summary>
    Task PutBlobAsync(string digest, Stream content, CancellationToken cancellationToken);
}
