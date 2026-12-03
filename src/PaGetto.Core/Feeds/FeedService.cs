using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using PaGetto.Core.Artifacts;
using PaGetto.Core.Entities;
using PaGetto.Core.Hex;
using PaGetto.Core.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NuGet.Versioning;

namespace PaGetto.Core.Feeds;

public partial class FeedService : IFeedService
{
    private static readonly Regex _slugRegex = new(
        @"^[a-z0-9](?:[a-z0-9-]{0,126}[a-z0-9])?$",
        RegexOptions.Compiled);

    private readonly IContext _context;
    private readonly IPackageStorageService _packageStorage;
    private readonly IArtifactStorageService _artifactStorage;
    private readonly IStorageService _storage;
    private readonly ILogger<FeedService> _logger;

    public FeedService(
        IContext context,
        IPackageStorageService packageStorage,
        IArtifactStorageService artifactStorage,
        IStorageService storage,
        ILogger<FeedService> logger)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _packageStorage = packageStorage ?? throw new ArgumentNullException(nameof(packageStorage));
        _artifactStorage = artifactStorage ?? throw new ArgumentNullException(nameof(artifactStorage));
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<Feed> GetDefaultFeedAsync(CancellationToken cancellationToken)
    {
        return await _context.Feeds
            .Include(f => f.Mirrors)
            .FirstOrDefaultAsync(f => f.Slug == Feed.DefaultSlug, cancellationToken);
    }

    public async Task<Feed> GetFeedByIdAsync(Guid feedId, CancellationToken cancellationToken)
    {
        return await _context.Feeds
            .Include(f => f.Mirrors)
            .FirstOrDefaultAsync(f => f.Id == feedId, cancellationToken);
    }

    public async Task<Feed> GetFeedBySlugAsync(string slug, CancellationToken cancellationToken)
    {
        return await _context.Feeds
            .Include(f => f.Mirrors)
            .FirstOrDefaultAsync(f => f.Slug == slug, cancellationToken);
    }

    public async Task<List<Feed>> GetAllFeedsAsync(CancellationToken cancellationToken)
    {
        // Sort by the admin-controlled SortOrder, with Name as a stable tiebreak.
        // The admin list, the nav dropdown, and GET /api/v1/feeds all consume this method.
        return await _context.Feeds
            .Include(f => f.Mirrors)
            .OrderBy(f => f.SortOrder)
            .ThenBy(f => f.Name)
            .ToListAsync(cancellationToken);
    }

    public async Task<Feed> CreateFeedAsync(Feed feed, CancellationToken cancellationToken)
    {
        if (!_slugRegex.IsMatch(feed.Slug))
        {
            throw new ArgumentException(
                $"Feed slug '{feed.Slug}' is invalid. Must match ^[a-z0-9](?:[a-z0-9-]{{0,126}}[a-z0-9])?$",
                nameof(feed));
        }

        feed.Id = Guid.NewGuid();
        feed.CreatedAtUtc = DateTime.UtcNow;
        feed.UpdatedAtUtc = DateTime.UtcNow;

        var maxSortOrder = await _context.Feeds.MaxAsync(f => (int?)f.SortOrder, cancellationToken);
        feed.SortOrder = (maxSortOrder ?? -1) + 1;

        _context.Feeds.Add(feed);
        await _context.SaveChangesAsync(cancellationToken);
        return feed;
    }

    public async Task<Feed> UpdateFeedAsync(Feed feed, CancellationToken cancellationToken)
    {
        feed.UpdatedAtUtc = DateTime.UtcNow;
        await _context.SaveChangesAsync(cancellationToken);

        // The groups that serve the feed use its mirrors, and cache their listings under their own
        // UpdatedAtUtc.
        var updatedAtUtc = feed.UpdatedAtUtc;
        await _context.Feeds
            .Where(f => _context.FeedGroupMembers.Any(m => m.GroupFeedId == f.Id && m.MemberFeedId == feed.Id))
            .ExecuteUpdateAsync(s => s.SetProperty(f => f.UpdatedAtUtc, updatedAtUtc), cancellationToken);

        return feed;
    }

    public async Task<List<Feed>> GetGroupMembersAsync(Feed group, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(group);

        if (!group.IsGroup)
            return [];

        var members = await _context.FeedGroupMembers
            .Where(m => m.GroupFeedId == group.Id)
            .Include(m => m.MemberFeed)
            .ThenInclude(f => f.Mirrors)
            .OrderBy(m => m.SortOrder)
            .ToListAsync(cancellationToken);

        return members.Select(m => m.MemberFeed).ToList();
    }

    public async Task SetGroupMembersAsync(Feed group, IReadOnlyList<Guid> memberIds, Guid? pushTargetId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(group);
        ArgumentNullException.ThrowIfNull(memberIds);

        if (!group.IsGroup)
            throw new ArgumentException($"Feed '{group.Slug}' is not a group.");

        var ids = memberIds.Distinct().ToList();
        var feeds = await _context.Feeds
            .Where(f => ids.Contains(f.Id))
            .ToDictionaryAsync(f => f.Id, cancellationToken);

        foreach (var id in ids)
        {
            if (!feeds.TryGetValue(id, out var member))
                throw new ArgumentException("A member feed does not exist.");

            if (member.Id == group.Id || member.IsGroup)
                throw new ArgumentException($"Feed '{member.Slug}' is a group; a group can't contain groups.");

            if (member.Type != group.Type)
                throw new ArgumentException($"Feed '{member.Slug}' is not of the group's type.");
        }

        if (pushTargetId.HasValue && !ids.Contains(pushTargetId.Value))
            throw new ArgumentException("The push target must be a member of the group.");

        var existing = await _context.FeedGroupMembers
            .Where(m => m.GroupFeedId == group.Id)
            .ToListAsync(cancellationToken);
        _context.FeedGroupMembers.RemoveRange(existing);

        for (var i = 0; i < ids.Count; i++)
        {
            _context.FeedGroupMembers.Add(new FeedGroupMember { GroupFeedId = group.Id, MemberFeedId = ids[i], SortOrder = i });
        }

        group.PushTargetFeedId = pushTargetId;
        group.UpdatedAtUtc = DateTime.UtcNow;

        // Changed members change what the group's cached indexes list.
        group.ArtifactRevision++;

        await _context.SaveChangesAsync(cancellationToken);
    }

    public async Task<bool> DeleteFeedAsync(Guid feedId, CancellationToken cancellationToken)
    {
        var feed = await _context.Feeds
            .FirstOrDefaultAsync(f => f.Id == feedId, cancellationToken);

        if (feed == null)
            return false;

        if (feed.Slug == Feed.DefaultSlug)
            throw new InvalidOperationException("The default feed cannot be deleted.");

        // Feed -> Package is configured with DeleteBehavior.Restrict, so the feed row cannot be
        // removed while it still has packages. Remove the packages first, then the feed, in a
        // single SaveChanges so the whole delete is one atomic transaction.
        //
        // Dependencies and TargetFrameworks are eager-loaded and removed explicitly: their DB
        // foreign keys are NoAction (not cascade), and the relationship is optional, so EF would
        // otherwise null their PackageKey and orphan the rows rather than delete them. PackageTypes
        // is a required relationship the database cascades, so it needs no explicit removal.
        // Quarantined versions and versions in the recycle bin too.
        var packages = await _context.Packages
            .IgnoreQueryFilters()
            .Where(p => p.FeedId == feedId)
            .Include(p => p.Dependencies)
            .Include(p => p.TargetFrameworks)
            .AsSingleQuery()
            .ToListAsync(cancellationToken);

        foreach (var package in packages)
        {
            _context.PackageDependencies.RemoveRange(package.Dependencies);
            _context.TargetFrameworks.RemoveRange(package.TargetFrameworks);
        }

        // The packages of other feed types. Their rows are removed with the feed by the database.
        var artifactVersions = await _context.ArtifactVersions
            .IgnoreQueryFilters()
            .Where(v => v.Artifact.FeedId == feedId)
            .Select(v => new { v.Artifact.Name, v.Version, Files = v.Files.Select(f => f.FileName).ToList() })
            .ToListAsync(cancellationToken);

        // The feed leaves the groups that serve it. A group's own members are removed with it by the
        // database.
        var memberships = await _context.FeedGroupMembers
            .Where(m => m.MemberFeedId == feedId)
            .ToListAsync(cancellationToken);
        _context.FeedGroupMembers.RemoveRange(memberships);

        var pushingGroups = await _context.Feeds
            .Where(f => f.PushTargetFeedId == feedId)
            .ToListAsync(cancellationToken);
        foreach (var group in pushingGroups)
        {
            group.PushTargetFeedId = null;
        }

        _context.Packages.RemoveRange(packages);
        _context.Feeds.Remove(feed);
        await _context.SaveChangesAsync(cancellationToken);

        // Best-effort cleanup of each package's stored content (nupkg/nuspec/readme/icon). The DB
        // rows are already gone, so a storage failure here must not fail the overall delete.
        foreach (var package in packages)
        {
            try
            {
                await _packageStorage.DeleteAsync(feed.Slug, package.Id, package.Version, cancellationToken);
            }
            catch (Exception ex)
            {
                LogPackageContentDeleteFailed(ex, package.Id, package.Version, feed.Slug);
            }
        }

        foreach (var version in artifactVersions)
        {
            try
            {
                await _artifactStorage.DeleteAsync(feed.Slug, version.Name, version.Version, cancellationToken);

                foreach (var fileName in version.Files)
                {
                    await _artifactStorage.DeleteFileAsync(feed.Slug, version.Name, version.Version, fileName, cancellationToken);
                }
            }
            catch (Exception ex)
            {
                LogArtifactContentDeleteFailed(ex, version.Name, version.Version, feed.Slug);
            }
        }

        // A Hex feed's signing key goes with it, so a feed created later with the same slug signs
        // with a key of its own, which clients of the deleted feed don't trust.
        if (feed.Type == FeedType.Hex)
        {
            try
            {
                await _storage.DeleteAsync(HexRegistry.GetKeyPath(feed.Slug), cancellationToken);
            }
            catch (Exception ex)
            {
                LogHexKeyDeleteFailed(ex, feed.Slug);
            }
        }

        return true;
    }

    public async Task ReorderFeedsAsync(IReadOnlyList<Guid> orderedFeedIds, CancellationToken cancellationToken)
    {
        var feeds = await _context.Feeds.ToListAsync(cancellationToken);
        var feedsById = feeds.ToDictionary(f => f.Id);

        var next = 0;

        // Remove == false when the id is a duplicate or unknown, so both are skipped.
        foreach (var feedId in orderedFeedIds)
        {
            if (feedsById.Remove(feedId, out var feed))
                feed.SortOrder = next++;
        }

        // Append any feeds not named in the request, keeping their relative order.
        foreach (var feed in feedsById.Values.OrderBy(f => f.SortOrder).ThenBy(f => f.Name))
        {
            feed.SortOrder = next++;
        }

        await _context.SaveChangesAsync(cancellationToken);
    }

    public async Task EnsureDefaultFeedExistsAsync(CancellationToken cancellationToken)
    {
        var exists = await _context.Feeds
            .AnyAsync(f => f.Slug == Feed.DefaultSlug, cancellationToken);

        if (exists)
            return;

        _context.Feeds.Add(new Feed
        {
            Id = Feed.DefaultId,
            Slug = Feed.DefaultSlug,
            Name = "Default",
            SortOrder = 0,
            CreatedAtUtc = DateTime.UtcNow,
            UpdatedAtUtc = DateTime.UtcNow,
        });

        await _context.SaveChangesAsync(cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to delete stored content for package {PackageId} {PackageVersion} while deleting feed {FeedSlug}")]
    private partial void LogPackageContentDeleteFailed(Exception exception, string packageId, NuGetVersion packageVersion, string feedSlug);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to delete stored content for package {PackageName} {PackageVersion} while deleting feed {FeedSlug}")]
    private partial void LogArtifactContentDeleteFailed(Exception exception, string packageName, string packageVersion, string feedSlug);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to delete the registry key of Hex feed {FeedSlug} while deleting it")]
    private partial void LogHexKeyDeleteFailed(Exception exception, string feedSlug);
}
