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
/// A Conan feed with user accounts: <c>conan remote login</c> sends a username and a personal access
/// token with Basic authentication, keeps the answer as its token and sends it as a bearer token;
/// each change needs its permission.
/// </summary>
public class ConanAuthenticationIntegrationTests : IDisposable
{
    private const string Feed = "cpp";
    private const string Hello = "hello/1.0/_/_";
    private const string Password = "TestPassword123!";

    private readonly PaGettoApplication _app;
    private readonly HttpClient _client;

    public ConanAuthenticationIntegrationTests(ITestOutputHelper output)
    {
        _app = new PaGettoApplication(output, null, dict =>
        {
            dict["Authentication:Mode"] = "Local";
        });
        _client = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
    }

    [Theory]
    [InlineData("feeds/cpp/conan/v1/ping")]
    [InlineData("feeds/cpp/conan/v2/conans/hello/1.0/_/_/latest")]
    // Feeds that don't exist answer the same, so feeds can't be probed.
    [InlineData("feeds/missing/conan/v2/conans/hello/1.0/_/_/latest")]
    public async Task AnonymousRequestIsChallenged(string path)
    {
        await _app.CreateConanFeedAsync(Feed);

        using var response = await _client.GetAsync(path);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task SignInWithATokenAnswersTheTokenForLaterRequests()
    {
        var feed = await _app.CreateConanFeedAsync(Feed);
        var token = await CreateUserAsync(feed, "publisher", canPush: true, canDelete: false);

        var signIn = await SignInAsync("publisher", token);
        Assert.Equal(HttpStatusCode.OK, signIn.StatusCode);
        Assert.Equal(token, signIn.Body);

        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", signIn.Body);
        Assert.Equal("publisher", await _client.GetStringAsync($"feeds/{Feed}/conan/v2/users/check_credentials"));
        await _client.UploadConanRecipeAsync(Feed, Hello);
    }

    [Fact]
    public async Task SignInWithAPasswordIsRefused()
    {
        var feed = await _app.CreateConanFeedAsync(Feed);
        await CreateUserAsync(feed, "publisher", canPush: true, canDelete: false);

        var signIn = await SignInAsync("publisher", Password);

        Assert.Equal(HttpStatusCode.Unauthorized, signIn.StatusCode);
        Assert.Contains("personal access token", signIn.Body);
    }

    [Fact]
    public async Task EachChangeNeedsItsPermission()
    {
        var feed = await _app.CreateConanFeedAsync(Feed);
        var publisher = await CreateUserAsync(feed, "publisher", canPush: true, canDelete: false);
        var reader = await CreateUserAsync(feed, "reader", canPush: false, canDelete: false);
        var manager = await CreateUserAsync(feed, "manager", canPush: false, canDelete: true);

        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", publisher);
        await _client.UploadConanRecipeAsync(Feed, Hello);
        using (var deleteWithoutPermission = await _client.DeleteAsync(ConanTestClient.Url(Feed, Hello)))
        {
            Assert.Equal(HttpStatusCode.Forbidden, deleteWithoutPermission.StatusCode);
        }

        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", reader);
        Assert.Contains(ConanTestClient.RecipeRevision, await _client.GetStringAsync(ConanTestClient.Url(Feed, Hello, "latest")));
        using (var upload = await _client.PutAsync(ConanTestClient.Url(Feed, "other/1.0/_/_", $"revisions/{ConanTestClient.RecipeRevision}/files/conanfile.py"), new ByteArrayContent([1])))
        {
            Assert.Equal(HttpStatusCode.Forbidden, upload.StatusCode);
            Assert.Contains("permission", await upload.Content.ReadAsStringAsync());
        }

        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", manager);
        using var delete = await _client.DeleteAsync(ConanTestClient.Url(Feed, Hello));
        Assert.Equal(HttpStatusCode.OK, delete.StatusCode);
    }

    private async Task<(HttpStatusCode StatusCode, string Body)> SignInAsync(string username, string password)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"feeds/{Feed}/conan/v2/users/authenticate");
        request.Headers.Authorization = new AuthenticationHeaderValue(
            "Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password}")));

        using var response = await _client.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    /// <summary>
    /// Creates a local account that can read the feed, with the given other permissions.
    /// </summary>
    /// <returns>The account's personal access token.</returns>
    private async Task<string> CreateUserAsync(Feed feed, string username, bool canPush, bool canDelete)
    {
        using var scope = _app.Services.CreateScope();
        var userService = scope.ServiceProvider.GetRequiredService<IUserService>();
        var permissionService = scope.ServiceProvider.GetRequiredService<IPermissionService>();
        var tokenService = scope.ServiceProvider.GetRequiredService<ITokenService>();

        var user = await userService.CreateLocalUserAsync(
            username, username, null, Password, canLoginToUI: false, createdByUserId: null, CancellationToken.None);

        await permissionService.GrantPermissionAsync(
            user.Id, PrincipalType.User, feed.Id, canPush: canPush, canPull: true, CancellationToken.None, canDelete: canDelete);

        var token = await tokenService.CreateTokenAsync(user.Id, "conan", DateTime.UtcNow.AddDays(1), CancellationToken.None);
        return token.PlaintextToken;
    }

    public void Dispose()
    {
        _client.Dispose();
        _app.Dispose();
    }
}
