using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using NuGet.Versioning;
using PaGetto.Core.Artifacts;
using PaGetto.Core.Entities;
using PaGetto.Core.Extensions;
using PaGetto.Core.Feeds;
using PaGetto.Core.Indexing;

namespace PaGetto.Core.Replication;

/// <summary>
/// The changes replication makes to a feed of this server besides storing versions, for every feed
/// type: for a feed that follows another, and for a server that sends its changes here. Scoped.
/// </summary>
public class LocalFeedEditor
{
    private readonly IContext _context;
    private readonly IArtifactDatabase _artifacts;
    private readonly IArtifactStorageService _artifactStorage;
    private readonly IPackageDeletionService _packageDeletion;
    private readonly IFeedSettingsResolver _feedSettings;
    private readonly SystemTime _time;

    public LocalFeedEditor(
        IContext context,
        IArtifactDatabase artifacts,
        IArtifactStorageService artifactStorage,
        IPackageDeletionService packageDeletion,
        IFeedSettingsResolver feedSettings,
        SystemTime time)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _artifacts = artifacts ?? throw new ArgumentNullException(nameof(artifacts));
        _artifactStorage = artifactStorage ?? throw new ArgumentNullException(nameof(artifactStorage));
        _packageDeletion = packageDeletion ?? throw new ArgumentNullException(nameof(packageDeletion));
        _feedSettings = feedSettings ?? throw new ArgumentNullException(nameof(feedSettings));
        _time = time ?? throw new ArgumentNullException(nameof(time));
    }

    /// <returns>False if the feed doesn't have the version.</returns>
    public async Task<bool> SetListedAsync(Feed feed, string name, string version, bool listed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(feed);

        if (feed.Type != FeedType.NuGet)
        {
            return await _artifacts.SetListedAsync(feed.Id, name, version, listed, cancellationToken);
        }

        if (!NuGetVersion.TryParse(version, out var parsed))
        {
            return false;
        }

        // A quarantined version too, so it has the right listing once it is released.
        var normalizedVersion = parsed.ToNormalizedString();
        var now = _time.UtcNow;
        return await _context.Packages
            .IgnoreQueryFilters()
            .Where(p => p.FeedId == feed.Id && p.Id == name && p.NormalizedVersionString == normalizedVersion && p.DeletedAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.Listed, listed).SetProperty(p => p.ChangedAtUtc, now), cancellationToken) > 0;
    }

    /// <summary>
    /// Deletes a version with its content, or moves it to the recycle bin when that is on.
    /// </summary>
    /// <returns>False if the feed doesn't have the version.</returns>
    public async Task<bool> DeleteAsync(Feed feed, string name, string version, string deletedBy, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(feed);

        if (feed.Type != FeedType.NuGet)
        {
            return await ArtifactPublisher.DeleteAsync(_artifacts, _artifactStorage, _feedSettings, feed, name, version, deletedBy, cancellationToken);
        }

        return NuGetVersion.TryParse(version, out var parsed)
            && await _packageDeletion.TryRemovePackageAsync(feed.Id, feed.Slug, name, parsed, deletedBy, cancellationToken);
    }

    /// <returns>False if the feed doesn't have the version.</returns>
    public async Task<bool> SetTagAsync(Feed feed, string name, string tag, string version, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(feed);

        return await _artifacts.SetTagAsync(feed.Id, name, tag, version, cancellationToken);
    }

    /// <returns>False if the package doesn't have the tag.</returns>
    public async Task<bool> RemoveTagAsync(Feed feed, string name, string tag, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(feed);

        return await _artifacts.RemoveTagAsync(feed.Id, name, tag, cancellationToken);
    }
}
