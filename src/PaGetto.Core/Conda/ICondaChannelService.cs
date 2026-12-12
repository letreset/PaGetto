using System.IO;
using System.Threading;
using System.Threading.Tasks;
using PaGetto.Core.Entities;

namespace PaGetto.Core.Conda;

/// <summary>
/// The conda channel of a conda feed: the index of each subdir, the package files with mirroring,
/// and uploads.
/// </summary>
public interface ICondaChannelService
{
    /// <summary>
    /// The index of a subdir, with the packages of the feed's mirrors.
    /// </summary>
    /// <returns>The index, or null if <paramref name="subdir"/> is not a subdir conda knows.</returns>
    Task<CondaIndexFile> GetIndexAsync(Feed feed, string subdir, CondaIndexFormat format, CancellationToken cancellationToken);

    /// <summary>
    /// Opens a package file, storing it from the feed's mirrors first when the feed doesn't have it.
    /// </summary>
    /// <returns>The file, or null if neither the feed nor a mirror has it.</returns>
    Task<CondaDownload> DownloadOrNullAsync(Feed feed, string subdir, string fileName, bool countDownload, CancellationToken cancellationToken);

    /// <summary>
    /// Stores an uploaded package file at <c>{subdir}/{fileName}</c>.
    /// </summary>
    Task<CondaUploadResult> UploadAsync(Feed feed, string subdir, string fileName, Stream content, long maxBytes, CancellationToken cancellationToken);
}
