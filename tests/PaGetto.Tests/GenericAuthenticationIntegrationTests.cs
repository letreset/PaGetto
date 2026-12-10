using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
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
/// The files of a generic feed with user accounts: curl sends a username and a personal access token
/// with Basic authentication, and each change needs its permission.
/// </summary>
public class GenericAuthenticationIntegrationTests : IDisposable
{
    private const string Feed = "files";

    private readonly PaGettoApplication _app;
    private readonly HttpClient _client;

    public GenericAuthenticationIntegrationTests(ITestOutputHelper output)
    {
        _app = new PaGettoApplication(output, null, dict =>
        {
            dict["Authentication:Mode"] = "Local";
        });
        _client = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
    }

    [Theory]
    [InlineData("feeds/files/files/")]
    [InlineData("feeds/files/files/app.zip")]
    // Feeds that don't exist answer the same, so feeds can't be probed.
    [InlineData("feeds/missing/files/app.zip")]
    public async Task AnonymousRequestIsChallengedForBasicCredentials(string path)
    {
        await _app.CreateGenericFeedAsync(Feed);

        using var response = await _client.GetAsync(path);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Basic realm=\"PaGetto\"", response.Headers.WwwAuthenticate.ToString());
    }

    [Fact]
    public async Task TokenOfAUserWithoutPullPermissionIsNotFound()
    {
        var feed = await _app.CreateGenericFeedAsync(Feed);
        await SignInAsync(feed, "reader", canPull: false, canPush: false, canDelete: false);

        using var response = await _client.GetAsync(GenericTestClient.Url(Feed, ""));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task EachChangeNeedsItsPermission()
    {
        var feed = await _app.CreateGenericFeedAsync(Feed);
        await SignInAsync(feed, "publisher", canPull: true, canPush: true, canDelete: false);
        await _client.UploadAsync(Feed, "app.zip", [1]);
        using (var deleteWithoutPermission = await _client.DeleteAsync(GenericTestClient.Url(Feed, "app.zip")))
        {
            Assert.Equal(HttpStatusCode.Forbidden, deleteWithoutPermission.StatusCode);
        }

        await SignInAsync(feed, "reader", canPull: true, canPush: false, canDelete: false);
        Assert.Equal([1], await _client.GetByteArrayAsync(GenericTestClient.Url(Feed, "app.zip")));
        using (var upload = await _client.PutAsync(GenericTestClient.Url(Feed, "other.zip"), new ByteArrayContent([1])))
        {
            Assert.Equal(HttpStatusCode.Forbidden, upload.StatusCode);
            Assert.Contains("permission", await upload.Content.ReadAsStringAsync());
        }

        await SignInAsync(feed, "manager", canPull: true, canPush: false, canDelete: true);
        using var delete = await _client.DeleteAsync(GenericTestClient.Url(Feed, "app.zip"));
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
    }

    [Fact]
    public async Task SignedInUserGetsNotFoundForTheOtherEcosystems()
    {
        var feed = await _app.CreateGenericFeedAsync(Feed);
        await SignInAsync(feed, "reader", canPull: true, canPush: false, canDelete: false);

        using var nuget = await _client.GetAsync($"feeds/{Feed}/v3/index.json");
        using var maven = await _client.GetAsync($"feeds/{Feed}/maven2/com/example/my-lib/maven-metadata.xml");

        Assert.Equal(HttpStatusCode.NotFound, nuget.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, maven.StatusCode);
    }

    /// <summary>
    /// Creates a local account with the given permissions on the feed, and sends its username and
    /// personal access token with Basic authentication from now on, as curl -u does.
    /// </summary>
    private async Task SignInAsync(Feed feed, string username, bool canPull, bool canPush, bool canDelete)
    {
        using var scope = _app.Services.CreateScope();
        var userService = scope.ServiceProvider.GetRequiredService<IUserService>();
        var permissionService = scope.ServiceProvider.GetRequiredService<IPermissionService>();
        var tokenService = scope.ServiceProvider.GetRequiredService<ITokenService>();

        var user = await userService.CreateLocalUserAsync(
            username, username, null, "TestPassword123!", canLoginToUI: false, createdByUserId: null, CancellationToken.None);

        if (canPull || canPush || canDelete)
        {
            await permissionService.GrantPermissionAsync(
                user.Id, PrincipalType.User, feed.Id, canPush: canPush, canPull: canPull, CancellationToken.None, canDelete: canDelete);
        }

        var token = await tokenService.CreateTokenAsync(user.Id, "curl", DateTime.UtcNow.AddDays(1), CancellationToken.None);

        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{token.PlaintextToken}")));
    }

    public void Dispose()
    {
        _client.Dispose();
        _app.Dispose();
    }
}
