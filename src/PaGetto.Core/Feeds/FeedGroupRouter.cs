using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using NuGet.Versioning;
using PaGetto.Core.Entities;

namespace PaGetto.Core.Feeds;

/// <summary>
/// Finds the member feed behind a package of the group feed the current request reads, for the
/// databases and storages, which serve a group's packages from its members.
/// </summary>
/// <remarks>
/// A group reads its members in order: a version that several members have is the first one's.
/// A change addressed to the group, which only storing a version fetched from a mirror makes,
/// goes to the member that has the version, or else to <see cref="IFeedContext.GroupMirrorMember"/>.
/// </remarks>
public class FeedGroupRouter
{
    private readonly IContext _context;
    private readonly IFeedContext _feedContext;

    public FeedGroupRouter(IContext context, IFeedContext feedContext)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _feedContext = feedContext ?? throw new ArgumentNullException(nameof(feedContext));
    }

    /// <summary>
    /// The members to read when <paramref name="feedId"/> is the group feed the current request
    /// reads, in order; null for any other feed.
    /// </summary>
    public IReadOnlyList<Feed> GetMembersOrNull(Guid feedId)
    {
        var feed = _feedContext.CurrentFeed;
        return feed is { IsGroup: true } && feed.Id == feedId ? _feedContext.GroupMembers : null;
    }

    /// <summary>
    /// The members to read when <paramref name="feedSlug"/> is the group feed the current request
    /// reads, in order; null for any other feed.
    /// </summary>
    public IReadOnlyList<Feed> GetMembersOrNull(string feedSlug)
    {
        var feed = _feedContext.CurrentFeed;
        return feed is { IsGroup: true } && feed.Slug == feedSlug ? _feedContext.GroupMembers : null;
    }

    /// <summary>
    /// The first member that serves a version of a package that is not a NuGet package, or null.
    /// </summary>
    public async Task<Feed> FindArtifactOwnerAsync(IReadOnlyList<Feed> members, string name, string version, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(members);

        var ids = GetIds(members);
        var normalizedVersion = version.ToLowerInvariant();
        var owners = await _context.ArtifactVersions
            .Where(v => ids.Contains(v.Artifact.FeedId) && v.Artifact.Name == name && v.NormalizedVersion == normalizedVersion)
            .Select(v => v.Artifact.FeedId)
            .ToListAsync(cancellationToken);

        return First(members, owners);
    }

    /// <summary>
    /// The member a change to a version of a package that is not a NuGet package goes to: the first
    /// member that has the version, quarantined or not, or else the group's mirror member. Null when
    /// there is neither.
    /// </summary>
    public async Task<Feed> FindArtifactTargetAsync(IReadOnlyList<Feed> members, string name, string version, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(members);

        var ids = GetIds(members);
        var normalizedVersion = version.ToLowerInvariant();
        var owners = await _context.ArtifactVersions
            .IgnoreQueryFilters()
            .Where(v => ids.Contains(v.Artifact.FeedId) && v.Artifact.Name == name && v.NormalizedVersion == normalizedVersion)
            .Select(v => v.Artifact.FeedId)
            .ToListAsync(cancellationToken);

        return First(members, owners) ?? _feedContext.GroupMirrorMember;
    }

    /// <summary>
    /// The first member that serves a version of a NuGet package, or null.
    /// </summary>
    public async Task<Feed> FindPackageOwnerAsync(IReadOnlyList<Feed> members, string id, NuGetVersion version, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(members);
        ArgumentNullException.ThrowIfNull(version);

        var ids = GetIds(members);
        var normalizedVersion = version.ToNormalizedString();
        var owners = await _context.Packages
            .Where(p => ids.Contains(p.FeedId) && p.Id == id && p.NormalizedVersionString == normalizedVersion)
            .Select(p => p.FeedId)
            .ToListAsync(cancellationToken);

        return First(members, owners);
    }

    /// <summary>
    /// The member a change to a version of a NuGet package goes to: the first member that has the
    /// version, quarantined or not, or else the group's mirror member. Null when there is neither.
    /// </summary>
    public async Task<Feed> FindPackageTargetAsync(IReadOnlyList<Feed> members, string id, NuGetVersion version, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(members);
        ArgumentNullException.ThrowIfNull(version);

        var ids = GetIds(members);
        var normalizedVersion = version.ToNormalizedString();
        var owners = await _context.Packages
            .IgnoreQueryFilters()
            .Where(p => ids.Contains(p.FeedId) && p.Id == id && p.NormalizedVersionString == normalizedVersion)
            .Select(p => p.FeedId)
            .ToListAsync(cancellationToken);

        return First(members, owners) ?? _feedContext.GroupMirrorMember;
    }

    /// <summary>
    /// The ids of the members, for queries.
    /// </summary>
    public static List<Guid> GetIds(IReadOnlyList<Feed> members)
    {
        ArgumentNullException.ThrowIfNull(members);

        return members.Select(m => m.Id).ToList();
    }

    /// <summary>
    /// The position of each member, by feed id: lower comes first.
    /// </summary>
    public static Dictionary<Guid, int> GetRanks(IReadOnlyList<Feed> members)
    {
        ArgumentNullException.ThrowIfNull(members);

        return members.Select((m, i) => (m.Id, i)).ToDictionary(x => x.Id, x => x.i);
    }

    private static Feed First(IReadOnlyList<Feed> members, List<Guid> feedIds)
    {
        return members.FirstOrDefault(m => feedIds.Contains(m.Id));
    }
}
