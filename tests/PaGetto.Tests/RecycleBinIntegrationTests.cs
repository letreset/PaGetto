using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NuGet.Versioning;
using PaGetto.Core;
using PaGetto.Core.Entities;
using PaGetto.Core.Extensions;
using PaGetto.Core.Indexing;
using PaGetto.Core.RecycleBin;
using PaGetto.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace PaGetto.Tests;

/// <summary>
/// Deleted versions of an npm feed and of the default NuGet feed in the recycle bin: hidden,
/// restored, purged, replaced by a push and purged when they expire.
/// </summary>
public class RecycleBinIntegrationTests : IDisposable
{
    private const string Feed = "npm";
    private const string Package = "binned-pkg";
    private const string NuGetId = "TestData";
    private const string NuGetVersionString = "1.2.3";

    private readonly ITestOutputHelper _output;
    private Support.PaGettoApplication _app;
    private HttpClient _client;

    public RecycleBinIntegrationTests(ITestOutputHelper output)
    {
        _output = output;
        Start(retentionDays: 30);
    }

    [Fact]
    public async Task KeepsAnUnpublishedVersionUntilItIsRestored()
    {
        await _app.CreateNpmFeedAsync(Feed);
        await PublishAsync("1.0.0");

        using (var unpublish = await _client.DeleteAsync($"feeds/{Feed}/npm/{Package}/-rev/1-abc"))
        {
            Assert.Equal(HttpStatusCode.OK, unpublish.StatusCode);
        }

        Assert.Equal(HttpStatusCode.NotFound, await GetTarballStatusAsync("1.0.0"));
        Assert.Equal(HttpStatusCode.NotFound, await GetStatusAsync($"feeds/{Feed}/npm/{Package}"));

        var deleted = Assert.Single(await ListAsync());
        Assert.False(deleted.IsNuGet);
        Assert.Equal(Package, deleted.Name);
        Assert.Equal("1.0.0", deleted.Version);
        Assert.Equal(Feed, deleted.Feed.Slug);
        Assert.Equal("anonymous", deleted.DeletedBy);
        Assert.Equal(deleted.DeletedAtUtc.AddDays(30), deleted.PurgeAfterUtc);

        using (var scope = _app.Services.CreateScope())
        {
            Assert.NotNull(await scope.ServiceProvider.GetRequiredService<RecycleBinService>()
                .RestoreAsync(deleted.IsNuGet, deleted.Key, CancellationToken.None));
        }

        Assert.Empty(await ListAsync());
        Assert.Equal(HttpStatusCode.OK, await GetTarballStatusAsync("1.0.0"));
        var packument = await _client.GetJsonObjectAsync($"feeds/{Feed}/npm/{Package}");
        Assert.Equal("1.0.0", packument["dist-tags"]!["latest"]!.GetValue<string>());
    }

    [Fact]
    public async Task PurgesAVersionWithItsContent()
    {
        await _app.CreateNpmFeedAsync(Feed);
        await PublishAsync("1.0.0");
        using (await _client.DeleteAsync($"feeds/{Feed}/npm/{Package}/-rev/1-abc"))
        {
        }

        var deleted = Assert.Single(await ListAsync());
        using (var scope = _app.Services.CreateScope())
        {
            Assert.NotNull(await scope.ServiceProvider.GetRequiredService<RecycleBinService>()
                .PurgeAsync(deleted.IsNuGet, deleted.Key, CancellationToken.None));
        }

        Assert.Empty(await ListAsync());
        Assert.False(await HasArtifactRowAsync());

        // The content is gone too: the same version with other content can be published again.
        await PublishAsync("1.0.0");
        Assert.Equal(HttpStatusCode.OK, await GetTarballStatusAsync("1.0.0"));
    }

    [Fact]
    public async Task APushReplacesADeletedVersion()
    {
        await _app.CreateNpmFeedAsync(Feed);
        await PublishAsync("1.0.0");
        using (await _client.DeleteAsync($"feeds/{Feed}/npm/{Package}/-rev/1-abc"))
        {
        }

        // The feed doesn't allow overwrites, but the deleted version doesn't count as existing.
        await PublishAsync("1.0.0");

        Assert.Equal(HttpStatusCode.OK, await GetTarballStatusAsync("1.0.0"));
        Assert.Empty(await ListAsync());
    }

    [Fact]
    public async Task MovesADeletedNuGetPackageToTheRecycleBin()
    {
        await _app.AddPackageAsync(TestResources.GetResourceStream(TestResources.Package));
        var version = NuGetVersion.Parse(NuGetVersionString);
        var stored = await FindStoredPackageAsync();

        using (var scope = _app.Services.CreateScope())
        {
            var feed = await scope.ServiceProvider.GetRequiredService<Core.Feeds.IFeedService>().GetDefaultFeedAsync(CancellationToken.None);
            Assert.True(await scope.ServiceProvider.GetRequiredService<IPackageDeletionService>()
                .TryRemovePackageAsync(feed.Id, feed.Slug, NuGetId, version, "alice", CancellationToken.None));
        }

        Assert.Equal(HttpStatusCode.NotFound, await GetStatusAsync(NuGetDownloadUrl));
        var deleted = Assert.Single(await ListAsync());
        Assert.True(deleted.IsNuGet);
        Assert.Equal(NuGetId, deleted.Name);
        Assert.Equal(NuGetVersionString, deleted.Version);
        Assert.Equal("alice", deleted.DeletedBy);

        using (var scope = _app.Services.CreateScope())
        {
            Assert.NotNull(await scope.ServiceProvider.GetRequiredService<RecycleBinService>()
                .RestoreAsync(deleted.IsNuGet, deleted.Key, CancellationToken.None));
        }

        Assert.Equal(HttpStatusCode.OK, await GetStatusAsync(NuGetDownloadUrl));

        // With its metadata.
        var restored = await FindStoredPackageAsync();
        Assert.Equal(stored.Description, restored.Description);
        Assert.Equal(stored.Dependencies.Count, restored.Dependencies.Count);
        Assert.Equal(stored.TargetFrameworks.Count, restored.TargetFrameworks.Count);
        Assert.Null(restored.DeletedAtUtc);
        Assert.Null(restored.DeletedBy);
    }

    [Fact]
    public async Task ANuGetPushReplacesADeletedPackage()
    {
        await _app.AddPackageAsync(TestResources.GetResourceStream(TestResources.Package));
        using (var scope = _app.Services.CreateScope())
        {
            var feed = await scope.ServiceProvider.GetRequiredService<Core.Feeds.IFeedService>().GetDefaultFeedAsync(CancellationToken.None);
            await scope.ServiceProvider.GetRequiredService<IPackageDeletionService>()
                .TryRemovePackageAsync(feed.Id, feed.Slug, NuGetId, NuGetVersion.Parse(NuGetVersionString), "alice", CancellationToken.None);
        }

        await _app.AddPackageAsync(TestResources.GetResourceStream(TestResources.Package));

        Assert.Empty(await ListAsync());
        Assert.Equal(HttpStatusCode.OK, await GetStatusAsync(NuGetDownloadUrl));
    }

    [Fact]
    public async Task PurgesExpiredVersions()
    {
        await _app.CreateNpmFeedAsync(Feed);
        await PublishAsync("1.0.0");
        await PublishAsync("2.0.0");
        using (await _client.DeleteAsync($"feeds/{Feed}/npm/{Package}/-rev/1-abc"))
        {
        }

        // 1.0.0 was deleted 31 days ago, 2.0.0 29 days ago.
        using (var scope = _app.Services.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<IContext>();
            var now = scope.ServiceProvider.GetRequiredService<SystemTime>().UtcNow;
            foreach (var version in await context.ArtifactVersions.IgnoreQueryFilters().ToListAsync())
            {
                version.DeletedAtUtc = now.AddDays(version.Version == "1.0.0" ? -31 : -29);
            }

            await context.SaveChangesAsync(CancellationToken.None);

            Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<RecycleBinService>().PurgeExpiredAsync(CancellationToken.None));
        }

        Assert.Equal("2.0.0", Assert.Single(await ListAsync()).Version);
    }

    [Fact]
    public async Task RemovesAtOnceWithoutTheRecycleBin()
    {
        Restart(retentionDays: 0);
        await _app.CreateNpmFeedAsync(Feed);
        await PublishAsync("1.0.0");

        using (var unpublish = await _client.DeleteAsync($"feeds/{Feed}/npm/{Package}/-rev/1-abc"))
        {
            Assert.Equal(HttpStatusCode.OK, unpublish.StatusCode);
        }

        Assert.Empty(await ListAsync());
        Assert.False(await HasArtifactRowAsync());
    }

    public void Dispose()
    {
        _client.Dispose();
        _app.Dispose();
    }

    private static string NuGetDownloadUrl => $"v3/package/{NuGetId.ToLowerInvariant()}/{NuGetVersionString}/{NuGetId.ToLowerInvariant()}.{NuGetVersionString}.nupkg";

    private void Start(int retentionDays)
    {
        _app = new Support.PaGettoApplication(_output, inMemoryConfiguration: dict =>
        {
            dict["RecycleBinRetentionDays"] = retentionDays.ToString(System.Globalization.CultureInfo.InvariantCulture);
        });
        _client = _app.CreateClient();
    }

    private void Restart(int retentionDays)
    {
        Dispose();
        Start(retentionDays);
    }

    private async Task PublishAsync(string version)
    {
        using var publish = await _client.PublishAsync(Feed, Package, version);
        publish.EnsureSuccessStatusCode();
    }

    private Task<HttpStatusCode> GetTarballStatusAsync(string version)
    {
        return GetStatusAsync($"feeds/{Feed}/npm/{Package}/-/{Package}-{version}.tgz");
    }

    private async Task<HttpStatusCode> GetStatusAsync(string url)
    {
        using var response = await _client.GetAsync(url);
        return response.StatusCode;
    }

    private async Task<Package> FindStoredPackageAsync()
    {
        using var scope = _app.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IContext>().Packages
            .AsNoTracking()
            .Include(p => p.Dependencies)
            .Include(p => p.TargetFrameworks)
            .SingleAsync(p => p.Id == NuGetId);
    }

    private async Task<bool> HasArtifactRowAsync()
    {
        using var scope = _app.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<IContext>();
        return await context.ArtifactVersions.IgnoreQueryFilters().AnyAsync(v => v.Artifact.Name == Package);
    }

    private async Task<DeletedVersion[]> ListAsync()
    {
        using var scope = _app.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<RecycleBinService>().ListAsync(CancellationToken.None)).ToArray();
    }
}
