using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using PaGetto.Core.Authentication;
using PaGetto.Core.Conda;
using PaGetto.Core.Entities;
using PaGetto.Core.Tests.Support;
using PaGetto.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace PaGetto.Tests;

/// <summary>
/// Conda feeds in the web UI with user accounts: creating one, its Connect page, and the page of a
/// version with its package files.
/// </summary>
public class WebUiCondaFeedTests : IDisposable
{
    private const string Password = "LocalPassword123!";

    private readonly PaGettoApplication _app;

    public WebUiCondaFeedTests(ITestOutputHelper output)
    {
        _app = new PaGettoApplication(output, null, dict =>
        {
            dict["Authentication:Mode"] = "Local";
        });
    }

    [Fact]
    public async Task AdminCreatesACondaFeed()
    {
        await WebUiSession.SeedLocalUserAsync(_app, "admin", Password, isAdmin: true);
        using var admin = await WebUiSession.SignInAsync(_app, "admin", Password);

        using var response = await admin.PostFormAsync("/Admin/Feeds", "Create", new Dictionary<string, string>
        {
            { "NewSlug", "science" },
            { "NewName", "Data science" },
            { "NewType", nameof(FeedType.Conda) },
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("data-copy=\"http://localhost/feeds/science/conda\"", await response.Content.ReadAsStringAsync());

        var settings = await admin.GetStringAsync("/Admin/Feeds/science/Settings");
        Assert.Contains("https://conda.anaconda.org/conda-forge", settings);

        var connect = await admin.GetStringAsync("/feeds/science/connect");
        Assert.Contains("http://localhost/feeds/science/conda", connect);
        Assert.Contains("conda install -c http://__token__:YOUR_TOKEN@localhost/feeds/science/conda mypackage", connect);
        Assert.Contains("pixi auth login localhost --username __token__ --password YOUR_TOKEN", connect);
    }

    [Fact]
    public async Task PackagePageShowsTheFilesAndInstallCommands()
    {
        var feed = await _app.CreateCondaFeedAsync("science");
        await UploadAsync(feed, "hello", "1.0.0", "linux-64", "h1_0");
        await UploadAsync(feed, "hello", "1.0.0", "osx-arm64", "h2_0");

        var user = await WebUiSession.SeedLocalUserAsync(_app, "reader", Password);
        await GrantAsync(user.Id, feed.Id);
        using var reader = await WebUiSession.SignInAsync(_app, "reader", Password);

        var html = await reader.GetStringAsync("/feeds/science/artifacts/hello/1.0.0");

        Assert.Contains("The hello test package", html);
        Assert.Contains("MIT", html);
        Assert.Contains("https://example.com/hello", html);
        Assert.Contains("hello-1.0.0-h1_0.conda", html);
        Assert.Contains("osx-arm64", html);
        Assert.Contains("python", html);
        Assert.Contains("conda install -c http://localhost/feeds/science/conda hello=1.0.0", html);
        Assert.Contains("pixi add \\u0022hello==1.0.0\\u0022", html);

        // The feed's list offers the same command.
        var index = await reader.GetStringAsync("/feeds/science");
        Assert.Contains("conda install -c http://localhost/feeds/science/conda hello=1.0.0", index);
    }

    private async Task UploadAsync(Feed feed, string name, string version, string subdir, string build)
    {
        using var scope = _app.Services.CreateScope();
        var channel = scope.ServiceProvider.GetRequiredService<ICondaChannelService>();
        var package = CondaPackageBuilder.Create(name, version, build, subdir, depends: ["python >=3.12"]);

        using var stream = new MemoryStream(package);
        var result = await channel.UploadAsync(feed, subdir, CondaPackageBuilder.FileName(name, version, build), stream, maxBytes: 1024 * 1024, CancellationToken.None);
        Assert.Equal(CondaUploadStatus.Success, result.Status);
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
