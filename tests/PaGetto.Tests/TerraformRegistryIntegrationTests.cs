using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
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
/// The module and provider registry protocols, the provider network mirror protocol and the
/// uploads of a Terraform feed, as Terraform, OpenTofu and the Connect page's commands use them.
/// </summary>
public class TerraformRegistryIntegrationTests : IDisposable
{
    private const string Feed = "infra";
    private const string Module = "acme/network/aws";

    private readonly ITestOutputHelper _output;
    private PaGettoApplication _app;
    private HttpClient _client;

    public TerraformRegistryIntegrationTests(ITestOutputHelper output)
    {
        _output = output;
        _app = new PaGettoApplication(output);
        _client = _app.CreateClient();
    }

    [Fact]
    public async Task ServesAnUploadedModule()
    {
        await _app.CreateTerraformFeedAsync(Feed);
        var archive = TerraformTestClient.ModuleArchive();
        await _client.PublishModuleAsync(Feed, "Acme/network/aws", "1.0.0", archive);
        await _client.PublishModuleAsync(Feed, Module, "1.1.0");

        var versions = await GetJsonAsync(TerraformTestClient.ModuleUrl(Feed, Module, "versions"));
        Assert.Equal(
            ["1.1.0", "1.0.0"],
            versions["modules"]![0]!["versions"]!.AsArray().Select(v => v!["version"]!.GetValue<string>()));

        using var download = await _client.GetAsync(TerraformTestClient.ModuleUrl(Feed, Module, "1.0.0/download"));
        Assert.Equal(HttpStatusCode.NoContent, download.StatusCode);
        var location = Assert.Single(download.Headers.GetValues("X-Terraform-Get"));
        Assert.EndsWith("/Acme-network-aws-1.0.0.tar.gz", location);

        // The archive is downloaded without credentials, as Terraform does.
        using var anonymous = _app.CreateClient();
        Assert.Equal(archive, await anonymous.GetByteArrayAsync(TerraformTestClient.Local(location)));

        var stored = (await GetStoredVersionsAsync()).Single(v => v.Version == "1.0.0");
        Assert.Equal("acme/network/aws", stored.Artifact.Name);
        Assert.Equal(1, stored.Downloads);
        Assert.True(stored.HasReadme);
    }

    [Fact]
    public async Task TakesAModuleArchiveSentAsAForm()
    {
        // curl --data-binary sends application/x-www-form-urlencoded unless told otherwise.
        await _app.CreateTerraformFeedAsync(Feed);
        var content = new ByteArrayContent(TerraformTestClient.ModuleArchive());
        content.Headers.ContentType = new MediaTypeHeaderValue("application/x-www-form-urlencoded");

        using var response = await _client.PutAsync(TerraformTestClient.ModuleUrl(Feed, Module, "1.0.0"), content);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task RefusesAModuleVersionThatExists()
    {
        await _app.CreateTerraformFeedAsync(Feed);
        await _client.PublishModuleAsync(Feed, Module, "1.0.0");

        using var again = await _client.PutAsync(TerraformTestClient.ModuleUrl(Feed, Module, "1.0.0"), new ByteArrayContent(TerraformTestClient.ModuleArchive("# Changed")));

        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Contains("already exists", await again.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task RefusesAModuleArchiveWithoutConfiguration()
    {
        await _app.CreateTerraformFeedAsync(Feed);

        using var response = await _client.PutAsync(TerraformTestClient.ModuleUrl(Feed, Module, "1.0.0"), new ByteArrayContent([1, 2, 3]));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains(".tar.gz or .zip", (await response.Content.ReadAsStringAsync()));
    }

    [Fact]
    public async Task ServesAnUploadedProvider()
    {
        await _app.CreateTerraformFeedAsync(Feed);
        await _client.PublishProviderAsync(Feed, "acme", "example", "1.0.0");

        var versions = await GetJsonAsync(TerraformTestClient.ProviderUrl(Feed, "acme/example", "versions"));
        var version = Assert.Single(versions["versions"]!.AsArray())!;
        Assert.Equal("1.0.0", version["version"]!.GetValue<string>());
        Assert.Equal("6.0", Assert.Single(version["protocols"]!.AsArray())!.GetValue<string>());
        Assert.Equal(2, version["platforms"]!.AsArray().Count);

        var package = await GetJsonAsync(TerraformTestClient.ProviderUrl(Feed, "acme/example", "1.0.0/download/linux/amd64"));
        var zip = TerraformTestClient.ProviderPackage("example", "1.0.0", "linux_amd64");
        Assert.Equal("terraform-provider-example_1.0.0_linux_amd64.zip", package["filename"]!.GetValue<string>());
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(zip)), package["shasum"]!.GetValue<string>());
        var key = Assert.Single(package["signing_keys"]!["gpg_public_keys"]!.AsArray())!;
        Assert.Equal(TerraformTestClient.KeyId, key["key_id"]!.GetValue<string>());
        Assert.StartsWith("-----BEGIN PGP PUBLIC KEY BLOCK-----", key["ascii_armor"]!.GetValue<string>());

        using var anonymous = _app.CreateClient();
        Assert.Equal(zip, await anonymous.GetByteArrayAsync(TerraformTestClient.Local(package["download_url"]!.GetValue<string>())));
        Assert.Contains("terraform-provider-example_1.0.0_darwin_arm64.zip", await anonymous.GetStringAsync(TerraformTestClient.Local(package["shasums_url"]!.GetValue<string>())));
        Assert.Equal([1, 2, 3], await anonymous.GetByteArrayAsync(TerraformTestClient.Local(package["shasums_signature_url"]!.GetValue<string>())));

        using var missing = await _client.GetAsync(TerraformTestClient.ProviderUrl(Feed, "acme/example", "1.0.0/download/windows/amd64"));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Contains("errors", await missing.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task RefusesAProviderWhosePackagesDoNotMatchTheChecksums()
    {
        await _app.CreateTerraformFeedAsync(Feed);
        using var form = TerraformTestClient.ProviderUpload("example", "1.0.0", (sums, _) => sums.Replace(sums[..64], new string('0', 64)));

        using var response = await _client.PostAsync(TerraformTestClient.ProviderUrl(Feed, "acme/example", "1.0.0"), form);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("has no line for", await response.Content.ReadAsStringAsync());
        Assert.Empty(await GetStoredVersionsAsync());
    }

    [Fact]
    public async Task ServesProvidersAsANetworkMirror()
    {
        await _app.CreateTerraformFeedAsync(Feed);
        await _client.PublishProviderAsync(Feed, "acme", "example", "1.0.0");

        var index = await GetJsonAsync($"feeds/{Feed}/terraform/mirror/v1/registry.example.com/acme/example/index.json");
        Assert.Equal("1.0.0", Assert.Single(index["versions"]!.AsObject()).Key);

        var archives = (await GetJsonAsync($"feeds/{Feed}/terraform/mirror/v1/registry.example.com/acme/example/1.0.0.json"))["archives"]!.AsObject();
        var linux = archives["linux_amd64"]!;
        var zip = TerraformTestClient.ProviderPackage("example", "1.0.0", "linux_amd64");
        Assert.Equal("zh:" + Convert.ToHexStringLower(SHA256.HashData(zip)), Assert.Single(linux["hashes"]!.AsArray())!.GetValue<string>());
        Assert.Equal(zip, await _client.GetByteArrayAsync(TerraformTestClient.Local(linux["url"]!.GetValue<string>())));
        Assert.Equal(2, archives.Count);
    }

    [Fact]
    public async Task TheDiscoveryDocumentAtTheRootPointsAtTheOnlyTerraformFeed()
    {
        await _app.CreateTerraformFeedAsync(Feed);

        var root = await GetJsonAsync(".well-known/terraform.json");
        var feed = await GetJsonAsync($"feeds/{Feed}/.well-known/terraform.json");

        Assert.Equal($"/feeds/{Feed}/terraform/modules/v1/", root["modules.v1"]!.GetValue<string>());
        Assert.Equal($"/feeds/{Feed}/terraform/providers/v1/", root["providers.v1"]!.GetValue<string>());
        Assert.Equal(root.ToJsonString(), feed.ToJsonString());
    }

    [Fact]
    public async Task TheDiscoveryDocumentAtTheRootNeedsTheSettingWithSeveralTerraformFeeds()
    {
        await _app.CreateTerraformFeedAsync(Feed);
        await _app.CreateTerraformFeedAsync("other");

        using (var response = await _client.GetAsync(".well-known/terraform.json"))
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        _client.Dispose();
        _app.Dispose();
        _app = new PaGettoApplication(_output, null, dict => dict["TerraformRegistryFeed"] = "other");
        _client = _app.CreateClient();
        await _app.CreateTerraformFeedAsync(Feed);
        await _app.CreateTerraformFeedAsync("other");

        Assert.Equal("/feeds/other/terraform/modules/v1/", (await GetJsonAsync(".well-known/terraform.json"))["modules.v1"]!.GetValue<string>());
    }

    [Fact]
    public async Task ADownloadLinkWithAnInvalidTokenIsNotFound()
    {
        await _app.CreateTerraformFeedAsync(Feed);

        using var response = await _client.GetAsync($"feeds/{Feed}/terraform/files/not-a-token/file.zip");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private async Task<JsonObject> GetJsonAsync(string url)
    {
        using var response = await _client.GetAsync(url);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"GET {url}: {(int)response.StatusCode} {body}");

        return JsonNode.Parse(body)!.AsObject();
    }

    private async Task<ArtifactVersion[]> GetStoredVersionsAsync()
    {
        using var scope = _app.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<IContext>();

        return await context.ArtifactVersions.AsNoTracking().Include(v => v.Artifact).Include(v => v.Files).ToArrayAsync();
    }

    public void Dispose()
    {
        _client.Dispose();
        _app.Dispose();
    }
}
