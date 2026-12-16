using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NuGet.Versioning;
using PaGetto.Core.Artifacts;
using PaGetto.Core.Entities;
using PaGetto.Core.Extensions;
using PaGetto.Core.Feeds;
using PaGetto.Core.Storage;

namespace PaGetto.Core.RecycleBin;

/// <summary>
/// Lists the versions in the recycle bin of every feed, restores or purges them for an
/// administrator, and purges them once they have been there for
/// <see cref="Configuration.PaGettoOptions.RecycleBinRetentionDays"/>. Versions get there through
/// <see cref="Indexing.IPackageDeletionService.TryRemovePackageAsync"/> and
/// <see cref="ArtifactPublisher.DeleteAsync"/>. Scoped.
/// </summary>
public partial class RecycleBinService
{
    private readonly IContext _context;
    private readonly IArtifactDatabase _artifacts;
    private readonly IArtifactStorageService _artifactStorage;
    private readonly IPackageDatabase _packages;
    private readonly IPackageStorageService _packageStorage;
    private readonly IFeedSettingsResolver _feedSettings;
    private readonly SystemTime _time;
    private readonly ILogger<RecycleBinService> _logger;

    public RecycleBinService(
        IContext context,
        IArtifactDatabase artifacts,
        IArtifactStorageService artifactStorage,
        IPackageDatabase packages,
        IPackageStorageService packageStorage,
        IFeedSettingsResolver feedSettings,
        SystemTime time,
        ILogger<RecycleBinService> logger)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _artifacts = artifacts ?? throw new ArgumentNullException(nameof(artifacts));
        _artifactStorage = artifactStorage ?? throw new ArgumentNullException(nameof(artifactStorage));
        _packages = packages ?? throw new ArgumentNullException(nameof(packages));
        _packageStorage = packageStorage ?? throw new ArgumentNullException(nameof(packageStorage));
        _feedSettings = feedSettings ?? throw new ArgumentNullException(nameof(feedSettings));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// The versions in the recycle bin of every feed, the most recently deleted first.
    /// </summary>
    public async Task<IReadOnlyList<DeletedVersion>> ListAsync(CancellationToken cancellationToken)
    {
        var feeds = await _context.Feeds.AsNoTracking().ToDictionaryAsync(f => f.Id, cancellationToken);
        var retention = TimeSpan.FromDays(_feedSettings.GetRecycleBinRetentionDays());

        var packages = await _context.Packages
            .AsNoTracking()
            .IgnoreQueryFilters()
            .Where(p => p.DeletedAtUtc != null)
            .Select(p => new { p.Key, p.FeedId, p.Id, p.NormalizedVersionString, p.DeletedBy, p.DeletedAtUtc })
            .ToListAsync(cancellationToken);

        var versions = await _context.ArtifactVersions
            .AsNoTracking()
            .IgnoreQueryFilters()
            .Where(v => v.DeletedAtUtc != null)
            .Select(v => new { v.Key, v.Artifact.FeedId, v.Artifact.Name, v.Version, v.DeletedBy, v.DeletedAtUtc })
            .ToListAsync(cancellationToken);

        var result = new List<DeletedVersion>();
        foreach (var p in packages.Where(p => feeds.ContainsKey(p.FeedId)))
        {
            var version = NuGetVersion.TryParse(p.NormalizedVersionString, out var parsed) ? parsed.ToNormalizedString() : p.NormalizedVersionString;
            result.Add(new DeletedVersion(true, p.Key, feeds[p.FeedId], p.Id, version, p.DeletedBy, p.DeletedAtUtc.Value, p.DeletedAtUtc.Value + retention));
        }

        foreach (var v in versions.Where(v => feeds.ContainsKey(v.FeedId)))
        {
            result.Add(new DeletedVersion(false, v.Key, feeds[v.FeedId], v.Name, v.Version, v.DeletedBy, v.DeletedAtUtc.Value, v.DeletedAtUtc.Value + retention));
        }

        return result
            .OrderByDescending(d => d.DeletedAtUtc)
            .ThenBy(d => d.Feed.Slug, StringComparer.Ordinal)
            .ThenBy(d => d.Name, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// Brings a version back from the recycle bin with its content and metadata.
    /// </summary>
    /// <param name="isNuGet">Whether <paramref name="key"/> is a NuGet package's key, otherwise an artifact version's.</param>
    /// <param name="key">The version's key.</param>
    /// <param name="cancellationToken">A token to cancel the task.</param>
    /// <returns>The restored version, or null when no such version is in the recycle bin.</returns>
    public async Task<DeletedVersion> RestoreAsync(bool isNuGet, int key, CancellationToken cancellationToken)
    {
        var entry = await FindAsync(isNuGet, key, cancellationToken);
        if (entry == null)
        {
            return null;
        }

        bool restored;
        if (isNuGet)
        {
            var now = _time.UtcNow;
            restored = await _context.Packages
                .IgnoreQueryFilters()
                .Where(p => p.Key == key && p.DeletedAtUtc != null)
                .ExecuteUpdateAsync(
                    s => s.SetProperty(p => p.DeletedAtUtc, (DateTime?)null).SetProperty(p => p.DeletedBy, (string)null).SetProperty(p => p.ChangedAtUtc, now),
                    cancellationToken) > 0;
        }
        else
        {
            restored = await _artifacts.RestoreDeletedVersionAsync(entry.Feed.Id, entry.Name, entry.Version, cancellationToken);
        }

        if (!restored)
        {
            return null;
        }

        LogRestored(entry.Feed.Slug, entry.Name, entry.Version);
        return entry;
    }

    /// <summary>
    /// Removes a version in the recycle bin with its content.
    /// </summary>
    /// <returns>The purged version, or null when no such version is in the recycle bin.</returns>
    public async Task<DeletedVersion> PurgeAsync(bool isNuGet, int key, CancellationToken cancellationToken)
    {
        var entry = await FindAsync(isNuGet, key, cancellationToken);
        if (entry == null || !await PurgeAsync(entry, cancellationToken))
        {
            return null;
        }

        return entry;
    }

    /// <summary>
    /// Purges the versions that have been in the recycle bin for the configured number of days,
    /// or every version in it when the recycle bin is off.
    /// </summary>
    /// <returns>The number of purged versions.</returns>
    public async Task<int> PurgeExpiredAsync(CancellationToken cancellationToken)
    {
        var now = _time.UtcNow;

        var purged = 0;
        foreach (var entry in await ListAsync(cancellationToken))
        {
            if (entry.PurgeAfterUtc <= now && await PurgeAsync(entry, cancellationToken))
            {
                purged++;
            }
        }

        return purged;
    }

    private async Task<bool> PurgeAsync(DeletedVersion entry, CancellationToken cancellationToken)
    {
        bool purged;
        if (entry.IsNuGet)
        {
            var version = NuGetVersion.Parse(entry.Version);
            purged = await _packages.PurgeDeletedAsync(entry.Feed.Id, entry.Name, version, cancellationToken);
            if (purged)
            {
                await _packageStorage.DeleteAsync(entry.Feed.Slug, entry.Name, version, cancellationToken);
            }
        }
        else
        {
            purged = await ArtifactPublisher.PurgeDeletedAsync(_artifacts, _artifactStorage, entry.Feed, entry.Name, entry.Version, cancellationToken);
        }

        if (purged)
        {
            LogPurged(entry.Feed.Slug, entry.Name, entry.Version);
        }

        return purged;
    }

    private async Task<DeletedVersion> FindAsync(bool isNuGet, int key, CancellationToken cancellationToken)
    {
        var all = await ListAsync(cancellationToken);

        return all.FirstOrDefault(d => d.IsNuGet == isNuGet && d.Key == key);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Restored {PackageId} {PackageVersion} of feed {Feed} from the recycle bin")]
    private partial void LogRestored(string feed, string packageId, string packageVersion);

    [LoggerMessage(Level = LogLevel.Information, Message = "Purged {PackageId} {PackageVersion} of feed {Feed} from the recycle bin")]
    private partial void LogPurged(string feed, string packageId, string packageVersion);
}
