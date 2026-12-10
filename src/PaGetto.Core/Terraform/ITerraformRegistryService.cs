using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using PaGetto.Core.Entities;

namespace PaGetto.Core.Terraform;

/// <summary>
/// The modules and providers of Terraform feeds: version lists and downloads, with the versions of
/// the feed's mirrors, and publishing. A module or provider with a version published to the feed is
/// never looked up on the mirrors.
/// </summary>
public interface ITerraformRegistryService
{
    /// <summary>
    /// Lists the versions of a module: the feed's listed versions and the mirrors' other versions.
    /// </summary>
    /// <returns>The versions, newest first, or null if neither the feed nor a mirror has the module.</returns>
    Task<IReadOnlyList<string>> ListModuleVersionsOrNullAsync(Feed feed, string @namespace, string name, string system, CancellationToken cancellationToken);

    /// <summary>
    /// Finds where a module version is downloaded from, storing a mirror's version in the feed
    /// when it can be (see <see cref="TerraformModuleSource"/>).
    /// </summary>
    /// <returns>The download, or null if neither the feed nor a mirror has the version.</returns>
    Task<TerraformModuleDownload> GetModuleDownloadOrNullAsync(
        Feed feed, string @namespace, string name, string system, string version, CancellationToken cancellationToken);

    /// <summary>
    /// Publishes a module version from its archive, a <c>.tar.gz</c> or <c>.zip</c>.
    /// </summary>
    Task<TerraformPublishResult> PublishModuleAsync(
        Feed feed, string @namespace, string name, string system, string version, Stream archive, long maxBytes, CancellationToken cancellationToken);

    /// <summary>
    /// Lists the versions of a provider with their protocols and platforms: the feed's listed
    /// versions and the mirrors' other versions.
    /// </summary>
    /// <returns>The versions, newest first, or null if neither the feed nor a mirror has the provider.</returns>
    Task<IReadOnlyList<TerraformVersionInfo>> ListProviderVersionsOrNullAsync(Feed feed, string @namespace, string type, CancellationToken cancellationToken);

    /// <summary>
    /// Finds a provider version, storing a mirror's version in the feed with its checksums,
    /// signature and signing keys. Its packages are stored on their first download.
    /// </summary>
    /// <returns>The version, or null if neither the feed nor a mirror has it.</returns>
    Task<TerraformRelease> GetProviderReleaseOrNullAsync(Feed feed, string @namespace, string type, string version, CancellationToken cancellationToken);

    /// <summary>
    /// Publishes a provider version from its platform packages, its checksums file and the
    /// detached signature of that file, and the public key of the signature.
    /// </summary>
    Task<TerraformPublishResult> PublishProviderAsync(
        Feed feed, string @namespace, string type, string version, IReadOnlyList<TerraformUploadedFile> files, string signingKey, CancellationToken cancellationToken);

    /// <summary>
    /// Opens a file of a stored version: a module archive, or a provider's package, checksums or
    /// signature. A mirrored provider package is stored on its first download. Downloads of module
    /// archives and provider packages are counted.
    /// </summary>
    /// <param name="feed">The feed that stores the version, not a group feed.</param>
    /// <param name="storedName">The stored name.</param>
    /// <param name="version">The version.</param>
    /// <param name="fileName">The file name.</param>
    /// <param name="cancellationToken">A token to cancel the task.</param>
    /// <returns>The file, or null if the version has no such file.</returns>
    Task<Stream> GetFileStreamOrNullAsync(Feed feed, string storedName, string version, string fileName, CancellationToken cancellationToken);
}
