using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PaGetto.Core.Entities;
using PaGetto.Core.FeedTypes;
using PaGetto.Core.Storage;
using Microsoft.EntityFrameworkCore;

namespace PaGetto.Core.Backup;

/// <summary>
/// Compares the package versions in the database with the content below <c>packages/</c> in the
/// storage: versions whose content is missing, and content of no version. Quarantined versions
/// and versions in the recycle bin count, since they keep their content. Symbols are not checked,
/// since the database doesn't list them. Scoped.
/// </summary>
public class StorageConsistencyChecker
{
    private const string PackagesFolder = "packages";
    private const string ArchiveFileName = "archive";
    private const string FilesFolder = "files/";

    // The ecosystems that store a version as files below files/ rather than as an archive. A
    // version of these needs every file the database lists, and some content in any case.
    private static readonly HashSet<FeedType> _fileFeedTypes =
    [
        FeedType.Maven,
        FeedType.Ivy,
        FeedType.PyPI,
        FeedType.RubyGems,
        FeedType.VsCode,
        FeedType.Generic,
        FeedType.Conan,
        FeedType.Terraform,
        FeedType.Conda,
    ];

    private readonly IContext _context;
    private readonly IStorageService _storage;

    public StorageConsistencyChecker(IContext context, IStorageService storage)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(storage);

        _context = context;
        _storage = storage;
    }

    internal static bool StoresFiles(FeedType type)
    {
        return _fileFeedTypes.Contains(type) || FeedTypeRegistry.FindOrNull(type)?.StoresFiles == true;
    }

    public async Task<StorageConsistencyReport> CheckAsync(CancellationToken cancellationToken)
    {
        var stored = new HashSet<string>(StringComparer.Ordinal);
        await foreach (var path in _storage.ListAsync(PackagesFolder, cancellationToken))
        {
            stored.Add(path);
        }

        // Every folder that holds content, to find versions with some content.
        var storedFolders = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in stored)
        {
            foreach (var folder in GetFolders(path))
            {
                storedFolders.Add(folder);
            }
        }

        var feeds = await _context.Feeds
            .AsNoTracking()
            .ToDictionaryAsync(f => f.Id, cancellationToken);

        var versionFolders = new HashSet<string>(StringComparer.Ordinal);
        var missing = new List<string>();

        var packages = await _context.Packages
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Select(p => new { p.FeedId, p.Id, p.NormalizedVersionString })
            .ToListAsync(cancellationToken);

        foreach (var package in packages)
        {
            if (!feeds.TryGetValue(package.FeedId, out var feed))
            {
                continue;
            }

            var id = package.Id.ToLowerInvariant();
            var version = package.NormalizedVersionString.ToLowerInvariant();
            var folder = $"{PackagesFolder}/{feed.Slug}/{id}/{version}/";
            versionFolders.Add(folder);

            // Before feeds, the default feed's content was stored without the feed's folder.
            string legacyFolder = null;
            if (feed.Slug == Feed.DefaultSlug)
            {
                legacyFolder = $"{PackagesFolder}/{id}/{version}/";
                versionFolders.Add(legacyFolder);
            }

            foreach (var file in new[] { $"{id}.{version}.nupkg", $"{id}.nuspec" })
            {
                if (!stored.Contains(folder + file) && (legacyFolder == null || !stored.Contains(legacyFolder + file)))
                {
                    missing.Add($"{folder}{file} ({feed.Slug}: {package.Id} {version})");
                }
            }
        }

        var versions = await _context.ArtifactVersions
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Select(v => new
            {
                v.Artifact.FeedId,
                v.Artifact.Name,
                v.Version,
                Files = v.Files.Select(f => f.FileName).ToList(),
            })
            .ToListAsync(cancellationToken);

        foreach (var version in versions)
        {
            if (!feeds.TryGetValue(version.FeedId, out var feed))
            {
                continue;
            }

            // The same folder as ArtifactStorageService: the colon of a Maven name or an OCI digest is a folder.
            var name = version.Name.ToLowerInvariant().Replace(':', '/');
            var folder = $"{PackagesFolder}/{feed.Slug}/{name}/{version.Version.ToLowerInvariant().Replace(':', '/')}/";
            versionFolders.Add(folder);

            var label = $"({feed.Slug}: {version.Name} {version.Version})";
            if (StoresFiles(feed.Type))
            {
                foreach (var file in version.Files)
                {
                    if (!stored.Contains(folder + FilesFolder + file))
                    {
                        missing.Add($"{folder}{FilesFolder}{file} {label}");
                    }
                }

                if (version.Files.Count == 0 && !storedFolders.Contains(folder))
                {
                    missing.Add($"{folder} {label}");
                }
            }
            else if (!stored.Contains(folder + ArchiveFileName))
            {
                missing.Add($"{folder}{ArchiveFileName} {label}");
            }
        }

        var orphaned = stored
            .Where(path => !GetFolders(path).Any(versionFolders.Contains))
            .Order(StringComparer.Ordinal)
            .ToList();

        missing.Sort(StringComparer.Ordinal);

        return new StorageConsistencyReport
        {
            MissingContent = missing,
            OrphanedContent = orphaned,
        };
    }

    /// <summary>
    /// The folders a path is in, each with a trailing slash.
    /// </summary>
    private static IEnumerable<string> GetFolders(string path)
    {
        for (var index = path.IndexOf('/'); index >= 0; index = path.IndexOf('/', index + 1))
        {
            yield return path[..(index + 1)];
        }
    }
}
