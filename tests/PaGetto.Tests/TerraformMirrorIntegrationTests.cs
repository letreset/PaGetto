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
/// A Terraform feed that mirrors another registry, as one mirrors registry.terraform.io or
/// registry.opentofu.org. The upstream is a Terraform feed of a second PaGetto instance, found
/// through its discovery document.
/// </summary>
public class TerraformMirrorIntegrationTests : IDisposable
{
    private const string UpstreamFeed = "public";
    private const string MirrorFeed = "proxy";
    private const string Module = "acme/network/aws";

    private readonly PaGettoApplication _upstream;
    private readonly PaGettoApplication _downstream;
    private readonly HttpClient _upstreamClient;
    private readonly HttpClient _downstreamClient;

    public TerraformMirrorIntegrationTests(ITestOutputHelper output)
    {
        _upstream = new PaGettoApplication(output);
        _downstream = new PaGettoApplication(output, _upstream.Server.CreateHandler());

        _upstreamClient = _upstream.CreateClient();
        _downstreamClient = _downstream.CreateClient();
    }

    [Fact]
    public async Task StoresAModuleVersionOnItsFirstDownload()
    {
        await SetUpAsync();
        await _upstreamClient.PublishModuleAsync(UpstreamFeed, Module, "1.0.0");

        var versions = await GetJsonAsync(TerraformTestClient.ModuleUrl(MirrorFeed, Module, "versions"));
        Assert.Equal("1.0.0", versions["modules"]![0]!["versions"]![0]!["version"]!.GetValue<string>());
        Assert.Empty(await GetStoredVersionsAsync());

        using var download = await _downstreamClient.GetAsync(TerraformTestClient.ModuleUrl(MirrorFeed, Module, "1.0.0/download"));
        var location = Assert.Single(download.Headers.GetValues("X-Terraform-Get"));
        Assert.StartsWith($"http://localhost/feeds/{MirrorFeed}/terraform/files/", location);
        Assert.Equal(TerraformTestClient.ModuleArchive(), await _downstreamClient.GetByteArrayAsync(TerraformTestClient.Local(location)));

        var stored = Assert.Single(await GetStoredVersionsAsync());
        Assert.Equal($"http://localhost/feeds/{UpstreamFeed}", stored.CachedFrom);
        Assert.True(stored.HasReadme);
    }

    [Fact]
    public async Task StoresAProviderVersionAndEachPackageOnItsFirstDownload()
    {
        await SetUpAsync();
        await _upstreamClient.PublishProviderAsync(UpstreamFeed, "acme", "example", "1.0.0");

        var versions = await GetJsonAsync(TerraformTestClient.ProviderUrl(MirrorFeed, "acme/example", "versions"));
        Assert.Equal(2, versions["versions"]![0]!["platforms"]!.AsArray().Count);

        var package = await GetJsonAsync(TerraformTestClient.ProviderUrl(MirrorFeed, "acme/example", "1.0.0/download/linux/amd64"));
        Assert.Equal(TerraformTestClient.KeyId, package["signing_keys"]!["gpg_public_keys"]![0]!["key_id"]!.GetValue<string>());
        Assert.Equal(2, Assert.Single(await GetStoredVersionsAsync()).Files.Count);

        var zip = await _downstreamClient.GetByteArrayAsync(TerraformTestClient.Local(package["download_url"]!.GetValue<string>()));
        Assert.Equal(TerraformTestClient.ProviderPackage("example", "1.0.0", "linux_amd64"), zip);

        var stored = Assert.Single(await GetStoredVersionsAsync());
        Assert.Equal(3, stored.Files.Count);
        Assert.Equal(1, stored.Downloads);
        Assert.Equal($"http://localhost/feeds/{UpstreamFeed}", stored.CachedFrom);
    }

    [Fact]
    public async Task AProviderPublishedToTheFeedHidesTheMirrorsVersions()
    {
        await SetUpAsync();
        await _upstreamClient.PublishProviderAsync(UpstreamFeed, "acme", "example", "2.0.0");
        await _downstreamClient.PublishProviderAsync(MirrorFeed, "acme", "example", "1.0.0");

        var versions = await GetJsonAsync(TerraformTestClient.ProviderUrl(MirrorFeed, "acme/example", "versions"));

        Assert.Equal("1.0.0", Assert.Single(versions["versions"]!.AsArray())!["version"]!.GetValue<string>());
    }

    private async Task SetUpAsync()
    {
        await _upstream.CreateTerraformFeedAsync(UpstreamFeed);
        await _downstream.CreateTerraformFeedAsync(MirrorFeed, mirrorSource: $"http://localhost/feeds/{UpstreamFeed}");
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
