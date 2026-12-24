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
using PaGetto.Core.FeedTypes;
using PaGetto.Core.Extensions;
using PaGetto.Core.Feeds;
using PaGetto.Core.Indexing;
using PaGetto.Core.Diagnostics;

namespace PaGetto.Core.Retention;

/// <summary>
/// Removes what the feeds' retention settings no longer keep: versions stored from a mirror that
/// haven't been downloaded for the feed's <see cref="Feed.MirrorCacheRetentionDays"/> (they are
/// mirrored again when they are next requested), and the versions of packages of feeds that are
/// not NuGet feeds beyond the feed's own version limits (NuGet feeds apply theirs on push).
/// </summary>
public partial class RetentionCleaner
{
    /// <summary>
    /// Who the versions that retention rules remove are deleted by, in the recycle bin.
    /// </summary>
    public const string RetentionActor = "retention";

    private readonly IContext _context;
    private readonly IFeedService _feeds;
    private readonly IFeedSettingsResolver _feedSettings;
    private readonly IArtifactDatabase _artifacts;
    private readonly IArtifactStorageService _storage;
    private readonly IPackageDeletionService _packageDeletion;
    private readonly SystemTime _time;
    private readonly ILogger<RetentionCleaner> _logger;

    public RetentionCleaner(
        IContext context,
        IFeedService feeds,
        IFeedSettingsResolver feedSettings,
        IArtifactDatabase artifacts,
        IArtifactStorageService storage,
        IPackageDeletionService packageDeletion,
        SystemTime time,
        ILogger<RetentionCleaner> logger)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _feeds = feeds ?? throw new ArgumentNullException(nameof(feeds));
        _feedSettings = feedSettings ?? throw new ArgumentNullException(nameof(feedSettings));
        _artifacts = artifacts ?? throw new ArgumentNullException(nameof(artifacts));
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
        _packageDeletion = packageDeletion ?? throw new ArgumentNullException(nameof(packageDeletion));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Cleans every feed.
    /// </summary>
    /// <returns>The number of removed versions.</returns>
    public async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        var removed = 0;
        foreach (var feed in await _feeds.GetAllFeedsAsync(cancellationToken))
        {
            var days = _feedSettings.GetMirrorCacheRetentionDays(feed);
            if (days > 0)
            {
                await StartDownloadClockAsync(feed, cancellationToken);

                var unused = 0;
                foreach (var candidate in await FindUnusedMirroredVersionsAsync(feed, days, cancellationToken))
                {
                    if (await RemoveAsync(feed, candidate, cancellationToken))
                    {
                        LogUnusedMirroredVersionRemoved(feed.Slug, candidate.PackageId, candidate.Version, days);
                        unused++;
                    }
                }

                PaGettoMetrics.RecordPackagesRemoved(unused, unusedMirror: true);
                removed += unused;
            }

            if (feed.Type != FeedType.NuGet)
            {
                var beyondLimits = 0;
                foreach (var candidate in await FindVersionsBeyondLimitsAsync(feed, [], cancellationToken))
                {
                    if (await RemoveAsync(feed, candidate, cancellationToken))
                    {
                        LogVersionBeyondLimitsRemoved(feed.Slug, candidate.PackageId, candidate.Version);
                        beyondLimits++;
                    }
                }

                PaGettoMetrics.RecordPackagesRemoved(beyondLimits, unusedMirror: false);
                removed += beyondLimits;
            }
        }

        return removed;
    }

    /// <summary>
    /// The versions that the next run would remove from a feed with the given settings, found by
    /// the same rules as <see cref="RunAsync"/>. Nothing is changed. The feed doesn't need to be
    /// saved, so the settings of a form can be checked before they are.
    /// </summary>
    public async Task<IReadOnlyList<RetentionCandidate>> PreviewAsync(Feed feed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(feed);

        var candidates = new List<RetentionCandidate>();

        var days = _feedSettings.GetMirrorCacheRetentionDays(feed);
        if (days > 0)
        {
            candidates.AddRange(await FindUnusedMirroredVersionsAsync(feed, days, cancellationToken));
        }

        if (feed.Type != FeedType.NuGet)
        {
            // A run applies the limits after removing the unused mirrored versions.
            candidates.AddRange(await FindVersionsBeyondLimitsAsync(feed, candidates, cancellationToken));
        }

        return candidates;
    }

    /// <summary>
    /// Versions stored before downloads were timed count from their first cleanup.
    /// </summary>
    private async Task StartDownloadClockAsync(Feed feed, CancellationToken cancellationToken)
    {
        var now = _time.UtcNow;
        if (feed.Type == FeedType.NuGet)
        {
            await _context.Packages
                .Where(p => p.FeedId == feed.Id && p.CachedFrom != null && p.LastDownloadedAtUtc == null)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.LastDownloadedAtUtc, now), cancellationToken);
        }
        else
        {
            await _context.ArtifactVersions
                .Where(v => v.Artifact.FeedId == feed.Id && v.CachedFrom != null && v.LastDownloadedAtUtc == null)
                .ExecuteUpdateAsync(s => s.SetProperty(v => v.LastDownloadedAtUtc, now), cancellationToken);
        }
    }

    /// <summary>
    /// The versions stored from a mirror and not downloaded for <paramref name="days"/>. One
    /// without a download time is not among them: its clock starts at the next run.
    /// </summary>
    private async Task<IReadOnlyList<RetentionCandidate>> FindUnusedMirroredVersionsAsync(Feed feed, int days, CancellationToken cancellationToken)
    {
        var cutoff = _time.UtcNow.AddDays(-days);

        if (feed.Type == FeedType.NuGet)
        {
            var packages = await _context.Packages
                .AsNoTracking()
                .Where(p => p.FeedId == feed.Id && p.CachedFrom != null && p.LastDownloadedAtUtc < cutoff)
                .Select(p => new { p.Id, p.NormalizedVersionString, p.Size })
                .ToListAsync(cancellationToken);

            return packages
                .Select(p => new RetentionCandidate(p.Id, p.NormalizedVersionString, RetentionReason.UnusedMirror, p.Size))
                .ToList();
        }

        var versions = await _context.ArtifactVersions
            .AsNoTracking()
            .Where(v => v.Artifact.FeedId == feed.Id && v.CachedFrom != null && v.LastDownloadedAtUtc < cutoff)
            .Select(v => new { v.Artifact.Name, v.Version, v.Size })
            .ToListAsync(cancellationToken);

        return versions
            .Select(v => new RetentionCandidate(v.Name, v.Version, RetentionReason.UnusedMirror, v.Size))
            .ToList();
    }

    /// <summary>
    /// The versions of a feed that is not a NuGet feed beyond its retention limits, leaving out
    /// the <paramref name="removed"/> versions.
    /// </summary>
    private async Task<IReadOnlyList<RetentionCandidate>> FindVersionsBeyondLimitsAsync(
        Feed feed,
        IReadOnlyCollection<RetentionCandidate> removed,
        CancellationToken cancellationToken)
    {
        // OCI manifests are named by digests, which have no version numbers to count, and a
        // generic file has one version. Without the extension of a feed type, the order of its
        // versions isn't known.
        var options = _feedSettings.GetArtifactRetentionOptions(feed);
        if (feed.Type is FeedType.Oci or FeedType.Generic || !FeedTypeRegistry.IsKnown(feed.Type) || !ArtifactRetention.HasLimits(options))
        {
            return [];
        }

        var gone = removed.Select(c => (c.PackageId, c.Version)).ToHashSet();
        var versions = (await _artifacts.FindAllVersionsAsync(feed.Id, cancellationToken))
            .Where(v => !gone.Contains((v.Artifact.Name, v.Version)));

        return versions
            .GroupBy(v => v.Artifact.Name)
            .SelectMany(package => ArtifactRetention.GetVersionsToRemove(feed.Type, package.ToList(), options)
                .Select(v => new RetentionCandidate(package.Key, v.Version, RetentionReason.VersionLimits, v.Size)))
            .ToList();
    }

    private async Task<bool> RemoveAsync(Feed feed, RetentionCandidate candidate, CancellationToken cancellationToken)
    {
        if (feed.Type == FeedType.NuGet)
        {
            var version = NuGetVersion.Parse(candidate.Version);
            return await _packageDeletion.TryHardDeletePackageAsync(feed.Id, feed.Slug, candidate.PackageId, version, cancellationToken);
        }

        // Versions beyond the limits go to the recycle bin when it is on; unused mirrored versions
        // are mirrored again when they are next requested.
        if (candidate.Reason == RetentionReason.VersionLimits)
        {
            return await ArtifactPublisher.DeleteAsync(_artifacts, _storage, _feedSettings, feed, candidate.PackageId, candidate.Version, RetentionActor, cancellationToken);
        }

        return await ArtifactPublisher.RemoveAsync(_artifacts, _storage, feed, candidate.PackageId, candidate.Version, cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Removed {PackageId} {PackageVersion} of feed {Feed}, stored from a mirror and not downloaded for {Days} days")]
    private partial void LogUnusedMirroredVersionRemoved(string feed, string packageId, string packageVersion, int days);

    [LoggerMessage(Level = LogLevel.Information, Message = "Removed {PackageId} {PackageVersion} of feed {Feed}, beyond the feed's retention limits")]
    private partial void LogVersionBeyondLimitsRemoved(string feed, string packageId, string packageVersion);
}
