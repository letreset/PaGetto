using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using PaGetto.Core.Artifacts;
using PaGetto.Core.Authentication;
using PaGetto.Core.Entities;
using PaGetto.Core.Feeds;
using PaGetto.Core.Generic;
using PaGetto.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace PaGetto.Tests;

/// <summary>
/// Generic feeds in the web UI with user accounts: creating one, browsing its folders, a file's
/// page, uploading from the browser and deleting a file.
/// </summary>
public class WebUiGenericFeedTests : IDisposable
{
    private const string Password = "LocalPassword123!";
    private const string Feed = "files";

    private readonly PaGettoApplication _app;

    public WebUiGenericFeedTests(ITestOutputHelper output)
    {
        _app = new PaGettoApplication(output, null, dict =>
        {
            dict["Authentication:Mode"] = "Local";
        });
    }

    [Fact]
    public async Task AdminCreatesAGenericFeed()
    {
        await WebUiSession.SeedLocalUserAsync(_app, "admin", Password, isAdmin: true);
        using var admin = await WebUiSession.SignInAsync(_app, "admin", Password);

        using var response = await admin.PostFormAsync("/Admin/Feeds", "Create", new Dictionary<string, string>
        {
            { "NewSlug", Feed },
            { "NewName", "Release files" },
            { "NewType", nameof(FeedType.Generic) },
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(FeedType.Generic, (await GetFeedAsync(Feed)).Type);
        Assert.Contains("data-copy=\"http://localhost/feeds/files/files/\"", await response.Content.ReadAsStringAsync());

        var settings = await admin.GetStringAsync($"/Admin/Feeds/{Feed}/Settings");
        Assert.Contains("https://downloads.example.com/releases", settings);

        var connect = await admin.GetStringAsync($"/feeds/{Feed}/connect");
        Assert.Contains("curl --fail-with-body -u USERNAME:YOUR_TOKEN -T", connect);
    }

    [Fact]
    public async Task UserBrowsesFoldersAndAFile()
    {
        var feed = await CreateFeedAsync();
        await UploadAsync(feed, "Tools/1.0/tool.zip", [1, 2, 3]);
        await UploadAsync(feed, "readme.txt", [1]);

        var user = await WebUiSession.SeedLocalUserAsync(_app, "reader", Password);
        await GrantAsync(user.Id, feed.Id, canPush: false, canDelete: false);
        using var reader = await WebUiSession.SignInAsync(_app, "reader", Password);

        // The feed's home page is its root folder.
        using (var home = await reader.Client.GetAsync($"/feeds/{Feed}/"))
        {
            Assert.Equal(HttpStatusCode.Redirect, home.StatusCode);
            Assert.Equal($"/feeds/{Feed}/browse", home.Headers.Location?.OriginalString);
        }

        var root = await reader.GetStringAsync($"/feeds/{Feed}/browse");
        Assert.Contains("Tools/", root);
        Assert.Contains("readme.txt", root);
        Assert.DoesNotContain("generic-upload-form", root);

        var folder = await reader.GetStringAsync($"/feeds/{Feed}/browse/tools/1.0");
        Assert.Contains("tool.zip", folder);

        // The navigation and the breadcrumb lead to the root, not to the folder shown.
        Assert.Contains($"href=\"/feeds/{Feed}/browse\" class=\"active\">Files</a>", folder);
        // Routing lowercases links, and paths are matched regardless of case; the name keeps its case.
        Assert.Contains($"<a href=\"/feeds/{Feed}/browse/tools\">Tools</a>", folder);

        var file = await reader.GetStringAsync($"/feeds/{Feed}/browse/tools/1.0/TOOL.zip");
        Assert.Contains(MavenTestClient.Checksums([1, 2, 3])["sha256"], file);
        Assert.Contains(MavenTestClient.Checksums([1, 2, 3])["md5"], file);
        Assert.Contains("http://localhost/feeds/files/files/Tools/1.0/tool.zip", file);
        Assert.DoesNotContain("Delete file", file);

        // Links to the file as a package, e.g. from the recycle bin, lead to its page.
        using var artifact = await reader.Client.GetAsync($"/feeds/{Feed}/artifacts/tools%2F1.0%2Ftool.zip/latest");
        Assert.Equal(HttpStatusCode.Redirect, artifact.StatusCode);
        Assert.Equal($"/feeds/{Feed}/browse/tools/1.0/tool.zip", artifact.Headers.Location?.OriginalString);

        using var missing = await reader.Client.GetAsync($"/feeds/{Feed}/browse/unknown");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task UserWithPushPermissionUploadsFromTheBrowser()
    {
        var feed = await CreateFeedAsync();
        var user = await WebUiSession.SeedLocalUserAsync(_app, "publisher", Password);
        await GrantAsync(user.Id, feed.Id, canPush: true, canDelete: false);
        using var publisher = await WebUiSession.SignInAsync(_app, "publisher", Password);

        Assert.Contains("generic-upload-form", await publisher.GetStringAsync($"/feeds/{Feed}/browse"));

        // The page's script uploads each file with the session's cookie.
        using var upload = await publisher.Client.PutAsync($"/feeds/{Feed}/files/docs/guide.pdf", new ByteArrayContent([1]));

        Assert.Equal(HttpStatusCode.Created, upload.StatusCode);
        Assert.Contains("guide.pdf", await publisher.GetStringAsync($"/feeds/{Feed}/browse/docs"));
    }

    [Fact]
    public async Task UserWithDeletePermissionDeletesAFile()
    {
        var feed = await CreateFeedAsync();
        await UploadAsync(feed, "tools/a.zip", [1]);
        await UploadAsync(feed, "tools/b.zip", [2]);

        var user = await WebUiSession.SeedLocalUserAsync(_app, "manager", Password);
        await GrantAsync(user.Id, feed.Id, canPush: false, canDelete: true);
        using var manager = await WebUiSession.SignInAsync(_app, "manager", Password);

        var page = $"/feeds/{Feed}/browse/tools/a.zip";
        Assert.Contains("Delete file", await manager.GetStringAsync(page));

        using (var delete = await manager.PostFormAsync(page, "Delete", new Dictionary<string, string>()))
        {
            Assert.Equal(HttpStatusCode.Redirect, delete.StatusCode);
            Assert.Equal($"/feeds/{Feed}/browse/tools", delete.Headers.Location?.OriginalString);
        }

        using var scope = _app.Services.CreateScope();
        var artifacts = scope.ServiceProvider.GetRequiredService<IArtifactDatabase>();
        Assert.Null(await artifacts.FindVersionOrNullAsync(feed.Id, "tools/a.zip", GenericPath.Version, CancellationToken.None));
        Assert.NotNull(await artifacts.FindVersionOrNullAsync(feed.Id, "tools/b.zip", GenericPath.Version, CancellationToken.None));
    }

    private async Task<Feed> CreateFeedAsync()
    {
        using var scope = _app.Services.CreateScope();

        return await scope.ServiceProvider.GetRequiredService<IFeedService>()
            .CreateFeedAsync(new Feed { Slug = Feed, Name = Feed, Type = FeedType.Generic }, CancellationToken.None);
    }

    private async Task<Feed> GetFeedAsync(string slug)
    {
        using var scope = _app.Services.CreateScope();

        return await scope.ServiceProvider.GetRequiredService<IFeedService>().GetFeedBySlugAsync(slug, CancellationToken.None);
    }

    private async Task UploadAsync(Feed feed, string path, byte[] content)
    {
        using var scope = _app.Services.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<IGenericRepositoryService>();

        Assert.True(GenericPath.TryParse(path, isDirectory: false, out var genericPath));
        using var stream = new System.IO.MemoryStream(content);
        var result = await repository.PutAsync(feed, genericPath, stream, maxBytes: 1024 * 1024, CancellationToken.None);
        Assert.Equal(PaGetto.Core.Maven.MavenPutStatus.Success, result.Status);
    }

    private async Task GrantAsync(Guid userId, Guid feedId, bool canPush, bool canDelete)
    {
        using var scope = _app.Services.CreateScope();
        var permissions = scope.ServiceProvider.GetRequiredService<IPermissionService>();

        await permissions.GrantPermissionAsync(
            userId, PrincipalType.User, feedId, canPush: canPush, canPull: true, CancellationToken.None, canDelete: canDelete);
    }

    public void Dispose()
    {
        _app.Dispose();
    }
}
