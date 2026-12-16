using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PaGetto.Core.Entities;
using PaGetto.Core.Extensions;
using PaGetto.Core.Feeds;
using PaGetto.Core.Quarantine;
using Microsoft.EntityFrameworkCore;
using NuGet.Versioning;

namespace PaGetto.Core;

public class PackageDatabase : IPackageDatabase
{
    private readonly IContext _context;
    private readonly SystemTime _time;
    private readonly QuarantinePolicy _quarantine;
    private readonly FeedGroupRouter _groups;

    public PackageDatabase(IContext context, SystemTime time)
        : this(context, time, quarantine: null)
    {
    }

    /// <param name="context">The database.</param>
    /// <param name="time">The clock.</param>
    /// <param name="quarantine">The feeds' quarantine policies, applied to added versions; null for none.</param>
    public PackageDatabase(IContext context, SystemTime time, QuarantinePolicy quarantine)
        : this(context, time, quarantine, groups: null)
    {
    }

    /// <param name="context">The database.</param>
    /// <param name="time">The clock.</param>
    /// <param name="quarantine">The feeds' quarantine policies, applied to added versions; null for none.</param>
    /// <param name="groups">Serves the group feed the current request reads from its members; null for none.</param>
    public PackageDatabase(IContext context, SystemTime time, QuarantinePolicy quarantine, FeedGroupRouter groups)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _quarantine = quarantine;
        _groups = groups;
    }

    public async Task<PackageAddResult> AddAsync(Package package, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(package);

        package.ChangedAtUtc = _time.UtcNow;

        if (_groups?.GetMembersOrNull(package.FeedId) is { } members)
        {
            // A version fetched through a group's mirrors is stored in the group's mirror member.
            var target = await _groups.FindPackageTargetAsync(members, package.Id, package.Version, cancellationToken);
            if (target != null)
            {
                package.FeedId = target.Id;
            }
        }

        var version = package.Version?.ToNormalizedString() ?? package.NormalizedVersionString;
        var quarantine = _quarantine == null ? null : await _quarantine.CheckNewVersionAsync(package.FeedId, package.Id, version, cancellationToken);
        if (quarantine != null)
        {
            package.QuarantinedAtUtc = _time.UtcNow;
            package.QuarantineReason = quarantine.Reason;
        }

        try
        {
            _context.Packages.Add(package);

            await _context.SaveChangesAsync(cancellationToken);

            if (quarantine != null)
            {
                await _quarantine.RecordQuarantinedAsync(quarantine, package.Id, version, cancellationToken);
            }

            return PackageAddResult.Success;
        }
        catch (DbUpdateException e)
            when (_context.IsUniqueConstraintViolationException(e))
        {
            return PackageAddResult.PackageAlreadyExists;
        }
    }

    public async Task<bool> ExistsAsync(Guid feedId, string id, CancellationToken cancellationToken)
    {
        var ids = GetReadIds(feedId);

        return await _context
            .Packages
            .Where(p => ids.Contains(p.FeedId) && p.Id == id)
            .AnyAsync(cancellationToken);
    }

    public async Task<bool> ExistsAsync(Guid feedId, string id, NuGetVersion version, CancellationToken cancellationToken)
    {
        var ids = GetReadIds(feedId);

        return await _context
            .Packages
            .Where(p => ids.Contains(p.FeedId) && p.Id == id)
            .Where(p => p.NormalizedVersionString == version.ToNormalizedString())
            .AnyAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Package>> FindAsync(Guid feedId, string id, bool includeUnlisted, CancellationToken cancellationToken)
    {
        if (_groups?.GetMembersOrNull(feedId) is { } members)
        {
            // Of a version that several members have, the first member's, listed or not.
            var ids = FeedGroupRouter.GetIds(members);
            var ranks = FeedGroupRouter.GetRanks(members);
            var all = await _context.Packages
                .Include(p => p.Dependencies)
                .Include(p => p.PackageTypes)
                .Include(p => p.TargetFrameworks)
                .Where(p => ids.Contains(p.FeedId) && p.Id == id)
                .AsSingleQuery()
                .ToListAsync(cancellationToken);

            return all
                .GroupBy(p => p.NormalizedVersionString, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.MinBy(p => ranks[p.FeedId]))
                .Where(p => includeUnlisted || p.Listed)
                .ToList()
                .AsReadOnly();
        }

        var query = _context.Packages
            .Include(p => p.Dependencies)
            .Include(p => p.PackageTypes)
            .Include(p => p.TargetFrameworks)
            .Where(p => p.FeedId == feedId && p.Id == id);

        if (!includeUnlisted)
        {
            query = query.Where(p => p.Listed);
        }

        return (await query.AsSingleQuery().ToListAsync(cancellationToken)).AsReadOnly();
    }

    public async Task<Package> FindOrNullAsync(
        Guid feedId,
        string id,
        NuGetVersion version,
        bool includeUnlisted,
        CancellationToken cancellationToken)
    {
        if (_groups?.GetMembersOrNull(feedId) is { } members)
        {
            var owner = await _groups.FindPackageOwnerAsync(members, id, version, cancellationToken);
            if (owner == null)
            {
                return null;
            }

            feedId = owner.Id;
        }

        var query = _context.Packages
            .Include(p => p.Dependencies)
            .Include(p => p.TargetFrameworks)
            .Where(p => p.FeedId == feedId && p.Id == id)
            .Where(p => p.NormalizedVersionString == version.ToNormalizedString());

        if (!includeUnlisted)
        {
            query = query.Where(p => p.Listed);
        }

        return await query.AsSingleQuery().FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<bool> UnlistPackageAsync(Guid feedId, string id, NuGetVersion version, CancellationToken cancellationToken)
    {
        return await TryUpdatePackageAsync(feedId, id, version, p => p.Listed = false, cancellationToken);
    }

    public async Task<bool> RelistPackageAsync(Guid feedId, string id, NuGetVersion version, CancellationToken cancellationToken)
    {
        return await TryUpdatePackageAsync(feedId, id, version, p => p.Listed = true, cancellationToken);
    }

    public async Task AddDownloadAsync(Guid feedId, string id, NuGetVersion version, CancellationToken cancellationToken)
    {
        feedId = await GetTargetAsync(feedId, id, version, cancellationToken);

        // A single UPDATE statement, so concurrent downloads don't overwrite each other's increments.
        var now = _time.UtcNow;
        await _context.Packages
            .Where(p => p.FeedId == feedId && p.Id == id)
            .Where(p => p.NormalizedVersionString == version.ToNormalizedString())
            .ExecuteUpdateAsync(
                s => s.SetProperty(p => p.Downloads, p => p.Downloads + 1).SetProperty(p => p.LastDownloadedAtUtc, now),
                cancellationToken);
    }

    public async Task<bool> HardDeletePackageAsync(Guid feedId, string id, NuGetVersion version, CancellationToken cancellationToken)
    {
        feedId = await GetTargetAsync(feedId, id, version, cancellationToken);

        // A quarantined version can be deleted too.
        var package = await _context.Packages
            .IgnoreQueryFilters()
            .Where(p => p.FeedId == feedId && p.Id == id)
            .Where(p => p.NormalizedVersionString == version.ToNormalizedString())
            .Include(p => p.Dependencies)
            .Include(p => p.TargetFrameworks)
            .AsSingleQuery()
            .FirstOrDefaultAsync(cancellationToken);

        if (package == null)
        {
            return false;
        }

        _context.Packages.Remove(package);
        await _context.SaveChangesAsync(cancellationToken);

        return true;
    }

    public async Task<bool> MoveToRecycleBinAsync(Guid feedId, string id, NuGetVersion version, string deletedBy, CancellationToken cancellationToken)
    {
        feedId = await GetTargetAsync(feedId, id, version, cancellationToken);

        // A quarantined version can be deleted too, and stays quarantined when it is restored.
        var now = _time.UtcNow;
        var moved = await _context.Packages
            .IgnoreQueryFilters()
            .Where(p => p.FeedId == feedId && p.Id == id)
            .Where(p => p.NormalizedVersionString == version.ToNormalizedString())
            .Where(p => p.DeletedAtUtc == null)
            .ExecuteUpdateAsync(
                s => s.SetProperty(p => p.DeletedAtUtc, now).SetProperty(p => p.DeletedBy, deletedBy),
                cancellationToken);

        return moved > 0;
    }

    public async Task<bool> PurgeDeletedAsync(Guid feedId, string id, NuGetVersion version, CancellationToken cancellationToken)
    {
        feedId = await GetTargetAsync(feedId, id, version, cancellationToken);

        var package = await _context.Packages
            .IgnoreQueryFilters()
            .Where(p => p.FeedId == feedId && p.Id == id)
            .Where(p => p.NormalizedVersionString == version.ToNormalizedString())
            .Where(p => p.DeletedAtUtc != null)
            .Include(p => p.Dependencies)
            .Include(p => p.TargetFrameworks)
            .AsSingleQuery()
            .FirstOrDefaultAsync(cancellationToken);

        if (package == null)
        {
            return false;
        }

        _context.Packages.Remove(package);
        await _context.SaveChangesAsync(cancellationToken);

        return true;
    }

    private async Task<bool> TryUpdatePackageAsync(
        Guid feedId,
        string id,
        NuGetVersion version,
        Action<Package> action,
        CancellationToken cancellationToken)
    {
        feedId = await GetTargetAsync(feedId, id, version, cancellationToken);

        var package = await _context.Packages
            .Where(p => p.FeedId == feedId && p.Id == id)
            .Where(p => p.NormalizedVersionString == version.ToNormalizedString())
            .FirstOrDefaultAsync(cancellationToken);

        if (package != null)
        {
            action(package);
            package.ChangedAtUtc = _time.UtcNow;
            await _context.SaveChangesAsync(cancellationToken);

            return true;
        }

        return false;
    }

    /// <summary>
    /// The feeds a read of <paramref name="feedId"/> covers: the members when it is the group the
    /// current request reads, else the feed itself.
    /// </summary>
    private List<Guid> GetReadIds(Guid feedId)
    {
        return _groups?.GetMembersOrNull(feedId) is { } members ? FeedGroupRouter.GetIds(members) : [feedId];
    }

    /// <summary>
    /// The feed a change to a version goes to: for the group the current request reads, the
    /// member that has the version or else the group's mirror member; any other feed itself.
    /// </summary>
    private async Task<Guid> GetTargetAsync(Guid feedId, string id, NuGetVersion version, CancellationToken cancellationToken)
    {
        if (_groups?.GetMembersOrNull(feedId) is not { } members)
        {
            return feedId;
        }

        var target = await _groups.FindPackageTargetAsync(members, id, version, cancellationToken);
        return target?.Id ?? feedId;
    }
}
