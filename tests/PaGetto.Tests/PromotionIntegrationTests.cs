using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PaGetto.Core.Entities;
using PaGetto.Core.Quarantine;
using PaGetto.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace PaGetto.Tests;

/// <summary>
/// Promoting a version between two npm feeds through <c>POST {feed}/api/v1/promote</c>.
/// </summary>
public class PromotionIntegrationTests : IDisposable
{
    private const string Staging = "staging";
    private const string Release = "release";
    private const string Package = "promoted-pkg";

    private readonly PaGettoApplication _app;
    private readonly HttpClient _client;

    public PromotionIntegrationTests(ITestOutputHelper output)
    {
        _app = new PaGettoApplication(output);
        _client = _app.CreateClient();
    }

    [Fact]
    public async Task CopiesTheVersionWithItsContent()
    {
        await SetUpAsync();

        using var response = await PromoteAsync(Release, move: false);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var source = await _client.GetByteArrayAsync(TarballUrl(Staging));
        var copy = await _client.GetByteArrayAsync(TarballUrl(Release));
        Assert.Equal(source, copy);

        var versions = await GetStoredVersionsAsync();
        Assert.Equal(2, versions.Length);
        Assert.Single(versions.Select(v => v.ContentHash).Distinct());
        Assert.Single(versions.Select(v => v.MetadataJson).Distinct());

        var audit = Assert.Single(await GetAuditEventsAsync(PromotionService.PromotedEvent));
        Assert.Equal(Release, audit.Feed);
        Assert.Contains(Staging, audit.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MovesTheVersion()
    {
        await SetUpAsync();

        using var response = await PromoteAsync(Release, move: true);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var source = await _client.GetAsync(TarballUrl(Staging));
        Assert.Equal(HttpStatusCode.NotFound, source.StatusCode);
        using var copy = await _client.GetAsync(TarballUrl(Release));
        Assert.Equal(HttpStatusCode.OK, copy.StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PromotesAGenericFile(bool move)
    {
        const string path = "tools/app.zip";
        byte[] content = [1, 2, 3];
        await _app.CreateGenericFeedAsync(Staging);
        await _app.CreateGenericFeedAsync(Release);
        await _client.UploadAsync(Staging, path, content);
        var stored = Assert.Single(await GetStoredVersionsAsync(path));
        Assert.NotNull(stored.ContentHash);

        using var response = await PromoteAsync(path, stored.Version, Release, move);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(content, await _client.GetByteArrayAsync(GenericTestClient.Url(Release, path)));
        using var source = await _client.GetAsync(GenericTestClient.Url(Staging, path));
        Assert.Equal(move ? HttpStatusCode.NotFound : HttpStatusCode.OK, source.StatusCode);
        Assert.All(await GetStoredVersionsAsync(path), v => Assert.Equal((stored.ContentHash, stored.Size), (v.ContentHash, v.Size)));
    }

    [Fact]
    public async Task PromotesATerraformModule()
    {
        const string module = "acme/network/aws";
        await _app.CreateTerraformFeedAsync(Staging);
        await _app.CreateTerraformFeedAsync(Release);
        var archive = TerraformTestClient.ModuleArchive();
        await _client.PublishModuleAsync(Staging, module, "1.0.0", archive);
        var stored = Assert.Single(await GetStoredVersionsAsync(module));
        Assert.NotNull(stored.ContentHash);

        using var response = await PromoteAsync(module, "1.0.0", Release, move: false);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var download = await _client.GetAsync(TerraformTestClient.ModuleUrl(Release, module, "1.0.0/download"));
        var location = Assert.Single(download.Headers.GetValues("X-Terraform-Get"));
        Assert.Equal(archive, await _client.GetByteArrayAsync(TerraformTestClient.Local(location)));

        var versions = await GetStoredVersionsAsync(module);
        Assert.Equal(2, versions.Length);
        Assert.All(versions, v => Assert.Equal((stored.ContentHash, stored.Size, true), (v.ContentHash, v.Size, v.HasReadme)));
    }

    [Fact]
    public async Task RefusesAVersionTheTargetHas()
    {
        await SetUpAsync();
        using (var first = await PromoteAsync(Release, move: false))
        {
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        }

        using var second = await PromoteAsync(Release, move: false);

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
    }

    [Fact]
    public async Task RefusesAFeedOfAnotherType()
    {
        await SetUpAsync();

        using var response = await PromoteAsync("default", move: false);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task AnswersMissingFieldsAsNotFound()
    {
        await SetUpAsync();

        using var noTarget = await _client.PostAsJsonAsync($"feeds/{Staging}/api/v1/promote", new { packageId = Package, version = "1.0.0" });
        using var noPackage = await _client.PostAsJsonAsync($"feeds/{Staging}/api/v1/promote", new { targetFeed = Release });

        Assert.Equal(HttpStatusCode.NotFound, noTarget.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, noPackage.StatusCode);
    }

    [Fact]
    public async Task AppliesTheTargetFeedsPolicies()
    {
        await SetUpAsync(configureRelease: f => f.QuarantineMaliciousPackages = true);
        using (var scope = _app.Services.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<IContext>();
            context.MaliciousPackages.Add(new MaliciousPackage
            {
                Ecosystem = "npm",
                Name = Package,
                AdvisoryId = "MAL-2099-0003",
                ModifiedUtc = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            });
            await context.SaveChangesAsync(CancellationToken.None);
        }

        using var response = await PromoteAsync(Release, move: false);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var copy = await _client.GetAsync(TarballUrl(Release));
        Assert.Equal(HttpStatusCode.NotFound, copy.StatusCode);
    }

    public void Dispose()
    {
        _client.Dispose();
        _app.Dispose();
    }

    private static string TarballUrl(string feed)
    {
        return $"feeds/{feed}/npm/{Package}/-/{Package}-1.0.0.tgz";
    }

    private async Task SetUpAsync(Action<Feed> configureRelease = null)
    {
        await _app.CreateNpmFeedAsync(Staging);
        await _app.CreateNpmFeedAsync(Release, configure: configureRelease);

        using var publish = await _client.PublishAsync(Staging, Package, "1.0.0");
        publish.EnsureSuccessStatusCode();
    }

    private Task<HttpResponseMessage> PromoteAsync(string target, bool move)
    {
        return PromoteAsync(Package, "1.0.0", target, move);
    }

    private Task<HttpResponseMessage> PromoteAsync(string package, string version, string target, bool move)
    {
        return _client.PostAsJsonAsync(
            $"feeds/{Staging}/api/v1/promote",
            new { packageId = package, version, targetFeed = target, move });
    }

    private async Task<ArtifactVersion[]> GetStoredVersionsAsync(string package = Package)
    {
        using var scope = _app.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<IContext>();
        return await context.ArtifactVersions.Where(v => v.Artifact.Name == package).ToArrayAsync();
    }

    private async Task<AuditEvent[]> GetAuditEventsAsync(string eventName)
    {
        using var scope = _app.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<IContext>();
        return await context.AuditEvents.Where(e => e.Event == eventName).ToArrayAsync();
    }
}
