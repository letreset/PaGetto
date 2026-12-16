using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using PaGetto.Core.Entities;
using PaGetto.Core.Oci;
using PaGetto.Core.Transfer;

namespace PaGetto.Core.Replication;

/// <summary>
/// A feed of this server. Every change runs in a scope of its own, so one that fails doesn't leave
/// anything behind in the database context of the next.
/// </summary>
public class LocalReplicationPeer : IReplicationPeer
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly Feed _feed;

    public LocalReplicationPeer(IServiceScopeFactory scopeFactory, Feed feed)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _feed = feed ?? throw new ArgumentNullException(nameof(feed));
    }

    public Task<FeedInventory> GetInventoryAsync(bool includeQuarantined, CancellationToken cancellationToken)
    {
        return UseAsync<FeedInventoryReader, FeedInventory>(r => r.ReadAsync(_feed, includeQuarantined, cancellationToken));
    }

    public Task<Stream> ExportVersionOrNullAsync(string name, string version, CancellationToken cancellationToken)
    {
        return UseAsync<BundleService, Stream>(b => b.ExportVersionOrNullAsync(_feed, name, version, cancellationToken));
    }

    public Task ImportVersionAsync(Stream bundle, CancellationToken cancellationToken)
    {
        return UseAsync<BundleService, (string, string)>(b => b.ImportVersionAsync(_feed, bundle, cancellationToken));
    }

    public Task<bool> SetListedAsync(string name, string version, bool listed, CancellationToken cancellationToken)
    {
        return UseAsync<LocalFeedEditor, bool>(e => e.SetListedAsync(_feed, name, version, listed, cancellationToken));
    }

    public Task<bool> DeleteVersionAsync(string name, string version, CancellationToken cancellationToken)
    {
        return UseAsync<LocalFeedEditor, bool>(e => e.DeleteAsync(_feed, name, version, FeedReplicator.Actor, cancellationToken));
    }

    public Task<bool> SetTagAsync(string name, string tag, string version, CancellationToken cancellationToken)
    {
        return UseAsync<LocalFeedEditor, bool>(e => e.SetTagAsync(_feed, name, tag, version, cancellationToken));
    }

    public Task<bool> RemoveTagAsync(string name, string tag, CancellationToken cancellationToken)
    {
        return UseAsync<LocalFeedEditor, bool>(e => e.RemoveTagAsync(_feed, name, tag, cancellationToken));
    }

    public Task<bool> HasBlobAsync(string digest, CancellationToken cancellationToken)
    {
        return UseAsync<OciBlobStore, bool>(async b => await b.GetSizeOrNullAsync(_feed, digest, cancellationToken) != null);
    }

    public Task<Stream> OpenBlobOrNullAsync(string digest, CancellationToken cancellationToken)
    {
        return UseAsync<OciBlobStore, Stream>(b => b.OpenOrNullAsync(_feed, digest, cancellationToken));
    }

    public Task PutBlobAsync(string digest, Stream content, CancellationToken cancellationToken)
    {
        return UseAsync<OciBlobStore, bool>(async b =>
        {
            await b.PutAsync(_feed.Slug, digest, content, cancellationToken);
            return true;
        });
    }

    private async Task<TResult> UseAsync<TService, TResult>(Func<TService, Task<TResult>> action)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<TService>());
    }
}
