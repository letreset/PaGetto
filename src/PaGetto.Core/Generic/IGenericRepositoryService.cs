using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using PaGetto.Core.Entities;
using PaGetto.Core.Maven;

namespace PaGetto.Core.Generic;

/// <summary>
/// The files of a generic feed (<see cref="FeedType.Generic"/>): files of any kind stored at a path,
/// combined with those of its mirrors. Each file is an <see cref="Artifact"/> named by its lowercased
/// path, with the one version <see cref="GenericPath.Version"/> whose only <see cref="ArtifactFile"/>
/// is the file's content, so a file has its SHA-1, MD5, SHA-256 and SHA-512.
/// </summary>
public interface IGenericRepositoryService
{
    /// <summary>
    /// Serves a file or its checksum. A file that only a mirror has is downloaded from it and
    /// stored in the feed first.
    /// </summary>
    /// <param name="feed">The feed.</param>
    /// <param name="path">The path of a file or checksum.</param>
    /// <param name="countDownload">Whether the download of a file is counted.</param>
    /// <param name="cancellationToken">A token to cancel the task.</param>
    /// <returns>The content, or null if the file does not exist.</returns>
    Task<MavenContent> GetAsync(Feed feed, GenericPath path, bool countDownload, CancellationToken cancellationToken);

    /// <summary>
    /// Finds a stored file with its version, without asking the mirrors.
    /// </summary>
    /// <returns>The file with its <see cref="ArtifactFile.ArtifactVersion"/>, or null.</returns>
    Task<ArtifactFile> FindFileOrNullAsync(Feed feed, GenericPath path, CancellationToken cancellationToken);

    /// <summary>
    /// Lists the files and folders of a folder: the files stored in the feed, not those of its mirrors.
    /// </summary>
    /// <param name="feed">The feed.</param>
    /// <param name="path">The path of a folder.</param>
    /// <param name="cancellationToken">A token to cancel the task.</param>
    /// <returns>The folders, then the files, each by name; null if the folder has no files and is not the root.</returns>
    Task<IReadOnlyList<GenericEntry>> ListAsync(Feed feed, GenericPath path, CancellationToken cancellationToken);

    /// <summary>
    /// Stores a file uploaded to a path. An uploaded checksum is checked against the stored file
    /// instead, and not stored.
    /// </summary>
    /// <param name="feed">The feed.</param>
    /// <param name="path">The path of a file.</param>
    /// <param name="content">The uploaded content.</param>
    /// <param name="maxBytes">The most a file may have.</param>
    /// <param name="cancellationToken">A token to cancel the task.</param>
    Task<MavenPutResult> PutAsync(Feed feed, GenericPath path, Stream content, long maxBytes, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes a file: moves it to the recycle bin when that is on, else removes it.
    /// </summary>
    /// <param name="feed">The feed.</param>
    /// <param name="path">The path of a file.</param>
    /// <param name="deletedBy">Who deletes it, kept in the recycle bin.</param>
    /// <param name="cancellationToken">A token to cancel the task.</param>
    /// <returns>False if the feed doesn't have the file.</returns>
    Task<bool> DeleteAsync(Feed feed, GenericPath path, string deletedBy, CancellationToken cancellationToken);
}
