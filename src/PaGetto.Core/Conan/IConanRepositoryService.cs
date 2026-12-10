using System.Collections.Generic;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using PaGetto.Core.Entities;
using PaGetto.Core.Maven;

namespace PaGetto.Core.Conan;

/// <summary>
/// The Conan 2 remote of a Conan feed (<see cref="FeedType.Conan"/>): the recipes and binaries
/// uploaded to it, combined with those of its mirrors. A recipe version (<c>name/version[@user/channel]</c>)
/// is an <see cref="Artifact"/> version named as <see cref="ConanReference.GetPackageName"/> says; the
/// files of all its recipe revisions and binaries are its <see cref="ArtifactFile"/> rows (see
/// <see cref="ConanStoredFile"/>). A revision exists once its <c>conanmanifest.txt</c> is stored,
/// which Conan uploads last, and it was created when that file was stored.
/// </summary>
public interface IConanRepositoryService
{
    /// <summary>
    /// Searches the feed's recipe versions and its mirrors' with a pattern in which <c>*</c> matches
    /// anything: a pattern without a slash against the name, as ConanCenter does, any other against
    /// <c>name/version</c> and <c>name/version@user/channel</c>.
    /// </summary>
    /// <returns>The references as search results have them (<see cref="ConanReference.ToSearchResult"/>).</returns>
    Task<IReadOnlyList<string>> SearchAsync(Feed feed, string query, bool ignoreCase, CancellationToken cancellationToken);

    /// <summary>
    /// Lists the revisions of a recipe version. Those of the mirrors are included unless the version
    /// was uploaded to the feed.
    /// </summary>
    /// <returns>The revisions, newest first. Empty if neither the feed nor a mirror has the recipe.</returns>
    Task<IReadOnlyList<ConanRevision>> ListRecipeRevisionsAsync(Feed feed, ConanReference reference, CancellationToken cancellationToken);

    /// <summary>
    /// Lists the revisions of a binary of a recipe revision, with the mirrors' unless the version was
    /// uploaded to the feed.
    /// </summary>
    /// <returns>The revisions, newest first. Empty if neither the feed nor a mirror has the binary.</returns>
    Task<IReadOnlyList<ConanRevision>> ListPackageRevisionsAsync(
        Feed feed,
        ConanReference reference,
        string recipeRevision,
        string packageId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Lists the files of a recipe revision, or of a package revision when
    /// <paramref name="packageId"/> is given. A revision that only a mirror has is downloaded and
    /// stored in the feed first.
    /// </summary>
    /// <returns>The paths of the files below the revision, or null if the revision does not exist.</returns>
    Task<IReadOnlyList<string>> ListFilesAsync(
        Feed feed,
        ConanReference reference,
        string recipeRevision,
        string packageId,
        string packageRevision,
        CancellationToken cancellationToken);

    /// <summary>
    /// Serves a file of a recipe or package revision. The revision is stored from a mirror first when
    /// the feed doesn't have the file.
    /// </summary>
    /// <param name="feed">The feed.</param>
    /// <param name="reference">The recipe version.</param>
    /// <param name="file">The file.</param>
    /// <param name="countDownload">Whether a download of the recipe or binary is counted.</param>
    /// <param name="cancellationToken">A token to cancel the task.</param>
    /// <returns>The content, or null if the file does not exist.</returns>
    Task<MavenContent> GetFileAsync(Feed feed, ConanReference reference, ConanStoredFile file, bool countDownload, CancellationToken cancellationToken);

    /// <summary>
    /// The binaries of a recipe revision, or of its latest revision when
    /// <paramref name="recipeRevision"/> is null: each package id with the settings, options and
    /// requirements of its latest revision, as Conan's package search returns them. The mirrors'
    /// binaries are included unless the version was uploaded to the feed.
    /// </summary>
    /// <returns>The binaries by package id, or null if the recipe revision does not exist.</returns>
    Task<JsonObject> SearchPackagesAsync(Feed feed, ConanReference reference, string recipeRevision, CancellationToken cancellationToken);

    /// <summary>
    /// Stores an uploaded file of a recipe or package revision, creating the recipe version with the
    /// first file. The same content again changes nothing; other content for a file of a complete
    /// revision is refused unless the feed allows overwriting.
    /// </summary>
    Task<MavenPutResult> PutFileAsync(
        Feed feed,
        ConanReference reference,
        ConanStoredFile file,
        Stream content,
        long maxBytes,
        CancellationToken cancellationToken);

    /// <summary>
    /// Deletes a recipe version with all its revisions and binaries, through
    /// <see cref="Artifacts.ArtifactPublisher.DeleteAsync"/>, so the recycle bin applies.
    /// </summary>
    /// <returns>False if the feed doesn't have the version.</returns>
    Task<bool> DeleteRecipeAsync(Feed feed, ConanReference reference, string deletedBy, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes the files of a version whose names start with <paramref name="prefix"/> (see
    /// <see cref="ConanStoredFile"/>): a recipe revision with its binaries, the binaries of a recipe
    /// revision, a binary with its revisions, or a package revision. When that is every file, the
    /// version is deleted as <see cref="DeleteRecipeAsync"/> does; otherwise the files are removed at once.
    /// </summary>
    /// <returns>False if the feed doesn't have such files.</returns>
    Task<bool> DeleteFilesAsync(Feed feed, ConanReference reference, string prefix, string deletedBy, CancellationToken cancellationToken);
}
