using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using PaGetto.Core.Authentication;
using PaGetto.Core.Conan;
using PaGetto.Core.Entities;
using PaGetto.Core.Feeds;
using PaGetto.Core.Maven;
using PaGetto.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace PaGetto.Tests;

/// <summary>
/// Conan feeds in the web UI with user accounts: creating one, its Connect page, and the page of a
/// recipe version with its revisions and binaries.
/// </summary>
public class WebUiConanFeedTests : IDisposable
{
    private const string Password = "LocalPassword123!";

    private readonly PaGettoApplication _app;

    public WebUiConanFeedTests(ITestOutputHelper output)
    {
        _app = new PaGettoApplication(output, null, dict =>
        {
            dict["Authentication:Mode"] = "Local";
        });
    }

    [Fact]
    public async Task AdminCreatesAConanFeed()
    {
        await WebUiSession.SeedLocalUserAsync(_app, "admin", Password, isAdmin: true);
        using var admin = await WebUiSession.SignInAsync(_app, "admin", Password);

        using var response = await admin.PostFormAsync("/Admin/Feeds", "Create", new Dictionary<string, string>
        {
            { "NewSlug", "cpp" },
            { "NewName", "C and C++" },
            { "NewType", nameof(FeedType.Conan) },
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("data-copy=\"http://localhost/feeds/cpp/conan\"", await response.Content.ReadAsStringAsync());

        var settings = await admin.GetStringAsync("/Admin/Feeds/cpp/Settings");
        Assert.Contains("https://center2.conan.io", settings);

        var connect = await admin.GetStringAsync("/feeds/cpp/connect");
        Assert.Contains("conan remote add cpp http://localhost/feeds/cpp/conan", connect);
        Assert.Contains("conan remote login cpp admin -p YOUR_TOKEN", connect);
    }

    [Fact]
    public async Task RecipePageShowsTheRevisionsAndBinaries()
    {
        var feed = await CreateFeedAsync("cpp");
        await PublishAsync(feed);

        var user = await WebUiSession.SeedLocalUserAsync(_app, "reader", Password);
        await GrantAsync(user.Id, feed.Id);
        using var reader = await WebUiSession.SignInAsync(_app, "reader", Password);

        var html = await reader.GetStringAsync("/feeds/cpp/artifacts/hello/1.0");

        Assert.Contains("Says hello", html);
        Assert.Contains("MIT", html);
        Assert.Contains(ConanTestClient.RecipeRevision, html);
        Assert.Contains(ConanTestClient.PackageId[..12], html);
        Assert.Contains("x86_64, Linux", html);
        Assert.Contains("shared=False", html);
        Assert.Contains("conan install --requires=\\u0022hello/1.0\\u0022 -r cpp", html);

        // The feed's list offers the same command.
        var index = await reader.GetStringAsync("/feeds/cpp");
        Assert.Contains("conan install --requires=&quot;hello/1.0&quot; -r cpp", index);
    }

    private async Task<Feed> CreateFeedAsync(string slug)
    {
        using var scope = _app.Services.CreateScope();

        return await scope.ServiceProvider.GetRequiredService<IFeedService>()
            .CreateFeedAsync(new Feed { Slug = slug, Name = slug, Type = FeedType.Conan }, CancellationToken.None);
    }

    private async Task PublishAsync(Feed feed)
    {
        using var scope = _app.Services.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<IConanRepositoryService>();
        Assert.True(ConanReference.TryCreate("hello", "1.0", "_", "_", out var reference));

        const string revision = ConanTestClient.RecipeRevision;
        foreach (var (file, content) in new[]
        {
            (ConanStoredFile.ForRecipe(revision, ConanStoredFile.RecipeFile), ConanTestClient.Conanfile),
            (ConanStoredFile.ForRecipe(revision, ConanStoredFile.ManifestFile), "1\n"),
            (ConanStoredFile.ForPackage(revision, ConanTestClient.PackageId, ConanTestClient.PackageRevision, ConanStoredFile.InfoFile), ConanTestClient.Info),
            (ConanStoredFile.ForPackage(revision, ConanTestClient.PackageId, ConanTestClient.PackageRevision, ConanStoredFile.ManifestFile), "1\n"),
        })
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(content));
            var result = await repository.PutFileAsync(feed, reference, file, stream, maxBytes: 1024 * 1024, CancellationToken.None);
            Assert.Equal(MavenPutStatus.Success, result.Status);
        }
    }

    private async Task GrantAsync(Guid userId, Guid feedId)
    {
        using var scope = _app.Services.CreateScope();
        var permissions = scope.ServiceProvider.GetRequiredService<IPermissionService>();

        await permissions.GrantPermissionAsync(
            userId, PrincipalType.User, feedId, canPush: false, canPull: true, CancellationToken.None, canDelete: false);
    }

    public void Dispose()
    {
        _app.Dispose();
    }
}
