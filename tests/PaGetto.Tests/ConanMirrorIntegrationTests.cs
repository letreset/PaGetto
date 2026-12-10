using System;
using System.Linq;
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
/// A Conan feed that mirrors another Conan remote, as one mirrors ConanCenter. The upstream is a
/// Conan feed of a second PaGetto instance.
/// </summary>
public class ConanMirrorIntegrationTests : IDisposable
{
    private const string UpstreamFeed = "center";
    private const string MirrorFeed = "proxy";
    private const string Hello = "hello/1.0/_/_";

    private readonly PaGettoApplication _upstream;
    private readonly PaGettoApplication _downstream;
    private readonly HttpClient _upstreamClient;
    private readonly HttpClient _downstreamClient;

    public ConanMirrorIntegrationTests(ITestOutputHelper output)
    {
        _upstream = new PaGettoApplication(output);
        _downstream = new PaGettoApplication(output, _upstream.Server.CreateHandler());

        _upstreamClient = _upstream.CreateClient();
        _downstreamClient = _downstream.CreateClient();
    }

    [Fact]
    public async Task StoresARevisionOnItsFirstDownload()
    {
        await SetUpAsync();
        await _upstreamClient.UploadConanRecipeAsync(UpstreamFeed, Hello);
        await _upstreamClient.UploadConanPackageAsync(UpstreamFeed, Hello);

        // What conan install asks: the latest revisions, then the files of each.
        var latest = await GetJsonAsync(ConanTestClient.Url(MirrorFeed, Hello, "latest"));
        Assert.Equal(ConanTestClient.RecipeRevision, latest["revision"]!.GetValue<string>());
        var files = await GetJsonAsync(ConanTestClient.Url(MirrorFeed, Hello, $"revisions/{ConanTestClient.RecipeRevision}/files"));
        Assert.Equal(3, files["files"]!.AsObject().Count);

        var packageLatest = await GetJsonAsync(ConanTestClient.Url(MirrorFeed, Hello, $"revisions/{ConanTestClient.RecipeRevision}/packages/{ConanTestClient.PackageId}/latest"));
        Assert.Equal(ConanTestClient.PackageRevision, packageLatest["revision"]!.GetValue<string>());
        Assert.Equal([4, 5, 6], await _downstreamClient.GetByteArrayAsync(ConanTestClient.PackageUrl(MirrorFeed, Hello, "files/conan_package.tgz")));

        var stored = Assert.Single(await GetStoredVersionsAsync());
        Assert.Equal("hello", stored.Artifact.Name);
        Assert.Equal($"http://localhost/feeds/{UpstreamFeed}/conan", stored.CachedFrom);
        Assert.Equal("Says hello", stored.Description);
        Assert.Equal(6, stored.Files.Count);
    }

    [Fact]
    public async Task ListsTheMirrorsRecipesAndBinariesBeforeTheyAreStored()
    {
        await SetUpAsync();
        await _upstreamClient.UploadConanRecipeAsync(UpstreamFeed, Hello);
        await _upstreamClient.UploadConanPackageAsync(UpstreamFeed, Hello);

        var search = await GetJsonAsync($"feeds/{MirrorFeed}/conan/v2/conans/search?q=hello");
        var packages = await GetJsonAsync(ConanTestClient.Url(MirrorFeed, Hello, $"revisions/{ConanTestClient.RecipeRevision}/search"));

        Assert.Equal("hello/1.0@_/_", Assert.Single(search["results"]!.AsArray())!.GetValue<string>());
        Assert.Equal("Linux", packages[ConanTestClient.PackageId]!["settings"]!["os"]!.GetValue<string>());
        Assert.Empty(await GetStoredVersionsAsync());
    }

    [Fact]
    public async Task ARecipeVersionUploadedToTheFeedHidesTheMirrorsRevisions()
    {
        const string local = "22222222222222222222222222222222";
        await SetUpAsync();
        await _upstreamClient.UploadConanRecipeAsync(UpstreamFeed, Hello);
        await _downstreamClient.UploadConanRecipeAsync(MirrorFeed, Hello, local);

        var revisions = await GetJsonAsync(ConanTestClient.Url(MirrorFeed, Hello, "revisions"));

        Assert.Equal(local, Assert.Single(revisions["revisions"]!.AsArray())!["revision"]!.GetValue<string>());
    }

    private async Task SetUpAsync()
    {
        await _upstream.CreateConanFeedAsync(UpstreamFeed);
        await _downstream.CreateConanFeedAsync(MirrorFeed, mirrorSource: $"http://localhost/feeds/{UpstreamFeed}/conan");
    }

    private async Task<JsonObject> GetJsonAsync(string url)
    {
        using var response = await _downstreamClient.GetAsync(url);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"GET {url}: {(int)response.StatusCode} {body}");

        return JsonNode.Parse(body)!.AsObject();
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
