using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using NuGet.Packaging;
using NuGet.Packaging.Core;
using NuGet.Versioning;
using PaGetto.Core.Artifacts;
using PaGetto.Core.Entities;
using PaGetto.Core.Indexing;
using PaGetto.Core.Maven;
using PaGetto.Core.Npm;
using PaGetto.Core.PyPI;

namespace PaGetto.Core.Migration;

/// <summary>
/// Stores the files of a repository manager in a feed, the way the feed type's clients would
/// publish them but with their original dates. Scoped: an import uses a scope for each file, so
/// the database context doesn't keep them all.
/// </summary>
public class RepositoryFileStore
{
    private readonly IContext _context;
    private readonly IArtifactDatabase _artifacts;
    private readonly IPackageIndexingService _nuget;
    private readonly INpmPackageService _npm;
    private readonly NpmUpstreamClient _npmSource;
    private readonly IMavenRepositoryService _maven;
    private readonly IPyPIPackageService _pypi;
    private readonly PyPIUpstreamClient _pypiSource;

    public RepositoryFileStore(
        IContext context,
        IArtifactDatabase artifacts,
        IPackageIndexingService nuget,
        INpmPackageService npm,
        NpmUpstreamClient npmSource,
        IMavenRepositoryService maven,
        IPyPIPackageService pypi,
        PyPIUpstreamClient pypiSource)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _artifacts = artifacts ?? throw new ArgumentNullException(nameof(artifacts));
        _nuget = nuget ?? throw new ArgumentNullException(nameof(nuget));
        _npm = npm ?? throw new ArgumentNullException(nameof(npm));
        _npmSource = npmSource ?? throw new ArgumentNullException(nameof(npmSource));
        _maven = maven ?? throw new ArgumentNullException(nameof(maven));
        _pypi = pypi ?? throw new ArgumentNullException(nameof(pypi));
        _pypiSource = pypiSource ?? throw new ArgumentNullException(nameof(pypiSource));
    }

    /// <summary>
    /// Whether a feed computes a file itself (Maven's checksums and metadata), so it is neither
    /// copied nor reported.
    /// </summary>
    public static bool IsComputed(FeedType type, RepositoryFile file)
    {
        ArgumentNullException.ThrowIfNull(file);

        return type == FeedType.Maven
            && (file.FileName == MavenPath.MetadataFileName
                || MavenChecksums.TryParse(file.FileName, out _, out _));
    }

    /// <summary>
    /// Why a file is not one of a package of the feed type, or null if it is one.
    /// </summary>
    public static string GetSkipReasonOrNull(FeedType type, RepositoryFile file)
    {
        ArgumentNullException.ThrowIfNull(file);

        return type switch
        {
            FeedType.NuGet => IsNuGetPackage(file) ? null : "Not a .nupkg package.",
            FeedType.Npm => file.FileName.EndsWith(".tgz", StringComparison.OrdinalIgnoreCase) ? null : "Not a .tgz package.",
            FeedType.Maven => MavenPath.TryParse(file.Path, out _) ? null : "Not a file of a Maven version that can be stored.",
            _ => GetPythonFileOrNull(file) != null ? null : "Not a wheel or sdist with a valid name and version.",
        };
    }

    /// <summary>
    /// The name of the package a file belongs to, for feed types whose index knows more about a
    /// package than its files do: npm's dist-tags and deprecations, and yanked Python files.
    /// </summary>
    /// <returns>The name, or null if there is nothing more to copy or the name is not known.</returns>
    public static string GetIndexedNameOrNull(FeedType type, RepositoryFile file)
    {
        ArgumentNullException.ThrowIfNull(file);

        return type switch
        {
            FeedType.Npm => GetNpmIdentityOrNull(file)?.Name,
            FeedType.PyPI => GetPythonFileOrNull(file) is { } python ? PyPIPackageName.Normalize(python.Name) : null,
            _ => null,
        };
    }

    /// <summary>
    /// Finds what the feed has for a file, going by what the repository manager lists about it.
    /// </summary>
    /// <returns>That the file is there or in conflict, or null if it has to be downloaded.</returns>
    public async Task<ImportedFile> FindOrNullAsync(Feed feed, RepositoryFile file, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(feed);
        ArgumentNullException.ThrowIfNull(file);

        switch (feed.Type)
        {
            case FeedType.NuGet:
                return file.PackageName != null && NuGetVersion.TryParse(file.PackageVersion, out var version)
                    ? await FindNuGetAsync(feed, file, file.PackageName, version, file.Size, cancellationToken)
                    : null;

            case FeedType.Npm:
                return GetNpmIdentityOrNull(file) is { } identity
                    ? await FindNpmAsync(feed, file, identity.Name, identity.Version, cancellationToken)
                    : null;

            case FeedType.Maven:
                return MavenPath.TryParse(file.Path, out var path)
                    ? await FindFileAsync(feed, file, path.PackageName, path.Version, path.FileName, cancellationToken)
                    : null;

            default:
                return GetPythonFileOrNull(file) is { } python
                    ? await FindFileAsync(feed, file, PyPIPackageName.Normalize(python.Name), python.FileName.Version, python.FileName.FileName, cancellationToken)
                    : null;
        }
    }

    /// <summary>
    /// Stores a downloaded file in the feed, unless the feed has its version or file.
    /// </summary>
    /// <param name="feed">The feed.</param>
    /// <param name="source">The repository as a feed that mirrors it, for what its index knows about a package.</param>
    /// <param name="file">The file, for which <see cref="GetSkipReasonOrNull"/> has no reason to skip it.</param>
    /// <param name="content">Its content.</param>
    /// <param name="cancellationToken">A token to cancel the task.</param>
    public async Task<ImportedFile> StoreAsync(Feed feed, Feed source, RepositoryFile file, ArtifactFileContent content, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(feed);
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(content);

        return feed.Type switch
        {
            FeedType.NuGet => await StoreNuGetAsync(feed, file, content, cancellationToken),
            FeedType.Npm => await StoreNpmAsync(feed, source, file, content, cancellationToken),
            FeedType.Maven => await StoreMavenAsync(feed, file, content, cancellationToken),
            _ => await StorePythonAsync(feed, file, content, cancellationToken),
        };
    }

    /// <summary>
    /// Copies what the repository's index knows about a package whose files are stored.
    /// </summary>
    /// <returns>Why that failed, or null.</returns>
    public async Task<string> CopyIndexAsync(Feed feed, Feed source, string name, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(feed);

        return feed.Type == FeedType.Npm
            ? await CopyNpmIndexAsync(feed, source, name, cancellationToken)
            : await CopyPythonIndexAsync(feed, source, name, cancellationToken);
    }

    private async Task<string> CopyNpmIndexAsync(Feed feed, Feed source, string name, CancellationToken cancellationToken)
    {
        var listing = await _npmSource.ListVersionsAsync(source, name, cancellationToken);
        if (listing.Count == 0)
        {
            return "The package's document could not be read, so its dist-tags and deprecations were not copied.";
        }

        // A version copied by an earlier run may have been deprecated since.
        var storedName = NpmPackageName.Normalize(name);
        var stored = await _artifacts.FindVersionsAsync(feed.Id, storedName, cancellationToken);
        foreach (var deprecated in listing.Where(v => v.Deprecated != null))
        {
            var version = stored.FirstOrDefault(v => v.Listed && string.Equals(v.Version, deprecated.Version, StringComparison.OrdinalIgnoreCase));
            if (version != null && JsonNode.Parse(version.MetadataJson) is JsonObject manifest)
            {
                manifest["deprecated"] = deprecated.Deprecated;
                await _artifacts.UpdateVersionAsync(feed.Id, storedName, version.Version, listed: false, manifest.ToJsonString(), cancellationToken);
            }
        }

        string failure = null;
        foreach (var (tag, version) in listing[0].DistTags)
        {
            // NotFound is a tag of a version that was not copied, which is reported on its own.
            var result = await _npm.SetDistTagAsync(feed, name, tag, version, cancellationToken);
            if (result.Status == NpmStatus.Invalid)
            {
                failure = result.Message;
            }
        }

        return failure;
    }

    private async Task<string> CopyPythonIndexAsync(Feed feed, Feed source, string name, CancellationToken cancellationToken)
    {
        var files = await _pypiSource.GetFilesAsync(source, name, cancellationToken);
        if (files.Count == 0)
        {
            return "The project's page could not be read, so yanked versions were not marked as yanked.";
        }

        foreach (var version in files.GroupBy(f => f.Version).Where(v => v.All(f => f.Yanked)))
        {
            await _artifacts.SetListedAsync(feed.Id, name, version.Key, listed: false, cancellationToken);
        }

        return null;
    }

    private async Task<ImportedFile> StoreNuGetAsync(Feed feed, RepositoryFile file, ArtifactFileContent content, CancellationToken cancellationToken)
    {
        PackageIdentity identity;
        try
        {
            using var reader = new PackageArchiveReader(content.Stream, leaveStreamOpen: true);
            identity = reader.GetIdentity();
        }
        catch (Exception e)
        {
            return Failed(file, $"Not a valid NuGet package: {e.Message}");
        }

        if (await FindNuGetAsync(feed, file, identity.Id, identity.Version, content.Size, cancellationToken) is { } found)
        {
            return found;
        }

        content.Stream.Position = 0;
        var result = await _nuget.IndexAsync(feed.Id, feed.Slug, content.Stream, cacheFeedUrl: null, file.CreatedAtUtc, cancellationToken);

        return result == PackageIndexingResult.Success ? Copied(file) : Failed(file, $"The feed refused the package: {result}.");
    }

    private async Task<ImportedFile> StoreNpmAsync(Feed feed, Feed source, RepositoryFile file, ArtifactFileContent content, CancellationToken cancellationToken)
    {
        NpmArchive archive;
        try
        {
            archive = await NpmArchiveReader.ReadAsync(content.Stream, cancellationToken);
        }
        catch (InvalidNpmPackageException e)
        {
            return Failed(file, e.Message);
        }

        var version = archive.Version.ToString();
        if (await FindNpmAsync(feed, With(file, content), archive.Name, version, cancellationToken) is { } found)
        {
            return found;
        }

        // The registry's manifest has more than the package.json, e.g. the deprecation.
        var listed = (await _npmSource.ListVersionsAsync(source, archive.Name, cancellationToken))
            .FirstOrDefault(v => string.Equals(v.Version, version, StringComparison.OrdinalIgnoreCase));
        var manifest = listed == null ? archive.Manifest : (JsonObject)JsonNode.Parse(listed.ManifestJson);

        var result = await _npm.ImportAsync(feed, archive, manifest, content.Stream, listed?.Published ?? file.CreatedAtUtc, cancellationToken);

        return result == ArtifactAddResult.Success ? Copied(file) : new ImportedFile(file.Path, ImportOutcome.AlreadyThere);
    }

    private async Task<ImportedFile> StoreMavenAsync(Feed feed, RepositoryFile file, ArtifactFileContent content, CancellationToken cancellationToken)
    {
        if (await FindOrNullAsync(feed, With(file, content), cancellationToken) is { } found)
        {
            return found;
        }

        if (!MavenPath.TryParse(file.Path, out var path))
        {
            throw new ArgumentException($"'{file.Path}' is not a Maven path.", nameof(file));
        }

        var result = await _maven.PutAsync(feed, path, content.Stream, long.MaxValue, file.CreatedAtUtc, cancellationToken);

        return result.Status == MavenPutStatus.Success ? Copied(file) : Failed(file, result.Message);
    }

    private async Task<ImportedFile> StorePythonAsync(Feed feed, RepositoryFile file, ArtifactFileContent content, CancellationToken cancellationToken)
    {
        if (await FindOrNullAsync(feed, With(file, content), cancellationToken) is { } found)
        {
            return found;
        }

        var (name, fileName) = GetPythonFileOrNull(file).Value;
        var upload = new PyPIUpload { Name = name, FileName = fileName.FileName, Content = content.Stream, PublishedAtUtc = file.CreatedAtUtc };
        var result = await _pypi.UploadAsync(feed, upload, long.MaxValue, cancellationToken);

        return result.Status == PyPIUploadStatus.Success ? Copied(file) : Failed(file, result.Message);
    }

    private async Task<ImportedFile> FindNuGetAsync(Feed feed, RepositoryFile file, string id, NuGetVersion version, long? size, CancellationToken cancellationToken)
    {
        // A quarantined version is there too; one in the recycle bin makes room for the copy.
        var normalizedVersion = version.ToNormalizedString();
        var stored = await _context.Packages
            .IgnoreQueryFilters()
            .Where(p => p.FeedId == feed.Id && p.Id == id && p.NormalizedVersionString == normalizedVersion && p.DeletedAtUtc == null)
            .Select(p => new { p.Size })
            .FirstOrDefaultAsync(cancellationToken);

        // The database has no checksum of NuGet packages, so only the size can tell them apart.
        return stored == null ? null : Found(file, stored.Size == null || size == null || stored.Size == size);
    }

    private async Task<ImportedFile> FindNpmAsync(Feed feed, RepositoryFile file, string name, string version, CancellationToken cancellationToken)
    {
        var storedName = NpmPackageName.Normalize(name);
        var normalizedVersion = version.ToLowerInvariant();
        var stored = await _context.ArtifactVersions
            .IgnoreQueryFilters()
            .Where(v => v.Artifact.FeedId == feed.Id && v.Artifact.Name == storedName && v.NormalizedVersion == normalizedVersion && v.DeletedAtUtc == null)
            .Select(v => new { v.ContentHash, v.MetadataJson })
            .FirstOrDefaultAsync(cancellationToken);
        if (stored == null)
        {
            return null;
        }

        // Nexus has no SHA-256 of npm packages, but the stored manifest has the SHA-1.
        using var manifest = JsonDocument.Parse(stored.MetadataJson);
        var shasum = manifest.RootElement.TryGetProperty("dist", out var dist) ? dist.GetStringOrNull("shasum") : null;

        return Found(file, file.Matches(shasum, stored.ContentHash));
    }

    private async Task<ImportedFile> FindFileAsync(Feed feed, RepositoryFile file, string name, string version, string fileName, CancellationToken cancellationToken)
    {
        var normalizedVersion = version.ToLowerInvariant();
        var files = await _context.ArtifactVersions
            .IgnoreQueryFilters()
            .Where(v => v.Artifact.FeedId == feed.Id && v.Artifact.Name == name && v.NormalizedVersion == normalizedVersion && v.DeletedAtUtc == null)
            .SelectMany(v => v.Files)
            .Select(f => new { f.FileName, f.Sha1, f.Sha256 })
            .ToListAsync(cancellationToken);
        var stored = files.Find(f => string.Equals(f.FileName, fileName, StringComparison.OrdinalIgnoreCase));

        return stored == null ? null : Found(file, file.Matches(stored.Sha1, stored.Sha256));
    }

    private static bool IsNuGetPackage(RepositoryFile file)
    {
        if (file.FileName.EndsWith(".snupkg", StringComparison.OrdinalIgnoreCase)
            || file.FileName.EndsWith(".symbols.nupkg", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Nexus lists its NuGet packages as {id}/{version}, without a file name.
        return file.PackageName != null || file.FileName.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The package of a tarball: what the server says, or what the registry layout
    /// (<c>{name}/-/{name}-{version}.tgz</c>) says.
    /// </summary>
    private static (string Name, string Version)? GetNpmIdentityOrNull(RepositoryFile file)
    {
        if (file.PackageName != null && file.PackageVersion != null)
        {
            return (file.PackageName, file.PackageVersion);
        }

        var separator = file.Path.IndexOf("/-/", StringComparison.Ordinal);
        if (separator < 0)
        {
            return null;
        }

        var name = file.Path[..separator];

        return NpmPackageName.IsValid(name)
            && NpmPackageName.TryGetVersionFromTarballFileName(name, file.FileName, out var version)
            && NpmVersion.TryParse(version, out _)
            ? (name, version)
            : null;
    }

    /// <summary>
    /// The project of a Python file: what the server says, or the part of the file name before its version.
    /// </summary>
    private static (string Name, PyPIFileName FileName)? GetPythonFileOrNull(RepositoryFile file)
    {
        var name = file.PackageName;
        if (name == null)
        {
            var isWheel = file.FileName.EndsWith(".whl", StringComparison.OrdinalIgnoreCase);
            var dash = isWheel ? file.FileName.IndexOf('-') : file.FileName.LastIndexOf('-');
            if (dash <= 0)
            {
                return null;
            }

            name = file.FileName[..dash];
        }

        return PyPIPackageName.IsValid(name) && PyPIFileName.TryParse(file.FileName, name, out var fileName) ? (name, fileName) : null;
    }

    /// <summary>
    /// The file with the checksums of its content instead of those the server lists.
    /// </summary>
    private static RepositoryFile With(RepositoryFile file, ArtifactFileContent content)
    {
        return new RepositoryFile { Path = file.Path, PackageName = file.PackageName, PackageVersion = file.PackageVersion, Sha1 = content.Sha1, Sha256 = content.Sha256 };
    }

    private static ImportedFile Found(RepositoryFile file, bool isSame)
    {
        return isSame
            ? new ImportedFile(file.Path, ImportOutcome.AlreadyThere)
            : new ImportedFile(file.Path, ImportOutcome.Conflict, "The feed has it with other content, which was kept.");
    }

    private static ImportedFile Copied(RepositoryFile file)
    {
        return new ImportedFile(file.Path, ImportOutcome.Copied);
    }

    private static ImportedFile Failed(RepositoryFile file, string message)
    {
        return new ImportedFile(file.Path, ImportOutcome.Failed, message);
    }
}
