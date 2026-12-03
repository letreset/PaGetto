using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using PaGetto.Core.Artifacts;
using PaGetto.Core.Authentication;
using PaGetto.Core.Entities;
using PaGetto.Core.Feeds;
using PaGetto.Core.Oci;
using PaGetto.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace PaGetto.Tests;

/// <summary>
/// OCI feeds in the web UI with user accounts: creating one, its repositories and the Connect page.
/// </summary>
public class WebUiOciFeedTests : IDisposable
{
    private const string Password = "LocalPassword123!";
    private const string Repository = "team/app";

    private readonly PaGettoApplication _app;

    public WebUiOciFeedTests(ITestOutputHelper output)
    {
        _app = new PaGettoApplication(output, null, dict =>
        {
            dict["Authentication:Mode"] = "Local";
        });
    }

    [Fact]
    public async Task AdminCreatesAnOciFeed()
    {
        await WebUiSession.SeedLocalUserAsync(_app, "admin", Password, isAdmin: true);
        using var admin = await WebUiSession.SignInAsync(_app, "admin", Password);

        using var response = await admin.PostFormAsync("/Admin/Feeds", "Create", new Dictionary<string, string>
        {
            { "NewSlug", "images" },
            { "NewName", "Images" },
            { "NewType", nameof(FeedType.Oci) },
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        // The list offers the registry prefix of the feed's repositories.
        Assert.Contains("data-copy=\"localhost/images\"", await response.Content.ReadAsStringAsync());

        var connect = await admin.GetStringAsync("/feeds/images/connect");
        Assert.Contains("docker login localhost -u YOUR_USERNAME -p YOUR_TOKEN", connect);
        Assert.Contains("helm push my-chart-0.1.0.tgz oci://localhost/images/charts --plain-http", connect);
    }

    [Fact]
    public async Task RepositoryPageShowsTagsLayersAndPullCommands()
    {
        var feed = await CreateFeedAsync("images");
        var digest = await PushImageAsync(feed);

        var user = await WebUiSession.SeedLocalUserAsync(_app, "manager", Password);
        await GrantAsync(user.Id, feed.Id);
        using var manager = await WebUiSession.SignInAsync(_app, "manager", Password);

        var index = await manager.GetStringAsync("/feeds/images");
        Assert.Contains(Repository, index);
        Assert.Contains(digest[..19], index);

        var page = $"/feeds/images/artifacts/{Uri.EscapeDataString(Repository)}";
        var html = await manager.GetStringAsync(page);
        Assert.Contains("docker pull localhost/images/team/app:1.0", html);
        Assert.Contains("Layers", html);
        Assert.Contains("application/vnd.oci.image.layer.v1.tar&#x2B;gzip", html);
        Assert.Contains("An example image", html);
        Assert.Contains("Apache-2.0", html);
        Assert.Contains($"Delete {digest[..19]}", html);
        Assert.DoesNotContain("Promote", html);

        using (var delete = await manager.PostFormAsync($"{page}/{digest}", "Delete", new Dictionary<string, string>()))
        {
            Assert.Equal(HttpStatusCode.Redirect, delete.StatusCode);
        }

        using var scope = _app.Services.CreateScope();
        var artifacts = scope.ServiceProvider.GetRequiredService<IArtifactDatabase>();
        Assert.Null(await artifacts.FindVersionOrNullAsync(feed.Id, Repository, digest, CancellationToken.None));
    }

    private async Task<Feed> CreateFeedAsync(string slug)
    {
        using var scope = _app.Services.CreateScope();

        return await scope.ServiceProvider.GetRequiredService<IFeedService>()
            .CreateFeedAsync(new Feed { Slug = slug, Name = slug, Type = FeedType.Oci }, CancellationToken.None);
    }

    /// <returns>The manifest's digest.</returns>
    private async Task<string> PushImageAsync(Feed feed)
    {
        using var scope = _app.Services.CreateScope();
        var registry = scope.ServiceProvider.GetRequiredService<IOciRegistryService>();

        var config = Encoding.UTF8.GetBytes("{\"os\":\"linux\"}");
        var layer = Encoding.UTF8.GetBytes("layer");
        foreach (var blob in new[] { config, layer })
        {
            using var stream = new MemoryStream(blob);
            var result = await registry.PutBlobAsync(feed, OciTestClient.Digest(blob), stream, CancellationToken.None);
            Assert.Equal(OciUploadStatus.Success, result.Status);
        }

        var manifest = OciTestClient.ImageManifest(config, layer).Replace(
            "\"layers\":",
            "\"annotations\":{\"org.opencontainers.image.description\":\"An example image\",\"org.opencontainers.image.licenses\":\"Apache-2.0\"},\"layers\":",
            StringComparison.Ordinal);
        var push = await registry.PushManifestAsync(feed, Repository, "1.0", Encoding.UTF8.GetBytes(manifest), OciTestClient.ImageManifestType, CancellationToken.None);
        Assert.Equal(OciManifestPushStatus.Success, push.Status);

        return push.Digest;
    }

    private async Task GrantAsync(Guid userId, Guid feedId)
    {
        using var scope = _app.Services.CreateScope();
        var permissions = scope.ServiceProvider.GetRequiredService<IPermissionService>();

        await permissions.GrantPermissionAsync(
            userId, PrincipalType.User, feedId, canPush: false, canPull: true, CancellationToken.None, canDelete: true);
    }

    public void Dispose()
    {
        _app.Dispose();
    }
}
