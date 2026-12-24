using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PaGetto.Core.Entities;
using PaGetto.Core.FeedTypes;
using PaGetto.Core.Extensions;
using PaGetto.Core.Oci;
using PaGetto.Core.Quarantine;
using PaGetto.Core.Transfer;

namespace PaGetto.Core.Replication;

/// <summary>
/// Brings the target of a replicated feed up to date with its source: the versions, their listing,
/// the tags and the deletions. Scoped.
/// </summary>
/// <remarks>
/// The <see cref="ReplicatedItem"/> rows remember what the source had last time, and only what
/// changed there since then is applied. So a target keeps packages of its own, a version deleted
/// at the target on purpose (or by its retention rules) isn't copied again, and two feeds that
/// follow each other exchange their changes.
/// </remarks>
public partial class FeedReplicator
{
    public const int DefaultIntervalMinutes = 60;

    /// <summary>
    /// Who the audit log and the recycle bin say made a replicated change.
    /// </summary>
    public const string Actor = "replication";

    /// <summary>
    /// The audit and webhook event of a feed that got changes from the feed it follows.
    /// </summary>
    public const string ReplicatedEvent = "feed_replicated";

    private const int MaxTextLength = AbstractContext<DbContext>.MaxReplicationTextLength;

    // With this many failures in a row the other server is most likely gone.
    private const int MaxConsecutiveFailures = 10;
    private const int SaveInterval = 50;

    // Pooled connections and no cookies, like the upstream requests.
    private static readonly SocketsHttpHandler _sharedHandler = new()
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        ConnectTimeout = TimeSpan.FromSeconds(15),
        UseCookies = false,
    };

    private readonly IContext _context;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly QuarantinePolicy _events;
    private readonly SystemTime _time;
    private readonly ILogger<FeedReplicator> _logger;
    private readonly HttpMessageHandler _handler;

    /// <param name="context">The database.</param>
    /// <param name="scopeFactory">Creates the scope of each change to a local feed.</param>
    /// <param name="events">Records what a feed got from the one it follows.</param>
    /// <param name="time">The clock.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="handlerOverride">The handler requests are sent with; tests send them to another test server.</param>
    public FeedReplicator(
        IContext context,
        IServiceScopeFactory scopeFactory,
        QuarantinePolicy events,
        SystemTime time,
        ILogger<FeedReplicator> logger,
        HttpMessageHandler handlerOverride = null)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _events = events ?? throw new ArgumentNullException(nameof(events));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _handler = handlerOverride ?? _sharedHandler;
    }

    /// <summary>
    /// Replicates a feed and keeps the outcome for its settings page.
    /// </summary>
    /// <returns>False if it failed, in whole or for some versions.</returns>
    public async Task<bool> RunAsync(Feed feed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(feed);

        bool failed;
        string summary;
        try
        {
            var result = await ReplicateAsync(feed, cancellationToken);
            failed = result.Failed > 0;
            summary = Truncate(result.ToString());
            LogReplicated(feed.Slug, feed.ReplicationMode, summary);
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            failed = true;
            summary = Truncate(e.Message);
            LogReplicationFailed(e, feed.Slug, feed.ReplicationMode);
        }

        // Not through the feed service: the feed's UpdatedAtUtc must stay, since caches depend on it.
        var now = _time.UtcNow;
        await _context.Feeds
            .Where(f => f.Id == feed.Id)
            .ExecuteUpdateAsync(
                s => s.SetProperty(f => f.ReplicationLastRunUtc, now)
                    .SetProperty(f => f.ReplicationLastFailed, failed)
                    .SetProperty(f => f.ReplicationLastResult, summary),
                cancellationToken);

        return !failed;
    }

    /// <summary>
    /// Forgets what the source had, after the feed is replicated with another one or to copy
    /// everything again: the next replication copies every version the target doesn't have, and
    /// deletes none.
    /// </summary>
    public async Task ForgetAsync(Guid feedId, CancellationToken cancellationToken)
    {
        await _context.ReplicatedItems.Where(i => i.FeedId == feedId).ExecuteDeleteAsync(cancellationToken);
    }

    private async Task<ReplicationResult> ReplicateAsync(Feed feed, CancellationToken cancellationToken)
    {
        using var remote = new RemoteReplicationPeer(_handler, feed);
        var local = new LocalReplicationPeer(_scopeFactory, feed);

        if (feed.ReplicationMode == ReplicationMode.Push)
        {
            return await ReplicateAsync(feed, local, remote, cancellationToken);
        }

        var result = await ReplicateAsync(feed, remote, local, cancellationToken);
        if (result.HasChanges)
        {
            // One event for all changes. It is sent to the feed's webhook, so a feed that follows this one hears of them.
            await _events.RecordAsync(ReplicatedEvent, feed.Slug, null, null, Actor, Truncate($"From {feed.ReplicationUrl}: {result}."), null, cancellationToken);
        }

        return result;
    }

    private async Task<ReplicationResult> ReplicateAsync(Feed feed, IReplicationPeer source, IReplicationPeer target, CancellationToken cancellationToken)
    {
        var sourceInventory = await source.GetInventoryAsync(includeQuarantined: false, cancellationToken);
        var targetInventory = await target.GetInventoryAsync(includeQuarantined: true, cancellationToken);
        if (sourceInventory.Type != targetInventory.Type)
        {
            throw new InvalidOperationException($"A {FeedTypeRegistry.GetKey(sourceInventory.Type)} feed can't be replicated to a {FeedTypeRegistry.GetKey(targetInventory.Type)} feed.");
        }

        var rows = await _context.ReplicatedItems.Where(i => i.FeedId == feed.Id).ToListAsync(cancellationToken);
        var run = new Run
        {
            Feed = feed,
            Source = source,
            Target = target,
            SeenVersions = ToDictionary(rows.Where(i => i.Kind == ReplicatedItemKind.Version)),
            SeenTags = ToDictionary(rows.Where(i => i.Kind == ReplicatedItemKind.Tag)),
            TargetPackages = targetInventory.Packages.ToDictionary(p => Normalize(p.Name)),
        };

        try
        {
            foreach (var package in sourceInventory.Packages)
            {
                await ReplicateVersionsAsync(run, package, cancellationToken);
                await ReplicateTagsAsync(run, package, cancellationToken);
            }

            await RemoveGoneAsync(run, sourceInventory, cancellationToken);
        }
        finally
        {
            // What was done is remembered even when the rest fails.
            await _context.SaveChangesAsync(CancellationToken.None);
        }

        return run.Result;
    }

    private async Task ReplicateVersionsAsync(Run run, InventoryPackage package, CancellationToken cancellationToken)
    {
        var targetVersions = (run.TargetPackages.GetValueOrDefault(Normalize(package.Name))?.Versions ?? [])
            .ToDictionary(v => Normalize(v.Version));

        foreach (var version in package.Versions)
        {
            var key = (Name: Normalize(package.Name), Item: Normalize(version.Version));
            var seen = run.SeenVersions.GetValueOrDefault(key);
            if (seen != null && seen.Value == version.Fingerprint && seen.Listed == version.Listed)
            {
                continue;
            }

            var stored = targetVersions.GetValueOrDefault(key.Item);
            await TryAsync(run, $"{package.Name} {version.Version}", async () =>
            {
                if (seen?.Value != version.Fingerprint && stored?.Fingerprint != version.Fingerprint)
                {
                    await CopyAsync(run, package.Name, version.Version, cancellationToken);
                    run.Result.Copied++;
                }
                else if (stored != null
                    && stored.Listed != version.Listed
                    && await run.Target.SetListedAsync(package.Name, version.Version, version.Listed, cancellationToken))
                {
                    run.Result.Relisted++;
                }

                Remember(run.SeenVersions, run.Feed, ReplicatedItemKind.Version, key, version.Fingerprint, version.Listed);
            }, cancellationToken);

            await SaveSometimesAsync(run, cancellationToken);
        }
    }

    private async Task ReplicateTagsAsync(Run run, InventoryPackage package, CancellationToken cancellationToken)
    {
        var targetTags = run.TargetPackages.GetValueOrDefault(Normalize(package.Name))?.Tags ?? [];

        foreach (var (tag, version) in package.Tags)
        {
            // Tags are case-sensitive.
            var key = (Name: Normalize(package.Name), Item: tag);
            if (run.SeenTags.GetValueOrDefault(key)?.Value == version)
            {
                continue;
            }

            await TryAsync(run, $"tag {tag} of {package.Name}", async () =>
            {
                if (targetTags.GetValueOrDefault(tag) != version)
                {
                    if (!await run.Target.SetTagAsync(package.Name, tag, version, cancellationToken))
                    {
                        // The target deleted the version, or it could not be copied, which is counted already.
                        return;
                    }

                    run.Result.Tags++;
                }

                Remember(run.SeenTags, run.Feed, ReplicatedItemKind.Tag, key, version, listed: true);
            }, cancellationToken);
        }
    }

    /// <summary>
    /// Removes what the source had last time and doesn't have any more. A quarantined version
    /// counts as gone.
    /// </summary>
    private async Task RemoveGoneAsync(Run run, FeedInventory source, CancellationToken cancellationToken)
    {
        var sourceTags = source.Packages.SelectMany(p => p.Tags.Keys.Select(t => (Normalize(p.Name), t))).ToHashSet();
        foreach (var (key, seen) in run.SeenTags.Where(s => !sourceTags.Contains(s.Key)).ToList())
        {
            await TryAsync(run, $"tag {seen.Item} of {seen.Name}", async () =>
            {
                var package = run.TargetPackages.GetValueOrDefault(key.Name);
                if (package?.Tags.ContainsKey(seen.Item) == true && await run.Target.RemoveTagAsync(package.Name, seen.Item, cancellationToken))
                {
                    run.Result.Tags++;
                }

                _context.ReplicatedItems.Remove(seen);
            }, cancellationToken);
        }

        var sourceVersions = source.Packages.SelectMany(p => p.Versions.Select(v => (Normalize(p.Name), Normalize(v.Version)))).ToHashSet();
        foreach (var (key, seen) in run.SeenVersions.Where(s => !sourceVersions.Contains(s.Key)).ToList())
        {
            await TryAsync(run, $"{seen.Name} {seen.Item}", async () =>
            {
                var package = run.TargetPackages.GetValueOrDefault(key.Name);
                var stored = package?.Versions.Find(v => Normalize(v.Version) == seen.Item);
                if (stored != null && await run.Target.DeleteVersionAsync(package.Name, stored.Version, cancellationToken))
                {
                    run.Result.Deleted++;
                }

                _context.ReplicatedItems.Remove(seen);
            }, cancellationToken);

            await SaveSometimesAsync(run, cancellationToken);
        }
    }

    private static async Task CopyAsync(Run run, string name, string version, CancellationToken cancellationToken)
    {
        await using var bundle = await run.Source.ExportVersionOrNullAsync(name, version, cancellationToken)
            ?? throw new InvalidOperationException("Some of its content is not stored at the source.");

        // An image is only stored once its layers are.
        foreach (var digest in await BundleService.ReadBlobDigestsAsync(bundle, cancellationToken))
        {
            if (await run.Target.HasBlobAsync(digest, cancellationToken))
            {
                continue;
            }

            await using var source = await run.Source.OpenBlobOrNullAsync(digest, cancellationToken)
                ?? throw new InvalidOperationException($"Its blob {digest} is not stored at the source.");
            using var blob = await OciTempFile.ReadAsync(source, long.MaxValue, long.MaxValue, cancellationToken);
            if (blob.Digest != digest)
            {
                throw new InvalidOperationException($"The content of its blob {digest} doesn't match the digest.");
            }

            await run.Target.PutBlobAsync(digest, blob.Stream, cancellationToken);
        }

        await run.Target.ImportVersionAsync(bundle, cancellationToken);
    }

    /// <summary>
    /// Applies one change. A failure is counted and tried again by the next replication, except for
    /// one that every other change would fail with too, which ends this one.
    /// </summary>
    private async Task TryAsync(Run run, string what, Func<Task> change, CancellationToken cancellationToken)
    {
        try
        {
            await change();
            run.ConsecutiveFailures = 0;
        }
        catch (HttpRequestException e) when (e.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            throw;
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            LogChangeFailed(e, what, run.Feed.Slug);
            run.Result.Failed++;
            run.Result.FirstError ??= $"{what}: {e.Message}";

            // Only failed requests: missing content says nothing about the next version.
            run.ConsecutiveFailures = e is HttpRequestException or TaskCanceledException ? run.ConsecutiveFailures + 1 : 0;
            if (run.ConsecutiveFailures >= MaxConsecutiveFailures)
            {
                throw new InvalidOperationException($"Stopped after {MaxConsecutiveFailures} failed requests in a row ({run.Result})", e);
            }
        }
    }

    private void Remember(
        Dictionary<(string Name, string Item), ReplicatedItem> seen,
        Feed feed,
        ReplicatedItemKind kind,
        (string Name, string Item) key,
        string value,
        bool listed)
    {
        if (!seen.TryGetValue(key, out var item))
        {
            item = new ReplicatedItem { FeedId = feed.Id, Kind = kind, Name = key.Name, Item = key.Item };
            seen.Add(key, item);
            _context.ReplicatedItems.Add(item);
        }

        item.Value = value;
        item.Listed = listed;
    }

    private async Task SaveSometimesAsync(Run run, CancellationToken cancellationToken)
    {
        if (++run.Unsaved >= SaveInterval)
        {
            run.Unsaved = 0;
            await _context.SaveChangesAsync(cancellationToken);
        }
    }

    private static Dictionary<(string Name, string Item), ReplicatedItem> ToDictionary(IEnumerable<ReplicatedItem> items)
    {
        // Two replicas of this server that replicate at the same time may both have added an item.
        return items.GroupBy(i => (i.Name, i.Item)).ToDictionary(g => g.Key, g => g.Last());
    }

    private static string Normalize(string name)
    {
        return name.ToLowerInvariant();
    }

    private static string Truncate(string text)
    {
        return text.Length > MaxTextLength ? text[..MaxTextLength] : text;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Replicated feed {Feed} ({Mode}): {Result}")]
    private partial void LogReplicated(string feed, ReplicationMode? mode, string result);

    [LoggerMessage(Level = LogLevel.Error, Message = "Replication of feed {Feed} ({Mode}) failed")]
    private partial void LogReplicationFailed(Exception exception, string feed, ReplicationMode? mode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to replicate {Item} of feed {Feed}")]
    private partial void LogChangeFailed(Exception exception, string item, string feed);

    private sealed class Run
    {
        public Feed Feed { get; init; }

        public IReplicationPeer Source { get; init; }

        public IReplicationPeer Target { get; init; }

        public Dictionary<(string Name, string Item), ReplicatedItem> SeenVersions { get; init; }

        public Dictionary<(string Name, string Item), ReplicatedItem> SeenTags { get; init; }

        /// <summary>
        /// The target's packages before the replication, by their lowercased name.
        /// </summary>
        public Dictionary<string, InventoryPackage> TargetPackages { get; init; }

        public ReplicationResult Result { get; } = new();

        public int ConsecutiveFailures { get; set; }

        public int Unsaved { get; set; }
    }
}
