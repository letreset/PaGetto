using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using PaGetto.Core.Artifacts;
using PaGetto.Core.Entities;
using PaGetto.Core.Extensions;
using PaGetto.Core.Feeds;
using PaGetto.Core.MaliciousPackages;
using PaGetto.Core.Maven;
using PaGetto.Core.Upstream;

namespace PaGetto.Core.Conan;

public partial class ConanRepositoryService : IConanRepositoryService
{
    // The length of the description column.
    private const int MaxDescriptionLength = 4000;

    // A recipe or conaninfo.txt larger than this is not read for the web UI or a package search.
    private const long MaxTextFileBytes = 1024 * 1024;

    private readonly IArtifactDatabase _artifacts;
    private readonly IArtifactStorageService _storage;
    private readonly ConanUpstreamClient _upstream;
    private readonly PackageMirrorLock _mirrorLock;
    private readonly IFeedSettingsResolver _feedSettings;
    private readonly SystemTime _time;
    private readonly MaliciousPackageGuard _malicious;
    private readonly ILogger<ConanRepositoryService> _logger;

    public ConanRepositoryService(
        IArtifactDatabase artifacts,
        IArtifactStorageService storage,
        ConanUpstreamClient upstream,
        PackageMirrorLock mirrorLock,
        IFeedSettingsResolver feedSettings,
        SystemTime time,
        MaliciousPackageGuard malicious,
        ILogger<ConanRepositoryService> logger)
    {
        _artifacts = artifacts ?? throw new ArgumentNullException(nameof(artifacts));
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
        _upstream = upstream ?? throw new ArgumentNullException(nameof(upstream));
        _mirrorLock = mirrorLock ?? throw new ArgumentNullException(nameof(mirrorLock));
        _feedSettings = feedSettings ?? throw new ArgumentNullException(nameof(feedSettings));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _malicious = malicious ?? throw new ArgumentNullException(nameof(malicious));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<IReadOnlyList<string>> SearchAsync(Feed feed, string query, bool ignoreCase, CancellationToken cancellationToken)
    {
        // As on ConanCenter, a pattern without a slash is a name (conan search zlib), and one with a
        // slash a whole reference (zlib/1.3*).
        var pattern = string.IsNullOrEmpty(query) ? null : GlobToRegex(query, ignoreCase);
        var isName = query?.Contains('/', StringComparison.Ordinal) == false;
        bool Matches(ConanReference reference) => pattern == null
            || (isName ? pattern.IsMatch(reference.Name)
                : pattern.IsMatch(reference.ToString()) || pattern.IsMatch(reference.ToSearchResult()));

        var references = new List<ConanReference>();
        foreach (var version in await _artifacts.FindAllVersionsAsync(feed.Id, cancellationToken))
        {
            if (version.Listed && ConanManifest.Parse(version.MetadataJson).Reference is { } reference && Matches(reference))
            {
                references.Add(reference);
            }
        }

        foreach (var result in await _upstream.SearchAsync(feed, query, ignoreCase, cancellationToken))
        {
            if (ConanReference.TryParse(result, out var reference) && Matches(reference))
            {
                references.Add(reference);
            }
        }

        // The feed's own spelling of a reference comes first, and wins.
        return references
            .DistinctBy(r => (r.PackageName, r.Version.ToLowerInvariant()))
            .OrderBy(r => r.PackageName, StringComparer.Ordinal)
            .ThenBy(r => r.Version, ConanVersion.StringComparer)
            .Select(r => r.ToSearchResult())
            .ToList();
    }

    public async Task<IReadOnlyList<ConanRevision>> ListRecipeRevisionsAsync(Feed feed, ConanReference reference, CancellationToken cancellationToken)
    {
        var (version, files) = await FindAsync(feed, reference, cancellationToken);
        var local = files
            .Where(f => !f.Stored.IsPackageFile && f.Stored.IsManifest)
            .Select(f => new ConanRevision(f.Stored.RecipeRevision, f.File.CreatedAtUtc));

        // A version uploaded to the feed hides the same version of a mirror.
        if (version != null && version.CachedFrom == null)
        {
            return Merge(local, []);
        }

        return Merge(local, await _upstream.ListRecipeRevisionsAsync(feed, reference, cancellationToken));
    }

    public async Task<IReadOnlyList<ConanRevision>> ListPackageRevisionsAsync(
        Feed feed,
        ConanReference reference,
        string recipeRevision,
        string packageId,
        CancellationToken cancellationToken)
    {
        var (version, files) = await FindAsync(feed, reference, cancellationToken);
        var local = files
            .Where(f => f.Stored.IsPackageFile && f.Stored.IsManifest && f.Stored.RecipeRevision == recipeRevision && f.Stored.PackageId == packageId)
            .Select(f => new ConanRevision(f.Stored.PackageRevision, f.File.CreatedAtUtc));

        if (version != null && version.CachedFrom == null)
        {
            return Merge(local, []);
        }

        return Merge(local, await _upstream.ListPackageRevisionsAsync(feed, reference, recipeRevision, packageId, cancellationToken));
    }

    public async Task<IReadOnlyList<string>> ListFilesAsync(
        Feed feed,
        ConanReference reference,
        string recipeRevision,
        string packageId,
        string packageRevision,
        CancellationToken cancellationToken)
    {
        var prefix = packageId == null
            ? ConanStoredFile.GetRecipeRevisionPrefix(recipeRevision)
            : ConanStoredFile.GetPackageRevisionPrefix(recipeRevision, packageId, packageRevision);

        var (version, files) = await FindAsync(feed, reference, cancellationToken);
        await _malicious.EnsureAllowedAsync(feed, reference.PackageName, reference.Version, version, cancellationToken);

        if (!IsComplete(files, prefix) && (version == null || version.CachedFrom != null)
            && await MirrorRevisionAsync(feed, reference, recipeRevision, packageId, packageRevision, cancellationToken))
        {
            (_, files) = await FindAsync(feed, reference, cancellationToken);
        }

        if (!IsComplete(files, prefix))
        {
            return null;
        }

        return files
            .Where(f => f.File.FileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Select(f => f.Stored.Path)
            .ToList();
    }

    public async Task<MavenContent> GetFileAsync(
        Feed feed,
        ConanReference reference,
        ConanStoredFile file,
        bool countDownload,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);

        var (version, files) = await FindAsync(feed, reference, cancellationToken);
        await _malicious.EnsureAllowedAsync(feed, reference.PackageName, reference.Version, version, cancellationToken);

        var stored = FindFile(files, file.FileName);
        if (stored == null && (version == null || version.CachedFrom != null)
            && await MirrorRevisionAsync(feed, reference, file.RecipeRevision, file.PackageId, file.PackageRevision, cancellationToken))
        {
            (version, files) = await FindAsync(feed, reference, cancellationToken);
            stored = FindFile(files, file.FileName);
        }

        if (stored == null || version == null)
        {
            return null;
        }

        var stream = await _storage.GetFileStreamAsync(feed.Slug, reference.PackageName, version.Version, stored.FileName, cancellationToken);
        if (stream == null)
        {
            LogStoredFileMissing(stored.FileName, reference.PackageName, version.Version, feed.Slug);
            return null;
        }

        if (countDownload && file.CountsAsDownload)
        {
            await _artifacts.AddDownloadAsync(feed.Id, reference.PackageName, version.Version, cancellationToken);
        }

        return new MavenContent { Stream = stream, ContentType = GetContentType(file.Path), File = stored };
    }

    public async Task<JsonObject> SearchPackagesAsync(Feed feed, ConanReference reference, string recipeRevision, CancellationToken cancellationToken)
    {
        var revisions = await ListRecipeRevisionsAsync(feed, reference, cancellationToken);
        recipeRevision ??= revisions.FirstOrDefault()?.Revision;
        if (recipeRevision == null || revisions.All(r => r.Revision != recipeRevision))
        {
            return null;
        }

        var (version, files) = await FindAsync(feed, reference, cancellationToken);
        var result = new JsonObject();

        // The latest revision of each binary of the recipe revision that the feed has.
        var latest = files
            .Where(f => f.Stored.IsPackageFile && f.Stored.IsManifest && f.Stored.RecipeRevision == recipeRevision)
            .GroupBy(f => f.Stored.PackageId)
            .Select(g => g.OrderByDescending(f => f.File.CreatedAtUtc).First().Stored);

        foreach (var package in latest)
        {
            var info = ConanStoredFile.ForPackage(recipeRevision, package.PackageId, package.PackageRevision, ConanStoredFile.InfoFile);
            if (FindFile(files, info.FileName) is not { } infoFile || infoFile.Size > MaxTextFileBytes)
            {
                continue;
            }

            await using var stream = await _storage.GetFileStreamAsync(feed.Slug, reference.PackageName, version.Version, infoFile.FileName, cancellationToken);
            if (stream != null)
            {
                using var reader = new StreamReader(stream, Encoding.UTF8);
                result[package.PackageId] = ConanPackageInfo.ToSearchEntry(await reader.ReadToEndAsync(cancellationToken));
            }
        }

        if (version == null || version.CachedFrom != null)
        {
            foreach (var (packageId, json) in await _upstream.SearchPackagesAsync(feed, reference, recipeRevision, cancellationToken))
            {
                if (!result.ContainsKey(packageId))
                {
                    result[packageId] = JsonNode.Parse(json);
                }
            }
        }

        return result;
    }

    public async Task<MavenPutResult> PutFileAsync(
        Feed feed,
        ConanReference reference,
        ConanStoredFile file,
        Stream content,
        long maxBytes,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentNullException.ThrowIfNull(file);

        ArtifactFileContent upload;
        try
        {
            upload = await ArtifactFileContent.ReadAsync(content, maxBytes, cancellationToken);
        }
        catch (ArtifactFileTooLargeException e)
        {
            return new MavenPutResult { Status = MavenPutStatus.TooLarge, Message = e.Message };
        }

        using (upload)
        {
            var name = reference.PackageName;
            var (version, files) = await FindAsync(feed, reference, cancellationToken);
            var existing = FindFile(files, file.FileName);
            if (existing != null)
            {
                // Clients retry uploads, and the same content again changes nothing.
                if (string.Equals(existing.Sha256, upload.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    return MavenPutResult.Success;
                }

                // A revision is named by the hash of its manifest, so a complete one only changes
                // when its files are compressed again (conan upload --force).
                var revisionPrefix = file.IsPackageFile
                    ? ConanStoredFile.GetPackageRevisionPrefix(file.RecipeRevision, file.PackageId, file.PackageRevision)
                    : ConanStoredFile.GetRecipeRevisionPrefix(file.RecipeRevision);
                if (IsComplete(files, revisionPrefix) && !_feedSettings.CanOverwrite(feed, ConanVersion.IsPrerelease(reference.Version)))
                {
                    return new MavenPutResult
                    {
                        Status = MavenPutStatus.Conflict,
                        Message = $"{file.Path} already exists in {reference}#{file.RecipeRevision}"
                            + (file.IsPackageFile ? $":{file.PackageId}#{file.PackageRevision}" : string.Empty)
                            + ", and the feed does not allow overwriting it.",
                    };
                }
            }

            var now = _time.UtcNow;
            if (version == null)
            {
                await EnsureVersionAsync(feed, reference, cachedFrom: null, published: now, cancellationToken);
                version = await _artifacts.FindVersionOrNullAsync(feed.Id, name, reference.Version, cancellationToken);
                if (version == null)
                {
                    return new MavenPutResult { Status = MavenPutStatus.Conflict, Message = "The recipe version was deleted while the file was uploaded." };
                }
            }

            await _storage.SaveFileAsync(feed.Slug, name, version.Version, file.FileName, upload.Stream, cancellationToken);
            if (!await _artifacts.AddOrReplaceFileAsync(feed.Id, name, version.Version, upload.ToArtifactFile(file.FileName, now), cancellationToken))
            {
                return new MavenPutResult { Status = MavenPutStatus.Conflict, Message = "The recipe version was deleted while the file was uploaded." };
            }

            if (!file.IsPackageFile && file.Path == ConanStoredFile.RecipeFile)
            {
                upload.Stream.Position = 0;
                await UpdateManifestAsync(feed, name, version, upload, cancellationToken);
            }

            LogPublished(file.FileName, name, version.Version, feed.Slug);

            return new MavenPutResult { Status = MavenPutStatus.Success, StoredFile = true };
        }
    }

    public async Task<bool> DeleteRecipeAsync(Feed feed, ConanReference reference, string deletedBy, CancellationToken cancellationToken)
    {
        var version = await _artifacts.FindVersionOrNullAsync(feed.Id, reference.PackageName, reference.Version, cancellationToken);
        if (version == null)
        {
            return false;
        }

        return await ArtifactPublisher.DeleteAsync(_artifacts, _storage, _feedSettings, feed, reference.PackageName, version.Version, deletedBy, cancellationToken);
    }

    public async Task<bool> DeleteFilesAsync(Feed feed, ConanReference reference, string prefix, string deletedBy, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(prefix);

        var (version, files) = await FindAsync(feed, reference, cancellationToken);
        var matching = files
            .Where(f => f.File.FileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Select(f => f.File.FileName)
            .ToList();

        if (version == null || matching.Count == 0)
        {
            return false;
        }

        if (matching.Count == files.Count)
        {
            return await ArtifactPublisher.DeleteAsync(_artifacts, _storage, _feedSettings, feed, reference.PackageName, version.Version, deletedBy, cancellationToken);
        }

        await _artifacts.RemoveFilesAsync(feed.Id, reference.PackageName, version.Version, matching, cancellationToken);
        foreach (var fileName in matching)
        {
            await _storage.DeleteFileAsync(feed.Slug, reference.PackageName, version.Version, fileName, cancellationToken);
        }

        return true;
    }

    /// <summary>
    /// Stores a recipe or package revision from the feed's mirrors in the feed: all its files, the
    /// manifest last, which completes it. The manifest is dated with the mirror's revision time.
    /// </summary>
    /// <returns>Whether the revision was stored.</returns>
    private async Task<bool> MirrorRevisionAsync(
        Feed feed,
        ConanReference reference,
        string recipeRevision,
        string packageId,
        string packageRevision,
        CancellationToken cancellationToken)
    {
        if (_feedSettings.GetMirrorOptions(feed).Count == 0)
        {
            return false;
        }

        var isPackage = packageId != null;
        var prefix = isPackage
            ? ConanStoredFile.GetPackageRevisionPrefix(recipeRevision, packageId, packageRevision)
            : ConanStoredFile.GetRecipeRevisionPrefix(recipeRevision);
        var name = reference.PackageName;

        using var mirrorLock = await _mirrorLock.AcquireAsync(feed.Id, name, $"{reference.Version}/{prefix}", cancellationToken);

        // A concurrent request may have stored the revision while we waited for the lock.
        var (version, files) = await FindAsync(feed, reference, cancellationToken);
        if (IsComplete(files, prefix))
        {
            return true;
        }

        var revisionPath = $"{reference.ToPath()}/revisions/{recipeRevision}"
            + (isPackage ? $"/packages/{packageId}/revisions/{packageRevision}" : string.Empty);

        try
        {
            var listing = await _upstream.ListFilesOrNullAsync(feed, revisionPath, cancellationToken);
            if (listing == null || !listing.Paths.Contains(ConanStoredFile.ManifestFile) || !listing.Paths.All(ConanReference.IsValidFilePath))
            {
                return false;
            }

            var revisions = isPackage
                ? await _upstream.ListPackageRevisionsAsync(feed, reference, recipeRevision, packageId, cancellationToken)
                : await _upstream.ListRecipeRevisionsAsync(feed, reference, cancellationToken);
            var now = _time.UtcNow;
            var revisionTime = revisions.FirstOrDefault(r => r.Revision == (isPackage ? packageRevision : recipeRevision))?.TimeUtc ?? now;

            if (version == null)
            {
                await EnsureVersionAsync(feed, reference, listing.Mirror.PackageSource.AbsoluteUri, revisionTime, cancellationToken);
                version = await _artifacts.FindVersionOrNullAsync(feed.Id, name, reference.Version, cancellationToken);
                if (version == null)
                {
                    return false;
                }
            }

            var maxBytes = _feedSettings.GetMaxPackageSizeBytes(feed);
            foreach (var path in listing.Paths.OrderBy(p => p == ConanStoredFile.ManifestFile))
            {
                var file = isPackage
                    ? ConanStoredFile.ForPackage(recipeRevision, packageId, packageRevision, path)
                    : ConanStoredFile.ForRecipe(recipeRevision, path);

                using var content = await _upstream.DownloadFileOrNullAsync(feed, listing.Mirror, $"{revisionPath}/files/{path}", maxBytes, cancellationToken);
                if (content == null)
                {
                    return false;
                }

                await _storage.SaveFileAsync(feed.Slug, name, version.Version, file.FileName, content.Stream, cancellationToken);
                var createdAt = file.IsManifest ? revisionTime : now;
                if (!await _artifacts.AddOrReplaceFileAsync(feed.Id, name, version.Version, content.ToArtifactFile(file.FileName, createdAt), cancellationToken))
                {
                    return false;
                }

                if (!isPackage && path == ConanStoredFile.RecipeFile)
                {
                    content.Stream.Position = 0;
                    await UpdateManifestAsync(feed, name, version, content, cancellationToken);
                }
            }

            LogMirrored(reference, prefix, listing.Mirror.PackageSource);

            return true;
        }
        catch (Exception e) when (e is HttpRequestException or ArtifactFileTooLargeException
            || (e is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            LogMirrorFailed(e, reference, prefix);

            return false;
        }
    }

    /// <summary>
    /// Creates the recipe version a file belongs to. AlreadyExists means a concurrent upload of
    /// another file created it.
    /// </summary>
    private async Task EnsureVersionAsync(Feed feed, ConanReference reference, string cachedFrom, DateTime published, CancellationToken cancellationToken)
    {
        await _artifacts.AddVersionAsync(
            feed.Id,
            reference.PackageName,
            new ArtifactVersion
            {
                Version = reference.Version,
                IsPrerelease = ConanVersion.IsPrerelease(reference.Version),
                Listed = true,
                MetadataJson = ConanManifest.Create(reference).ToJsonString(),
                CachedFrom = cachedFrom,
                Published = published,
            },
            cancellationToken);
    }

    /// <summary>
    /// Updates the version's manifest from a <c>conanfile.py</c> that was just stored.
    /// </summary>
    private async Task UpdateManifestAsync(Feed feed, string name, ArtifactVersion version, ArtifactFileContent recipe, CancellationToken cancellationToken)
    {
        if (recipe.Size > MaxTextFileBytes)
        {
            return;
        }

        using var reader = new StreamReader(recipe.Stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        var manifest = ConanManifest.Parse(version.MetadataJson).WithRecipe(await reader.ReadToEndAsync(cancellationToken));
        var description = manifest.Description is { Length: > MaxDescriptionLength } d ? d[..MaxDescriptionLength] : manifest.Description;

        await _artifacts.UpdateManifestAsync(feed.Id, name, version.Version, description, manifest.ToJsonString(), cancellationToken);
    }

    private async Task<(ArtifactVersion Version, IReadOnlyList<(ArtifactFile File, ConanStoredFile Stored)> Files)> FindAsync(
        Feed feed,
        ConanReference reference,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(feed);
        ArgumentNullException.ThrowIfNull(reference);

        var version = await _artifacts.FindVersionOrNullAsync(feed.Id, reference.PackageName, reference.Version, cancellationToken);
        if (version == null)
        {
            return (null, []);
        }

        var files = await _artifacts.FindFilesAsync(feed.Id, reference.PackageName, version.Version, cancellationToken);

        return (version, files
            .Select(f => ConanStoredFile.TryParse(f.FileName, out var stored) ? (File: f, Stored: stored) : default)
            .Where(f => f.File != null)
            .ToList());
    }

    private static ArtifactFile FindFile(IReadOnlyList<(ArtifactFile File, ConanStoredFile Stored)> files, string fileName)
    {
        return files.FirstOrDefault(f => string.Equals(f.File.FileName, fileName, StringComparison.OrdinalIgnoreCase)).File;
    }

    private static bool IsComplete(IReadOnlyList<(ArtifactFile File, ConanStoredFile Stored)> files, string revisionPrefix)
    {
        return FindFile(files, revisionPrefix + ConanStoredFile.ManifestFile) != null;
    }

    /// <summary>
    /// The feed's revisions and the mirror's, newest first; the feed's own copy of a revision wins.
    /// </summary>
    private static List<ConanRevision> Merge(IEnumerable<ConanRevision> local, IEnumerable<ConanRevision> upstream)
    {
        return local
            .Concat(upstream)
            .DistinctBy(r => r.Revision)
            .OrderByDescending(r => r.TimeUtc)
            .ToList();
    }

    /// <summary>
    /// A search pattern as a regular expression: <c>*</c> matches anything and <c>?</c> one character,
    /// as in the <c>fnmatch</c> patterns of Conan's own server.
    /// </summary>
    private static Regex GlobToRegex(string query, bool ignoreCase)
    {
        var pattern = "^" + Regex.Escape(query).Replace(@"\*", ".*", StringComparison.Ordinal).Replace(@"\?", ".", StringComparison.Ordinal) + "$";
        var options = RegexOptions.CultureInvariant | (ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None);

        return new Regex(pattern, options, TimeSpan.FromSeconds(1));
    }

    private static string GetContentType(string path)
    {
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".tgz" => "application/gzip",
            ".txt" or ".py" => "text/plain",
            _ => "application/octet-stream",
        };
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Published Conan file {FileName} of {PackageName} {PackageVersion} to feed {FeedSlug}")]
    private partial void LogPublished(string fileName, string packageName, string packageVersion, string feedSlug);

    [LoggerMessage(Level = LogLevel.Information, Message = "Mirrored the Conan revision {Revision} of {Reference} from {PackageSource}")]
    private partial void LogMirrored(ConanReference reference, string revision, Uri packageSource);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to mirror the Conan revision {Revision} of {Reference}")]
    private partial void LogMirrorFailed(Exception exception, ConanReference reference, string revision);

    [LoggerMessage(Level = LogLevel.Error, Message = "The stored Conan file {FileName} of {PackageName} {PackageVersion} in feed {FeedSlug} is missing from storage")]
    private partial void LogStoredFileMissing(string fileName, string packageName, string packageVersion, string feedSlug);
}
