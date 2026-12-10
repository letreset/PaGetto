using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using PaGetto.Core.Artifacts;
using PaGetto.Core.Entities;
using PaGetto.Core.Feeds;
using PaGetto.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace PaGetto.Tests;

/// <summary>
/// The Conan 2 REST API of a Conan feed, as <c>conan upload</c>, <c>install</c>, <c>search</c>,
/// <c>list</c> and <c>remove</c> use it.
/// </summary>
public class ConanRemoteIntegrationTests : IDisposable
{
    private const string Feed = "cpp";
    private const string Hello = "hello/1.0/_/_";

    private readonly PaGettoApplication _app;
    private readonly HttpClient _client;

    public ConanRemoteIntegrationTests(ITestOutputHelper output)
    {
        _app = new PaGettoApplication(output);
        _client = _app.CreateClient();
    }

    [Fact]
    public async Task PingSaysTheServerHasRevisions()
    {
        await _app.CreateConanFeedAsync(Feed);

        using var response = await _client.GetAsync($"feeds/{Feed}/conan/v1/ping");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("revisions", Assert.Single(response.Headers.GetValues("X-Conan-Server-Capabilities")));
    }

    [Fact]
    public async Task ServesAnUploadedRecipeAndBinary()
    {
        await _app.CreateConanFeedAsync(Feed);
        await _client.UploadConanRecipeAsync(Feed, Hello);
        await _client.UploadConanPackageAsync(Feed, Hello);

        var latest = await GetJsonAsync(ConanTestClient.Url(Feed, Hello, "latest"));
        Assert.Equal(ConanTestClient.RecipeRevision, latest["revision"]!.GetValue<string>());
        // The test host's pinned time is local, so only its format is the same everywhere.
        Assert.Matches(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d\.\d{3}\+0000$", latest["time"]!.GetValue<string>());

        var revisions = await GetJsonAsync(ConanTestClient.Url(Feed, Hello, "revisions"));
        Assert.Equal(ConanTestClient.RecipeRevision, Assert.Single(revisions["revisions"]!.AsArray())!["revision"]!.GetValue<string>());

        var files = await GetJsonAsync(ConanTestClient.Url(Feed, Hello, $"revisions/{ConanTestClient.RecipeRevision}/files"));
        Assert.Equal(["conan_export.tgz", "conanfile.py", "conanmanifest.txt"], files["files"]!.AsObject().Select(f => f.Key));

        var conanfile = await _client.GetStringAsync(ConanTestClient.Url(Feed, Hello, $"revisions/{ConanTestClient.RecipeRevision}/files/conanfile.py"));
        Assert.Equal(ConanTestClient.Conanfile, conanfile);

        var packageLatest = await GetJsonAsync(ConanTestClient.Url(Feed, Hello, $"revisions/{ConanTestClient.RecipeRevision}/packages/{ConanTestClient.PackageId}/latest"));
        Assert.Equal(ConanTestClient.PackageRevision, packageLatest["revision"]!.GetValue<string>());

        var packageFiles = await GetJsonAsync(ConanTestClient.PackageUrl(Feed, Hello, "files"));
        Assert.Equal(["conan_package.tgz", "conaninfo.txt", "conanmanifest.txt"], packageFiles["files"]!.AsObject().Select(f => f.Key));
        Assert.Equal([4, 5, 6], await _client.GetByteArrayAsync(ConanTestClient.PackageUrl(Feed, Hello, "files/conan_package.tgz")));

        // The recipe and the binary each count as a download.
        var version = await FindVersionAsync("hello", "1.0");
        Assert.Equal(2, version.Downloads);
        Assert.Equal("Says hello", version.Description);
    }

    [Fact]
    public async Task ARevisionIsListedOnceItsManifestIsStored()
    {
        await _app.CreateConanFeedAsync(Feed);
        await _client.PutConanFileAsync(ConanTestClient.Url(Feed, Hello, $"revisions/{ConanTestClient.RecipeRevision}/files/conanfile.py"), [1]);

        using var response = await _client.GetAsync(ConanTestClient.Url(Feed, Hello, "latest"));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Contains("Recipe not found: 'hello/1.0'", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("hello", "hello/1.0@_/_,hello/2.0@_/_")]
    [InlineData("hel*", "hello/1.0@_/_,hello/2.0@_/_")]
    [InlineData("HELLO", "hello/1.0@_/_,hello/2.0@_/_")]
    [InlineData("hello/2*", "hello/2.0@_/_")]
    [InlineData("tool/1.0@acme/stable", "tool/1.0@acme/stable")]
    [InlineData("*", "hello/1.0@_/_,hello/2.0@_/_,tool/1.0@acme/stable")]
    public async Task SearchFindsRecipesByNameOrReference(string query, string expected)
    {
        await _app.CreateConanFeedAsync(Feed);
        await _client.UploadConanRecipeAsync(Feed, Hello);
        await _client.UploadConanRecipeAsync(Feed, "hello/2.0/_/_");
        await _client.UploadConanRecipeAsync(Feed, "tool/1.0/acme/stable");

        var results = await GetJsonAsync($"feeds/{Feed}/conan/v2/conans/search?q={Uri.EscapeDataString(query)}");

        Assert.Equal(expected.Split(','), results["results"]!.AsArray().Select(r => r!.GetValue<string>()));
    }

    [Fact]
    public async Task SearchCanMatchCase()
    {
        await _app.CreateConanFeedAsync(Feed);
        await _client.UploadConanRecipeAsync(Feed, Hello);

        var results = await GetJsonAsync($"feeds/{Feed}/conan/v2/conans/search?q=HELLO&ignorecase=False");

        Assert.Empty(results["results"]!.AsArray());
    }

    [Fact]
    public async Task PackageSearchHasTheConaninfoOfEachBinary()
    {
        await _app.CreateConanFeedAsync(Feed);
        await _client.UploadConanRecipeAsync(Feed, Hello);
        await _client.UploadConanPackageAsync(Feed, Hello);

        var packages = await GetJsonAsync(ConanTestClient.Url(Feed, Hello, $"revisions/{ConanTestClient.RecipeRevision}/search"));
        var latestPackages = await GetJsonAsync(ConanTestClient.Url(Feed, Hello, "search"));

        var binary = packages[ConanTestClient.PackageId]!;
        Assert.Equal(ConanTestClient.Info, binary["content"]!.GetValue<string>());
        Assert.Equal("Linux", binary["settings"]!["os"]!.GetValue<string>());
        Assert.Equal(packages.ToJsonString(), latestPackages.ToJsonString());
    }

    [Fact]
    public async Task OtherContentForAFileOfACompleteRevisionIsAConflict()
    {
        await _app.CreateConanFeedAsync(Feed);
        await _client.UploadConanRecipeAsync(Feed, Hello);
        var url = ConanTestClient.Url(Feed, Hello, $"revisions/{ConanTestClient.RecipeRevision}/files/conan_export.tgz");

        // The same content again is what a retry sends.
        await _client.PutConanFileAsync(url, [1, 2, 3]);
        using var response = await _client.PutAsync(url, new ByteArrayContent([9]));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("does not allow overwriting", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task RemovesABinaryThenTheRecipe()
    {
        await _app.CreateConanFeedAsync(Feed);
        await _client.UploadConanRecipeAsync(Feed, Hello);
        await _client.UploadConanPackageAsync(Feed, Hello);

        using (var removeBinaries = await _client.DeleteAsync(ConanTestClient.Url(Feed, Hello, $"revisions/{ConanTestClient.RecipeRevision}/packages")))
        {
            Assert.Equal(HttpStatusCode.OK, removeBinaries.StatusCode);
        }

        Assert.Empty(await GetJsonAsync(ConanTestClient.Url(Feed, Hello, $"revisions/{ConanTestClient.RecipeRevision}/search")));
        Assert.Equal(3, (await FindFilesAsync("hello", "1.0")).Count);

        using (var removeRecipe = await _client.DeleteAsync(ConanTestClient.Url(Feed, Hello, $"revisions/{ConanTestClient.RecipeRevision}")))
        {
            Assert.Equal(HttpStatusCode.OK, removeRecipe.StatusCode);
        }

        // The last revision takes the version with it.
        Assert.Null(await FindVersionAsync("hello", "1.0"));
        using var latest = await _client.GetAsync(ConanTestClient.Url(Feed, Hello, "latest"));
        Assert.Equal(HttpStatusCode.NotFound, latest.StatusCode);
    }

    [Fact]
    public async Task RemovesOneOfSeveralRecipeRevisions()
    {
        const string older = "11111111111111111111111111111111";
        await _app.CreateConanFeedAsync(Feed);
        await _client.UploadConanRecipeAsync(Feed, Hello, older);
        await _client.UploadConanRecipeAsync(Feed, Hello);

        using var response = await _client.DeleteAsync(ConanTestClient.Url(Feed, Hello, $"revisions/{older}"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var revisions = await GetJsonAsync(ConanTestClient.Url(Feed, Hello, "revisions"));
        Assert.Equal(ConanTestClient.RecipeRevision, Assert.Single(revisions["revisions"]!.AsArray())!["revision"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("a/1.0/_/_/latest")]
    [InlineData("hello/1.0/user/_/latest")]
    [InlineData("hello/1.0/_/_/revisions/NOTHEX/files")]
    public async Task AnInvalidReferenceIsABadRequest(string path)
    {
        await _app.CreateConanFeedAsync(Feed);

        using var response = await _client.GetAsync($"feeds/{Feed}/conan/v2/conans/{path}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task TheConanApiIsNotFoundOnOtherFeeds()
    {
        await _app.CreateGenericFeedAsync("files");

        using var response = await _client.GetAsync("feeds/files/conan/v1/ping");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private async Task<JsonObject> GetJsonAsync(string url)
    {
        using var response = await _client.GetAsync(url);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"GET {url}: {(int)response.StatusCode} {body}");

        return JsonNode.Parse(body)!.AsObject();
    }

    private async Task<ArtifactVersion> FindVersionAsync(string name, string version)
    {
        using var scope = _app.Services.CreateScope();
        var artifacts = scope.ServiceProvider.GetRequiredService<IArtifactDatabase>();
        var feed = await scope.ServiceProvider.GetRequiredService<IFeedService>().GetFeedBySlugAsync(Feed, CancellationToken.None);

        return await artifacts.FindVersionOrNullAsync(feed.Id, name, version, CancellationToken.None);
    }

    private async Task<IReadOnlyList<ArtifactFile>> FindFilesAsync(string name, string version)
    {
        using var scope = _app.Services.CreateScope();
        var artifacts = scope.ServiceProvider.GetRequiredService<IArtifactDatabase>();
        var feed = await scope.ServiceProvider.GetRequiredService<IFeedService>().GetFeedBySlugAsync(Feed, CancellationToken.None);

        return await artifacts.FindFilesAsync(feed.Id, name, version, CancellationToken.None);
    }

    public void Dispose()
    {
        _client.Dispose();
        _app.Dispose();
    }
}
