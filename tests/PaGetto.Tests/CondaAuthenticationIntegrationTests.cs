using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using PaGetto.Core.Authentication;
using PaGetto.Core.Entities;
using PaGetto.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace PaGetto.Tests;

/// <summary>
/// The conda channel of a conda feed with user accounts: conda and mamba send the credentials of
/// the channel URL as Basic authentication, pixi those of its host, with a personal access token as
/// the password (or as a bearer token).
/// </summary>
public class CondaAuthenticationIntegrationTests : IDisposable
{
    private const string Feed = "conda";

    private readonly PaGettoApplication _app;
    private readonly HttpClient _client;

    public CondaAuthenticationIntegrationTests(ITestOutputHelper output)
    {
        _app = new PaGettoApplication(output, null, dict =>
        {
            dict["Authentication:Mode"] = "Local";
        });
        _client = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
    }

    [Theory]
    [InlineData("feeds/conda/conda/noarch/repodata.json")]
    [InlineData("feeds/conda/conda/noarch/repodata.json.zst")]
    [InlineData("feeds/conda/conda/noarch/hello-1.0-0.conda")]
    // Feeds that don't exist answer the same, so feeds can't be probed.
    [InlineData("feeds/missing/conda/noarch/repodata.json")]
    public async Task AnonymousRequestIsChallengedForCredentials(string path)
    {
        await _app.CreateCondaFeedAsync(Feed);

        using var response = await _client.GetAsync(path);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Basic realm=\"PaGetto\"", response.Headers.WwwAuthenticate.ToString());
    }

    [Theory]
    [InlineData("__token__")]
    [InlineData("publisher")]
    public async Task UserWithPushPermissionUploadsAndInstallsWithAToken(string username)
    {
        var feed = await _app.CreateCondaFeedAsync(Feed);
        var token = await CreateUserAsync(feed, "publisher", canPull: true, canPush: true);
        _client.UseBasicCredentials(username, token);

        using var upload = await _client.UploadCondaPackageAsync(Feed, "hello", "1.0");
        var index = await _client.GetRepodataAsync(Feed);
        using var package = await _client.GetAsync($"feeds/{Feed}/conda/noarch/hello-1.0-0.conda");

        Assert.Equal(HttpStatusCode.Created, upload.StatusCode);
        Assert.NotNull(index["packages.conda"]!["hello-1.0-0.conda"]);
        Assert.Equal(HttpStatusCode.OK, package.StatusCode);
    }

    [Fact]
    public async Task ABearerTokenIsAccepted()
    {
        var feed = await _app.CreateCondaFeedAsync(Feed);
        var token = await CreateUserAsync(feed, "publisher", canPull: true, canPush: true);
        _client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

        using var upload = await _client.UploadCondaPackageAsync(Feed, "hello", "1.0");
        using var index = await _client.GetAsync($"feeds/{Feed}/conda/noarch/repodata.json");

        Assert.Equal(HttpStatusCode.Created, upload.StatusCode);
        Assert.Equal(HttpStatusCode.OK, index.StatusCode);
    }

    [Fact]
    public async Task PullOnlyUserCanInstallButNotUpload()
    {
        var feed = await _app.CreateCondaFeedAsync(Feed);
        _client.UseBasicCredentials("__token__", await CreateUserAsync(feed, "publisher", canPull: true, canPush: true));
        using (await _client.UploadCondaPackageAsync(Feed, "hello", "1.0"))
        {
        }

        _client.UseBasicCredentials("__token__", await CreateUserAsync(feed, "reader", canPull: true));
        using var package = await _client.GetAsync($"feeds/{Feed}/conda/noarch/hello-1.0-0.conda");
        using var upload = await _client.UploadCondaPackageAsync(Feed, "hello", "2.0");

        Assert.Equal(HttpStatusCode.OK, package.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, upload.StatusCode);
        Assert.Contains("permission", await upload.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task TokenOfAUserWithoutPullPermissionIsNotFound()
    {
        var feed = await _app.CreateCondaFeedAsync(Feed);
        _client.UseBasicCredentials("__token__", await CreateUserAsync(feed, "stranger", canPull: false));

        using var response = await _client.GetAsync($"feeds/{Feed}/conda/noarch/repodata.json");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    /// <summary>
    /// Creates a local account with the given permissions on the feed.
    /// </summary>
    /// <returns>A personal access token of the account.</returns>
    private async Task<string> CreateUserAsync(Feed feed, string accountName, bool canPull, bool canPush = false)
    {
        using var scope = _app.Services.CreateScope();
        var userService = scope.ServiceProvider.GetRequiredService<IUserService>();
        var permissionService = scope.ServiceProvider.GetRequiredService<IPermissionService>();
        var tokenService = scope.ServiceProvider.GetRequiredService<ITokenService>();

        var user = await userService.CreateLocalUserAsync(
            accountName, accountName, null, "TestPassword123!", canLoginToUI: false, createdByUserId: null, CancellationToken.None);

        if (canPull || canPush)
        {
            await permissionService.GrantPermissionAsync(
                user.Id, PrincipalType.User, feed.Id, canPush: canPush, canPull: canPull, CancellationToken.None);
        }

        var token = await tokenService.CreateTokenAsync(user.Id, "conda", DateTime.UtcNow.AddDays(1), CancellationToken.None);
        return token.PlaintextToken;
    }

    public void Dispose()
    {
        _client.Dispose();
        _app.Dispose();
    }
}
