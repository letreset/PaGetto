using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using PaGetto.Core.Entities;

namespace PaGetto.Core.Replication;

/// <summary>
/// Lists the versions and tags of a feed with the fingerprints replication compares. Scoped.
/// </summary>
public class FeedInventoryReader
{
    private readonly IContext _context;

    public FeedInventoryReader(IContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
    }

    /// <param name="feed">The feed, which is not a group.</param>
    /// <param name="includeQuarantined">
    /// Whether quarantined versions are listed too. The source of a replication leaves them out, so
    /// they are not copied; its target has them, so they are not copied again.
    /// </param>
    /// <param name="cancellationToken">A token to cancel the task.</param>
    public async Task<FeedInventory> ReadAsync(Feed feed, bool includeQuarantined, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(feed);

        var packages = feed.Type == FeedType.NuGet
            ? await ReadNuGetAsync(feed.Id, includeQuarantined, cancellationToken)
            : await ReadArtifactsAsync(feed.Id, includeQuarantined, cancellationToken);

        return new FeedInventory { FormatVersion = FeedInventory.CurrentFormatVersion, Type = feed.Type, Packages = packages };
    }

    private async Task<List<InventoryPackage>> ReadNuGetAsync(Guid feedId, bool includeQuarantined, CancellationToken cancellationToken)
    {
        var versions = await _context.Packages
            .IgnoreQueryFilters()
            .Where(p => p.FeedId == feedId && p.DeletedAtUtc == null && (includeQuarantined || p.QuarantinedAtUtc == null))
            .OrderBy(p => p.Published)
            .Select(p => new { p.Id, p.NormalizedVersionString, p.Listed, p.Size, p.Published })
            .ToListAsync(cancellationToken);

        // The database has no hash of a .nupkg. A version pushed again has another publish time,
        // in whole seconds since databases keep fractions with different precision.
        return versions
            .GroupBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
            .Select(g => new InventoryPackage
            {
                Name = g.First().Id,
                Versions = g
                    .Select(p => new InventoryVersion
                    {
                        Version = p.NormalizedVersionString,
                        Listed = p.Listed,
                        Fingerprint = FormattableString.Invariant($"{p.Published.Ticks / TimeSpan.TicksPerSecond}-{p.Size ?? 0}"),
                    })
                    .ToList(),
            })
            .ToList();
    }

    private async Task<List<InventoryPackage>> ReadArtifactsAsync(Guid feedId, bool includeQuarantined, CancellationToken cancellationToken)
    {
        var files = (await _context.ArtifactFiles
            .IgnoreQueryFilters()
            .Where(f => f.ArtifactVersion.Artifact.FeedId == feedId && f.ArtifactVersion.DeletedAtUtc == null)
            .Select(f => new { f.ArtifactVersionKey, f.FileName, f.Sha256 })
            .ToListAsync(cancellationToken))
            .ToLookup(f => f.ArtifactVersionKey, f => $"{f.FileName}\n{f.Sha256}");

        var versions = _context.ArtifactVersions
            .IgnoreQueryFilters()
            .Where(v => v.Artifact.FeedId == feedId && v.DeletedAtUtc == null && (includeQuarantined || v.QuarantinedAtUtc == null))
            .OrderBy(v => v.Published)
            .Select(v => new { v.Key, v.Artifact.Name, v.Version, v.Listed, v.ContentHash, v.HasReadme, v.Description, v.MetadataJson });

        // Read one by one: the manifests of a large feed are only needed for their hash.
        var packages = new Dictionary<string, InventoryPackage>(StringComparer.Ordinal);
        await foreach (var version in versions.AsAsyncEnumerable().WithCancellation(cancellationToken))
        {
            if (!packages.TryGetValue(version.Name, out var package))
            {
                packages.Add(version.Name, package = new InventoryPackage { Name = version.Name });
            }

            string[] parts =
            [
                version.ContentHash,
                version.HasReadme ? "readme" : null,
                version.Description,
                version.MetadataJson,
                .. files[version.Key].Order(StringComparer.Ordinal),
            ];
            package.Versions.Add(new InventoryVersion
            {
                Version = version.Version,
                Listed = version.Listed,
                Fingerprint = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(parts))),
            });
        }

        var tags = await _context.ArtifactTags
            .Where(t => t.Artifact.FeedId == feedId)
            .Select(t => new { Package = t.Artifact.Name, t.Name, t.Version })
            .ToListAsync(cancellationToken);
        foreach (var tag in tags)
        {
            // A tag of a quarantined or deleted version is left out with it.
            if (packages.TryGetValue(tag.Package, out var package)
                && package.Versions.Exists(v => string.Equals(v.Version, tag.Version, StringComparison.OrdinalIgnoreCase)))
            {
                package.Tags[tag.Name] = tag.Version;
            }
        }

        return [.. packages.Values];
    }
}
