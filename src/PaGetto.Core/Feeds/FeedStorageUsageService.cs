using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using PaGetto.Core.Entities;

namespace PaGetto.Core.Feeds;

public class FeedStorageUsageService : IFeedStorageUsageService
{
    private readonly IContext _context;

    public FeedStorageUsageService(IContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
    }

    public async Task<long> GetUsedBytesAsync(Guid feedId, CancellationToken cancellationToken)
    {
        // Quarantined versions are stored too, so the query filter that hides them is ignored.
        var packages = await _context.Packages
            .IgnoreQueryFilters()
            .Where(p => p.FeedId == feedId)
            .SumAsync(p => p.Size ?? 0, cancellationToken);

        var artifacts = await _context.ArtifactVersions
            .IgnoreQueryFilters()
            .Where(v => v.Artifact.FeedId == feedId)
            .SumAsync(v => v.Size, cancellationToken);

        return packages + artifacts;
    }

    public async Task<IReadOnlyDictionary<Guid, long>> GetUsedBytesByFeedAsync(CancellationToken cancellationToken)
    {
        var packages = await _context.Packages
            .IgnoreQueryFilters()
            .GroupBy(p => p.FeedId)
            .Select(g => new { FeedId = g.Key, Bytes = g.Sum(p => p.Size ?? 0) })
            .ToListAsync(cancellationToken);

        var artifacts = await _context.ArtifactVersions
            .IgnoreQueryFilters()
            .GroupBy(v => v.Artifact.FeedId)
            .Select(g => new { FeedId = g.Key, Bytes = g.Sum(v => v.Size) })
            .ToListAsync(cancellationToken);

        var result = new Dictionary<Guid, long>();
        foreach (var usage in packages.Concat(artifacts))
        {
            result[usage.FeedId] = result.GetValueOrDefault(usage.FeedId) + usage.Bytes;
        }

        return result;
    }
}
