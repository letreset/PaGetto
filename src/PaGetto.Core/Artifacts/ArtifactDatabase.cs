using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using PaGetto.Core.Entities;
using PaGetto.Core.Extensions;
using PaGetto.Core.Feeds;
using PaGetto.Core.Quarantine;

namespace PaGetto.Core.Artifacts;

/// <remarks>
/// Reads don't track what they return: listing and download counts are changed with single UPDATE
/// statements, which tracked entities would not see. A group feed's packages are those of its
/// members (see <see cref="FeedGroupRouter"/>).
/// </remarks>
public class ArtifactDatabase : IArtifactDatabase
{
    private readonly IContext _context;
    private readonly SystemTime _time;
    private readonly QuarantinePolicy _quarantine;
    private readonly FeedGroupRouter _groups;

    public ArtifactDatabase(IContext context, SystemTime time)
        : this(context, time, quarantine: null)
    {
    }

    /// <param name="context">The database.</param>
    /// <param name="time">The clock.</param>
    /// <param name="quarantine">The feeds' quarantine policies, applied to added versions; null for none.</param>
    public ArtifactDatabase(IContext context, SystemTime time, QuarantinePolicy quarantine)
        : this(context, time, quarantine, groups: null)
    {
    }

    /// <param name="context">The database.</param>
    /// <param name="time">The clock.</param>
    /// <param name="quarantine">The feeds' quarantine policies, applied to added versions; null for none.</param>
    /// <param name="groups">Serves the group feed the current request reads from its members; null for none.</param>
    public ArtifactDatabase(IContext context, SystemTime time, QuarantinePolicy quarantine, FeedGroupRouter groups)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _quarantine = quarantine;
        _groups = groups;
    }

    public async Task<IReadOnlyList<ArtifactVersion>> FindVersionsAsync(Guid feedId, string name, CancellationToken cancellationToken)
    {
        if (_groups?.GetMembersOrNull(feedId) is { } members)
        {
            var ids = FeedGroupRouter.GetIds(members);
            var versions = await _context.ArtifactVersions
                .AsNoTracking()
                .Include(v => v.Artifact)
                .Where(v => ids.Contains(v.Artifact.FeedId) && v.Artifact.Name == name)
                .ToListAsync(cancellationToken);

            return FirstOfEachVersion(versions, FeedGroupRouter.GetRanks(members));
        }

        return await _context.ArtifactVersions
            .AsNoTracking()
            .Include(v => v.Artifact)
            .Where(v => v.Artifact.FeedId == feedId && v.Artifact.Name == name)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ArtifactVersion>> FindAllVersionsAsync(Guid feedId, CancellationToken cancellationToken)
    {
        if (_groups?.GetMembersOrNull(feedId) is { } members)
        {
            var ids = FeedGroupRouter.GetIds(members);
            var versions = await _context.ArtifactVersions
                .AsNoTracking()
                .Include(v => v.Artifact)
                .Where(v => ids.Contains(v.Artifact.FeedId))
                .ToListAsync(cancellationToken);

            return FirstOfEachVersion(versions, FeedGroupRouter.GetRanks(members));
        }

        return await _context.ArtifactVersions
            .AsNoTracking()
            .Include(v => v.Artifact)
            .Where(v => v.Artifact.FeedId == feedId)
            .ToListAsync(cancellationToken);
    }

    public async Task<ArtifactVersion> FindVersionOrNullAsync(Guid feedId, string name, string version, CancellationToken cancellationToken)
    {
        if (_groups?.GetMembersOrNull(feedId) is { } members)
        {
            var owner = await _groups.FindArtifactOwnerAsync(members, name, version, cancellationToken);
            if (owner == null)
            {
                return null;
            }

            feedId = owner.Id;
        }

        return await Versions(feedId, name, version)
            .Where(v => v.QuarantinedAtUtc == null)
            .AsNoTracking()
            .Include(v => v.Artifact)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<ArtifactAddResult> AddVersionAsync(Guid feedId, string name, ArtifactVersion version, CancellationToken cancellationToken)
    {
        feedId = await GetTargetAsync(feedId, name, version.Version, cancellationToken);
        version.NormalizedVersion = Normalize(version.Version);
        version.ChangedAtUtc = _time.UtcNow;

        // A version in the recycle bin doesn't count as existing: it makes room for the new one.
        // ArtifactPublisher removes its content first; the ecosystems that store a version's
        // files themselves replace them.
        await PurgeDeletedVersionAsync(feedId, name, version.Version, cancellationToken);

        var quarantine = _quarantine == null ? null : await _quarantine.CheckNewVersionAsync(feedId, name, version.Version, cancellationToken);
        if (quarantine != null)
        {
            version.QuarantinedAtUtc = _time.UtcNow;
            version.QuarantineReason = quarantine.Reason;
        }

        // The second attempt is for two first versions of one package added at the same time: the
        // loser fails on the package's unique index, and then finds the package the winner created.
        for (var attempt = 0; ; attempt++)
        {
            var artifact = await _context.Artifacts
                .FirstOrDefaultAsync(a => a.FeedId == feedId && a.Name == name, cancellationToken);

            var isNewArtifact = artifact == null;
            if (isNewArtifact)
            {
                artifact = new Artifact { FeedId = feedId, Name = name, CreatedAtUtc = _time.UtcNow };
                _context.Artifacts.Add(artifact);
            }

            version.Artifact = artifact;
            _context.ArtifactVersions.Add(version);

            try
            {
                await _context.SaveChangesAsync(cancellationToken);
                await RaiseRevisionAsync(feedId);

                if (quarantine != null)
                {
                    await _quarantine.RecordQuarantinedAsync(quarantine, name, version.Version, cancellationToken);
                }

                return ArtifactAddResult.Success;
            }
            catch (DbUpdateException e) when (_context.IsUniqueConstraintViolationException(e))
            {
                // Forget the failed rows, so the context can be used again.
                _context.ArtifactVersions.Entry(version).State = EntityState.Detached;
                if (isNewArtifact)
                {
                    _context.Artifacts.Entry(artifact).State = EntityState.Detached;
                }

                if (!isNewArtifact || attempt > 0)
                {
                    return ArtifactAddResult.AlreadyExists;
                }
            }
        }
    }

    public async Task<bool> SetListedAsync(Guid feedId, string name, string version, bool listed, CancellationToken cancellationToken)
    {
        feedId = await GetTargetAsync(feedId, name, version, cancellationToken);

        var now = _time.UtcNow;
        var updated = await Versions(feedId, name, version)
            .ExecuteUpdateAsync(s => s.SetProperty(v => v.Listed, listed).SetProperty(v => v.ChangedAtUtc, now), cancellationToken);

        return await RaiseRevisionIfAsync(feedId, updated > 0);
    }

    public async Task<bool> UpdateVersionAsync(Guid feedId, string name, string version, bool listed, string metadataJson, CancellationToken cancellationToken)
    {
        feedId = await GetTargetAsync(feedId, name, version, cancellationToken);

        var now = _time.UtcNow;
        var updated = await Versions(feedId, name, version)
            .ExecuteUpdateAsync(
                s => s.SetProperty(v => v.Listed, listed).SetProperty(v => v.MetadataJson, metadataJson).SetProperty(v => v.ChangedAtUtc, now),
                cancellationToken);

        return await RaiseRevisionIfAsync(feedId, updated > 0);
    }

    public async Task<bool> UpdateManifestAsync(Guid feedId, string name, string version, string description, string metadataJson, CancellationToken cancellationToken)
    {
        feedId = await GetTargetAsync(feedId, name, version, cancellationToken);

        var now = _time.UtcNow;
        var updated = await Versions(feedId, name, version)
            .ExecuteUpdateAsync(
                s => s.SetProperty(v => v.Description, description).SetProperty(v => v.MetadataJson, metadataJson).SetProperty(v => v.ChangedAtUtc, now),
                cancellationToken);

        return await RaiseRevisionIfAsync(feedId, updated > 0);
    }

    public async Task<IReadOnlyList<ArtifactFile>> FindFilesAsync(Guid feedId, string name, string version, CancellationToken cancellationToken)
    {
        if (_groups?.GetMembersOrNull(feedId) is { } members)
        {
            var owner = await _groups.FindArtifactOwnerAsync(members, name, version, cancellationToken);
            if (owner == null)
            {
                return [];
            }

            feedId = owner.Id;
        }

        var normalizedVersion = Normalize(version);

        return await _context.ArtifactFiles
            .AsNoTracking()
            .Where(f => f.ArtifactVersion.Artifact.FeedId == feedId && f.ArtifactVersion.Artifact.Name == name)
            .Where(f => f.ArtifactVersion.NormalizedVersion == normalizedVersion)
            .OrderBy(f => f.FileName)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ArtifactFile>> FindFilesAsync(Guid feedId, string name, CancellationToken cancellationToken)
    {
        if (_groups?.GetMembersOrNull(feedId) is { } members)
        {
            // The files of the versions the group serves, each from the member it serves it from.
            var served = (await FindVersionsAsync(feedId, name, cancellationToken)).Select(v => v.Key).ToHashSet();
            var ids = FeedGroupRouter.GetIds(members);
            var files = await _context.ArtifactFiles
                .AsNoTracking()
                .Include(f => f.ArtifactVersion)
                .Where(f => ids.Contains(f.ArtifactVersion.Artifact.FeedId) && f.ArtifactVersion.Artifact.Name == name)
                .OrderBy(f => f.FileName)
                .ToListAsync(cancellationToken);

            return files.Where(f => served.Contains(f.ArtifactVersionKey)).ToList();
        }

        return await _context.ArtifactFiles
            .AsNoTracking()
            .Include(f => f.ArtifactVersion)
            .Where(f => f.ArtifactVersion.Artifact.FeedId == feedId && f.ArtifactVersion.Artifact.Name == name)
            .OrderBy(f => f.FileName)
            .ToListAsync(cancellationToken);
    }

    public async Task<bool> AddOrReplaceFileAsync(Guid feedId, string name, string version, ArtifactFile file, CancellationToken cancellationToken)
    {
        feedId = await GetTargetAsync(feedId, name, version, cancellationToken);

        // The second attempt is for the same file added by two requests at the same time: the
        // loser fails on the file's unique index, and then replaces the file the winner added.
        for (var attempt = 0; ; attempt++)
        {
            var target = await Versions(feedId, name, version)
                .Include(v => v.Files)
                .FirstOrDefaultAsync(cancellationToken);

            if (target == null)
            {
                return false;
            }

            var existing = target.Files.FirstOrDefault(f => string.Equals(f.FileName, file.FileName, StringComparison.OrdinalIgnoreCase));
            if (existing == null)
            {
                existing = new ArtifactFile { ArtifactVersionKey = target.Key };
                target.Files.Add(existing);
            }

            existing.FileName = file.FileName;
            existing.Size = file.Size;
            existing.Sha1 = file.Sha1;
            existing.Md5 = file.Md5;
            existing.Sha256 = file.Sha256;
            existing.Sha512 = file.Sha512;
            existing.CreatedAtUtc = file.CreatedAtUtc;

            try
            {
                await _context.SaveChangesAsync(cancellationToken);
                break;
            }
            catch (DbUpdateException e) when (attempt == 0 && _context.IsUniqueConstraintViolationException(e))
            {
                _context.ArtifactFiles.Entry(existing).State = EntityState.Detached;
                _context.ArtifactVersions.Entry(target).State = EntityState.Detached;
            }
        }

        // A single UPDATE statement, so files added at the same time are all counted.
        var now = _time.UtcNow;
        await Versions(feedId, name, version)
            .ExecuteUpdateAsync(s => s.SetProperty(v => v.Size, v => v.Files.Sum(f => f.Size)).SetProperty(v => v.ChangedAtUtc, now), cancellationToken);
        await RaiseRevisionAsync(feedId);

        return true;
    }

    public async Task<int> RemoveFilesAsync(Guid feedId, string name, string version, IReadOnlyCollection<string> fileNames, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(fileNames);

        feedId = await GetTargetAsync(feedId, name, version, cancellationToken);

        var target = await Versions(feedId, name, version)
            .Include(v => v.Files)
            .FirstOrDefaultAsync(cancellationToken);

        var removed = target?.Files
            .Where(f => fileNames.Contains(f.FileName, StringComparer.OrdinalIgnoreCase))
            .ToList() ?? [];

        if (removed.Count == 0)
        {
            return 0;
        }

        _context.ArtifactFiles.RemoveRange(removed);
        await _context.SaveChangesAsync(cancellationToken);

        var now = _time.UtcNow;
        await Versions(feedId, name, version)
            .ExecuteUpdateAsync(s => s.SetProperty(v => v.Size, v => v.Files.Sum(f => f.Size)).SetProperty(v => v.ChangedAtUtc, now), cancellationToken);
        await RaiseRevisionAsync(feedId);

        return removed.Count;
    }

    public async Task<bool> HardDeleteVersionAsync(Guid feedId, string name, string version, CancellationToken cancellationToken)
    {
        feedId = await GetTargetAsync(feedId, name, version, cancellationToken);

        // Quarantined versions too: they can be deleted, and the package is only removed with its last version.
        var artifact = await _context.Artifacts
            .IgnoreQueryFilters()
            .Include(a => a.Versions)
            .Include(a => a.Tags)
            .AsSplitQuery()
            .FirstOrDefaultAsync(a => a.FeedId == feedId && a.Name == name, cancellationToken);

        var normalizedVersion = Normalize(version);
        var found = artifact?.Versions.FirstOrDefault(v => v.NormalizedVersion == normalizedVersion);
        if (found == null)
        {
            return false;
        }

        if (artifact.Versions.Count == 1)
        {
            // Its versions are removed with it.
            _context.Artifacts.Remove(artifact);
        }
        else
        {
            _context.ArtifactVersions.Remove(found);
            _context.ArtifactTags.RemoveRange(artifact.Tags.Where(t => Normalize(t.Version) == normalizedVersion));
        }

        await _context.SaveChangesAsync(cancellationToken);
        await RaiseRevisionAsync(feedId);

        return true;
    }

    public async Task<bool> MoveToRecycleBinAsync(Guid feedId, string name, string version, string deletedBy, CancellationToken cancellationToken)
    {
        feedId = await GetTargetAsync(feedId, name, version, cancellationToken);

        var now = _time.UtcNow;
        var moved = await Versions(feedId, name, version)
            .ExecuteUpdateAsync(
                s => s.SetProperty(v => v.DeletedAtUtc, now).SetProperty(v => v.DeletedBy, deletedBy),
                cancellationToken);

        return await RaiseRevisionIfAsync(feedId, moved > 0);
    }

    public async Task<IReadOnlyList<string>> PurgeDeletedVersionAsync(Guid feedId, string name, string version, CancellationToken cancellationToken)
    {
        feedId = await GetTargetAsync(feedId, name, version, cancellationToken);

        var normalizedVersion = Normalize(version);
        var deleted = await _context.ArtifactVersions
            .AsNoTracking()
            .IgnoreQueryFilters()
            .Where(v => v.Artifact.FeedId == feedId && v.Artifact.Name == name)
            .Where(v => v.NormalizedVersion == normalizedVersion && v.DeletedAtUtc != null)
            .Select(v => new { Files = v.Files.Select(f => f.FileName).ToList() })
            .FirstOrDefaultAsync(cancellationToken);

        if (deleted == null || !await HardDeleteVersionAsync(feedId, name, version, cancellationToken))
        {
            return null;
        }

        return deleted.Files;
    }

    public async Task<bool> RestoreDeletedVersionAsync(Guid feedId, string name, string version, CancellationToken cancellationToken)
    {
        var normalizedVersion = Normalize(version);
        var now = _time.UtcNow;
        var restored = await _context.ArtifactVersions
            .IgnoreQueryFilters()
            .Where(v => v.Artifact.FeedId == feedId && v.Artifact.Name == name)
            .Where(v => v.NormalizedVersion == normalizedVersion && v.DeletedAtUtc != null)
            .ExecuteUpdateAsync(
                s => s.SetProperty(v => v.DeletedAtUtc, (DateTime?)null).SetProperty(v => v.DeletedBy, (string)null).SetProperty(v => v.ChangedAtUtc, now),
                cancellationToken);

        return await RaiseRevisionIfAsync(feedId, restored > 0);
    }

    public async Task AddDownloadAsync(Guid feedId, string name, string version, CancellationToken cancellationToken)
    {
        feedId = await GetTargetAsync(feedId, name, version, cancellationToken);

        // A single UPDATE statement, so concurrent downloads don't overwrite each other's increments.
        var now = _time.UtcNow;
        await Versions(feedId, name, version)
            .ExecuteUpdateAsync(
                s => s.SetProperty(v => v.Downloads, v => v.Downloads + 1).SetProperty(v => v.LastDownloadedAtUtc, now),
                cancellationToken);
    }

    public async Task<IReadOnlyList<string>> FindPublishedNamesAsync(Guid feedId, CancellationToken cancellationToken)
    {
        var ids = _groups?.GetMembersOrNull(feedId) is { } members ? FeedGroupRouter.GetIds(members) : [feedId];

        return await _context.ArtifactVersions
            .Where(v => ids.Contains(v.Artifact.FeedId) && v.CachedFrom == null)
            .Select(v => v.Artifact.Name)
            .Distinct()
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<string>> FindNamesAsync(Guid feedId, CancellationToken cancellationToken)
    {
        if (_groups?.GetMembersOrNull(feedId) is { } members)
        {
            var ids = FeedGroupRouter.GetIds(members);
            var names = await _context.Artifacts
                .Where(a => ids.Contains(a.FeedId) && a.Versions.Any())
                .Select(a => a.Name)
                .Distinct()
                .ToListAsync(cancellationToken);

            return names.Order(StringComparer.Ordinal).ToList();
        }

        // A package whose versions are all quarantined is left out.
        return await _context.Artifacts
            .Where(a => a.FeedId == feedId && a.Versions.Any())
            .OrderBy(a => a.Name)
            .Select(a => a.Name)
            .ToListAsync(cancellationToken);
    }

    public async Task<ArtifactSearchResult> SearchAsync(Guid feedId, string query, int skip, int take, CancellationToken cancellationToken)
    {
        if (_groups?.GetMembersOrNull(feedId) is { } members)
        {
            return await SearchGroupAsync(members, query, skip, take, cancellationToken);
        }

        var artifacts = _context.Artifacts.AsNoTracking().Where(a => a.FeedId == feedId && a.Versions.Any());

        if (string.IsNullOrWhiteSpace(query))
        {
            artifacts = artifacts.OrderBy(a => a.Name);
        }
        else
        {
            // Names are stored lowercased.
            var q = query.Trim().ToLowerInvariant();

#pragma warning disable CA1862 // Not for EF queries: StringComparison overloads aren't translated to SQL.
            artifacts = artifacts
                .Where(a => a.Name.Contains(q) || a.Versions.Any(v => v.Description.ToLower().Contains(q)))
                .OrderBy(a => a.Name == q ? 0 : a.Name.StartsWith(q) ? 1 : a.Name.Contains(q) ? 2 : 3)
                .ThenBy(a => a.Name);
#pragma warning restore CA1862
        }

        var totalHits = await artifacts.CountAsync(cancellationToken);
        var page = await artifacts
            .Skip(skip)
            .Take(take)
            .Include(a => a.Versions)
            .Include(a => a.Tags)
            .AsSplitQuery()
            .ToListAsync(cancellationToken);

        return new ArtifactSearchResult { TotalHits = totalHits, Artifacts = page };
    }

    public async Task<IReadOnlyList<ArtifactTag>> FindTagsAsync(Guid feedId, string name, CancellationToken cancellationToken)
    {
        if (_groups?.GetMembersOrNull(feedId) is { } members)
        {
            // A tag that several members have points where the first one's does.
            var ids = FeedGroupRouter.GetIds(members);
            var tags = await _context.ArtifactTags
                .AsNoTracking()
                .Include(t => t.Artifact)
                .Where(t => ids.Contains(t.Artifact.FeedId) && t.Artifact.Name == name)
#pragma warning disable CA1862 // Not for EF queries: StringComparison overloads aren't translated to SQL.
                .Where(t => _context.ArtifactVersions.Any(v => v.ArtifactKey == t.ArtifactKey && v.NormalizedVersion == t.Version.ToLower()))
#pragma warning restore CA1862
                .ToListAsync(cancellationToken);

            return FirstOfEachTag(tags, FeedGroupRouter.GetRanks(members)).OrderBy(t => t.Name, StringComparer.Ordinal).ToList();
        }

        return await _context.ArtifactTags
            .AsNoTracking()
            .Where(t => t.Artifact.FeedId == feedId && t.Artifact.Name == name)
#pragma warning disable CA1862 // Not for EF queries: StringComparison overloads aren't translated to SQL.
            // A tag of a quarantined version is left out with it.
            .Where(t => _context.ArtifactVersions.Any(v => v.ArtifactKey == t.ArtifactKey && v.NormalizedVersion == t.Version.ToLower()))
#pragma warning restore CA1862
            .OrderBy(t => t.Name)
            .ToListAsync(cancellationToken);
    }

    public async Task<bool> SetTagAsync(Guid feedId, string name, string tag, string version, CancellationToken cancellationToken)
    {
        feedId = await GetTargetAsync(feedId, name, version, cancellationToken);

        var target = await Versions(feedId, name, version)
            .Select(v => new { v.ArtifactKey, v.Version })
            .FirstOrDefaultAsync(cancellationToken);

        if (target == null)
        {
            return false;
        }

        // The second attempt is for a tag created by another request at the same time: the loser
        // fails on the tag's unique index, and then moves the tag the winner created.
        for (var attempt = 0; ; attempt++)
        {
            var existing = await _context.ArtifactTags
                .FirstOrDefaultAsync(t => t.ArtifactKey == target.ArtifactKey && t.Name == tag, cancellationToken);

            if (existing != null)
            {
                existing.Version = target.Version;
            }
            else
            {
                existing = new ArtifactTag { ArtifactKey = target.ArtifactKey, Name = tag, Version = target.Version };
                _context.ArtifactTags.Add(existing);
            }

            try
            {
                await _context.SaveChangesAsync(cancellationToken);

                var now = _time.UtcNow;
                await Versions(feedId, name, version)
                    .ExecuteUpdateAsync(s => s.SetProperty(v => v.ChangedAtUtc, now), cancellationToken);
                await RaiseRevisionAsync(feedId);

                return true;
            }
            catch (DbUpdateException e) when (attempt == 0 && _context.IsUniqueConstraintViolationException(e))
            {
                _context.ArtifactTags.Entry(existing).State = EntityState.Detached;
            }
        }
    }

    public async Task<bool> RemoveTagAsync(Guid feedId, string name, string tag, CancellationToken cancellationToken)
    {
        if (_groups?.GetMembersOrNull(feedId) is { } members)
        {
            var ids = FeedGroupRouter.GetIds(members);
            var owners = await _context.ArtifactTags
                .Where(t => ids.Contains(t.Artifact.FeedId) && t.Artifact.Name == name && t.Name == tag)
                .Select(t => t.Artifact.FeedId)
                .ToListAsync(cancellationToken);

            var owner = members.FirstOrDefault(m => owners.Contains(m.Id));
            if (owner == null)
            {
                return false;
            }

            feedId = owner.Id;
        }

        var deleted = await _context.ArtifactTags
            .Where(t => t.Artifact.FeedId == feedId && t.Artifact.Name == name && t.Name == tag)
            .ExecuteDeleteAsync(cancellationToken);

        return await RaiseRevisionIfAsync(feedId, deleted > 0);
    }

    /// <summary>
    /// Raises the feed's <see cref="Feed.ArtifactRevision"/> after a change to its packages, so the
    /// cached indexes built before the change are not served again.
    /// </summary>
    private async Task RaiseRevisionAsync(Guid feedId)
    {
        // Not cancelled: the change is already saved, and the cached indexes must not outlive it.
        // A single UPDATE statement, so changes made at the same time each raise it.
        // The groups that serve the feed change with it.
        await _context.Feeds
            .Where(f => f.Id == feedId || _context.FeedGroupMembers.Any(m => m.GroupFeedId == f.Id && m.MemberFeedId == feedId))
            .ExecuteUpdateAsync(s => s.SetProperty(f => f.ArtifactRevision, f => f.ArtifactRevision + 1), CancellationToken.None);
    }

    private async Task<bool> RaiseRevisionIfAsync(Guid feedId, bool changed)
    {
        if (changed)
        {
            await RaiseRevisionAsync(feedId);
        }

        return changed;
    }

    private async Task<ArtifactSearchResult> SearchGroupAsync(IReadOnlyList<Feed> members, string query, int skip, int take, CancellationToken cancellationToken)
    {
        var ids = FeedGroupRouter.GetIds(members);
        var artifacts = _context.Artifacts.AsNoTracking().Where(a => ids.Contains(a.FeedId) && a.Versions.Any());

        // Names are stored lowercased.
        var q = string.IsNullOrWhiteSpace(query) ? null : query.Trim().ToLowerInvariant();
        if (q != null)
        {
#pragma warning disable CA1862 // Not for EF queries: StringComparison overloads aren't translated to SQL.
            artifacts = artifacts.Where(a => a.Name.Contains(q) || a.Versions.Any(v => v.Description.ToLower().Contains(q)));
#pragma warning restore CA1862
        }

        // A package that several members have is one package of the group. Its names are paged
        // in the order SearchAsync gives a single feed's packages.
        var names = (await artifacts.Select(a => a.Name).Distinct().ToListAsync(cancellationToken))
            .OrderBy(n => Rank(n, q))
            .ThenBy(n => n, StringComparer.Ordinal)
            .ToList();

        var page = names.Skip(skip).Take(take).ToList();
        var found = await _context.Artifacts
            .AsNoTracking()
            .Where(a => ids.Contains(a.FeedId) && page.Contains(a.Name))
            .Include(a => a.Versions)
            .Include(a => a.Tags)
            .AsSplitQuery()
            .ToListAsync(cancellationToken);

        var ranks = FeedGroupRouter.GetRanks(members);
        var merged = page
            .Select(name => Merge(found.Where(a => a.Name == name).OrderBy(a => ranks[a.FeedId]).ToList()))
            .Where(a => a != null)
            .ToList();

        return new ArtifactSearchResult { TotalHits = names.Count, Artifacts = merged };
    }

    /// <summary>
    /// The in-memory counterpart of the ORDER BY in <see cref="SearchAsync"/>.
    /// </summary>
    private static int Rank(string name, string query)
    {
        if (query == null || name == query) return 0;
        if (name.StartsWith(query, StringComparison.Ordinal)) return 1;
        return name.Contains(query, StringComparison.Ordinal) ? 2 : 3;
    }

    /// <summary>
    /// One package of a group from its members' packages of that name, in the members' order: of a
    /// version or tag that several have, the first one's.
    /// </summary>
    private static Artifact Merge(List<Artifact> artifacts)
    {
        if (artifacts.Count <= 1)
        {
            return artifacts.FirstOrDefault();
        }

        var first = artifacts[0];
        return new Artifact
        {
            Key = first.Key,
            FeedId = first.FeedId,
            Name = first.Name,
            CreatedAtUtc = artifacts.Min(a => a.CreatedAtUtc),
            Versions = artifacts.SelectMany(a => a.Versions).GroupBy(v => v.NormalizedVersion).Select(g => g.First()).ToList(),
            Tags = artifacts.SelectMany(a => a.Tags).GroupBy(t => t.Name).Select(g => g.First()).ToList(),
        };
    }

    /// <summary>
    /// The versions a group serves: of a version that several members have, the first member's.
    /// </summary>
    private static List<ArtifactVersion> FirstOfEachVersion(IReadOnlyList<ArtifactVersion> versions, Dictionary<Guid, int> ranks)
    {
        return versions
            .GroupBy(v => (v.Artifact.Name, v.NormalizedVersion))
            .Select(g => g.MinBy(v => ranks[v.Artifact.FeedId]))
            .ToList();
    }

    private static List<ArtifactTag> FirstOfEachTag(IReadOnlyList<ArtifactTag> tags, Dictionary<Guid, int> ranks)
    {
        return tags
            .GroupBy(t => (t.Artifact.Name, t.Name))
            .Select(g => g.MinBy(t => ranks[t.Artifact.FeedId]))
            .ToList();
    }

    /// <summary>
    /// The feed a change to a version goes to: for the group the current request reads, the
    /// member that has the version or else the group's mirror member; any other feed itself.
    /// </summary>
    private async Task<Guid> GetTargetAsync(Guid feedId, string name, string version, CancellationToken cancellationToken)
    {
        if (_groups?.GetMembersOrNull(feedId) is not { } members)
        {
            return feedId;
        }

        var target = await _groups.FindArtifactTargetAsync(members, name, version, cancellationToken);
        return target?.Id ?? feedId;
    }

    /// <summary>
    /// The stored version, quarantined or not: a version that waits in quarantine still gets the
    /// files, tags and changes its client sends after adding it. A version in the recycle bin
    /// doesn't.
    /// </summary>
    private IQueryable<ArtifactVersion> Versions(Guid feedId, string name, string version)
    {
        var normalizedVersion = Normalize(version);

        return _context.ArtifactVersions
            .IgnoreQueryFilters()
            .Where(v => v.Artifact.FeedId == feedId && v.Artifact.Name == name)
            .Where(v => v.NormalizedVersion == normalizedVersion && v.DeletedAtUtc == null);
    }

    private static string Normalize(string version)
    {
        return version.ToLowerInvariant();
    }
}
