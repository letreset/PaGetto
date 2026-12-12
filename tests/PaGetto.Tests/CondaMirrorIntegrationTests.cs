using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PaGetto.Core.Entities;
using PaGetto.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace PaGetto.Tests;

/// <summary>
/// A conda feed that mirrors another conda channel, as one mirrors conda-forge. The upstream is a
/// conda feed of a second PaGetto instance.
/// </summary>
public class CondaMirrorIntegrationTests : IDisposable
{
    private const string UpstreamFeed = "forge";
    private const string MirrorFeed = "proxy";

    private readonly PaGettoApplication _upstream;
    private readonly PaGettoApplication _downstream;
    private readonly HttpClient _upstreamClient;
    private readonly HttpClient _downstreamClient;

    public CondaMirrorIntegrationTests(ITestOutputHelper output)
    {
        _upstream = new PaGettoApplication(output);
        _downstream = new PaGettoApplication(output, _upstream.Server.CreateHandler());

        _upstreamClient = _upstream.CreateClient();
        _downstreamClient = _downstream.CreateClient();
    }

    [Fact]
    public async Task TheIndexHasTheMirrorsPackagesAndAPackageIsStoredOnItsFirstDownload()
    {
        await SetUpAsync();
        await UploadAsync(_upstreamClient, UpstreamFeed, "hello", "1.0");
        await UploadAsync(_upstreamClient, UpstreamFeed, "hello", "1.1", condaFormat: false);

        var index = await _downstreamClient.GetRepodataAsync(MirrorFeed);
        Assert.NotNull(index["packages.conda"]!["hello-1.0-0.conda"]);
        Assert.NotNull(index["packages"]!["hello-1.1-0.tar.bz2"]);
        Assert.Empty(await GetStoredVersionsAsync());

        var expected = await _upstreamClient.GetByteArrayAsync($"feeds/{UpstreamFeed}/conda/noarch/hello-1.0-0.conda");
        Assert.Equal(expected, await _downstreamClient.GetByteArrayAsync($"feeds/{MirrorFeed}/conda/noarch/hello-1.0-0.conda"));

        var stored = Assert.Single(await GetStoredVersionsAsync());
        Assert.Equal("hello", stored.Artifact.Name);
        Assert.Equal("1.0", stored.Version);
        Assert.Equal($"http://localhost/feeds/{UpstreamFeed}/conda", stored.CachedFrom);
        Assert.Equal("The hello test package", stored.Description);
        Assert.Equal(new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc), stored.Published);
        Assert.Equal("noarch/hello-1.0-0.conda", Assert.Single(stored.Files).FileName);

        // The stored package keeps the mirror's entry, and the index still has the mirror's others.
        var after = await _downstreamClient.GetRepodataAsync(MirrorFeed);
        Assert.True(JsonNode.DeepEquals(index["packages.conda"]!["hello-1.0-0.conda"], after["packages.conda"]!["hello-1.0-0.conda"]));
        Assert.NotNull(after["packages"]!["hello-1.1-0.tar.bz2"]);
    }

    [Fact]
    public async Task ANameUploadedToTheFeedHidesTheMirrorsPackagesOfThatName()
    {
        await SetUpAsync();
        await UploadAsync(_upstreamClient, UpstreamFeed, "internal", "9.0");
        await UploadAsync(_upstreamClient, UpstreamFeed, "public", "1.0");
        await UploadAsync(_downstreamClient, MirrorFeed, "internal", "1.0");

        var index = await _downstreamClient.GetRepodataAsync(MirrorFeed);
        using var confused = await _downstreamClient.GetAsync($"feeds/{MirrorFeed}/conda/noarch/internal-9.0-0.conda");

        Assert.Equal(["internal-1.0-0.conda", "public-1.0-0.conda"], index["packages.conda"]!.AsObject().Select(p => p.Key));
        Assert.Equal(HttpStatusCode.NotFound, confused.StatusCode);
    }

    [Fact]
    public async Task AMirrorThatIsDownLeavesTheFeedsOwnPackages()
    {
        await _downstream.CreateCondaFeedAsync(MirrorFeed, mirrorSource: "http://localhost/feeds/missing/conda");
        await UploadAsync(_downstreamClient, MirrorFeed, "hello", "1.0");

        var index = await _downstreamClient.GetRepodataAsync(MirrorFeed);

        Assert.Equal(["hello-1.0-0.conda"], index["packages.conda"]!.AsObject().Select(p => p.Key));
    }

    private async Task SetUpAsync()
    {
        await _upstream.CreateCondaFeedAsync(UpstreamFeed);
        await _downstream.CreateCondaFeedAsync(MirrorFeed, mirrorSource: $"http://localhost/feeds/{UpstreamFeed}/conda");
    }

    private static async Task UploadAsync(HttpClient client, string feed, string name, string version, bool condaFormat = true)
    {
        using var response = await client.UploadCondaPackageAsync(feed, name, version, condaFormat: condaFormat);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private async Task<ArtifactVersion[]> GetStoredVersionsAsync()
    {
        using var scope = _downstream.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<IContext>();

        return await context.ArtifactVersions.AsNoTracking().Include(v => v.Artifact).Include(v => v.Files).ToArrayAsync();
    }

    public void Dispose()
    {
        _upstreamClient.Dispose();
        _downstreamClient.Dispose();
        _upstream.Dispose();
        _downstream.Dispose();
    }
}
