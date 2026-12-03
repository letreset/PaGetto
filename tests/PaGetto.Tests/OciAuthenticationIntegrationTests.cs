using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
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
/// The token flow of OCI feeds with user accounts: <c>/v2/</c> names the token endpoint, which
/// gives a token for a username and a password or a personal access token.
/// </summary>
public class OciAuthenticationIntegrationTests : IDisposable
{
    private const string Feed = "images";
    private const string Repository = Feed + "/app";

    private readonly PaGettoApplication _app;
    private readonly HttpClient _client;

    public OciAuthenticationIntegrationTests(ITestOutputHelper output)
    {
        _app = new PaGettoApplication(output, null, dict =>
        {
            dict["Authentication:Mode"] = "Local";
        });
        _client = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
    }

    [Theory]
    [InlineData("GET", "v2/")]
    [InlineData("GET", "v2/_catalog")]
    [InlineData("GET", "v2/images/app/manifests/1.0")]
    [InlineData("HEAD", "v2/images/app/blobs/sha256:0000000000000000000000000000000000000000000000000000000000000000")]
    [InlineData("POST", "v2/images/app/blobs/uploads/")]
    // Feeds that don't exist answer the same, so feeds can't be probed.
    [InlineData("GET", "v2/missing/app/tags/list")]
    public async Task AnonymousRequestIsChallengedWithTheTokenEndpoint(string method, string path)
    {
        await _app.CreateOciFeedAsync(Feed);

        using var response = await _client.SendAsync(new HttpRequestMessage(new HttpMethod(method), path));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Bearer realm=\"http://localhost/v2/token\",service=\"localhost\"", response.Headers.WwwAuthenticate.Single().ToString());
        Assert.Equal("registry/2.0", response.Headers.GetValues("Docker-Distribution-API-Version").Single());
    }

    [Fact]
    public async Task UserWithPushPermissionLogsInWithATokenPushesAndPulls()
    {
        var feed = await _app.CreateOciFeedAsync(Feed);
        var pat = await CreateUserAsync(feed, "builder", canPull: true, canPush: true);

        var token = await GetTokenAsync("builder", pat);
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using (var ping = await _client.GetAsync("/v2/"))
        {
            Assert.Equal(HttpStatusCode.OK, ping.StatusCode);
        }

        var digest = await _client.PushImageAsync(Repository, "1.0");
        using var pull = await _client.GetAsync($"/v2/{Repository}/manifests/1.0");
        Assert.Equal(HttpStatusCode.OK, pull.StatusCode);
        Assert.Equal(digest, pull.Headers.GetValues("Docker-Content-Digest").Single());

        Assert.Equal("""{"repositories":["images/app"]}""", await _client.GetStringAsync("/v2/_catalog"));
    }

    [Fact]
    public async Task UsernameAndPasswordAreAcceptedToo()
    {
        var feed = await _app.CreateOciFeedAsync(Feed);
        await CreateUserAsync(feed, "builder", canPull: true, canPush: true);

        var token = await GetTokenAsync("builder", "TestPassword123!");
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        await _client.PushImageAsync(Repository, "1.0");
    }

    [Fact]
    public async Task PullOnlyUserCanPullButNotPush()
    {
        var feed = await _app.CreateOciFeedAsync(Feed);
        var builder = await CreateUserAsync(feed, "builder", canPull: true, canPush: true);
        var reader = await CreateUserAsync(feed, "reader", canPull: true);

        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await GetTokenAsync("builder", builder));
        await _client.PushImageAsync(Repository, "1.0");

        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await GetTokenAsync("reader", reader));
        using (var pull = await _client.GetAsync($"/v2/{Repository}/manifests/1.0"))
        {
            Assert.Equal(HttpStatusCode.OK, pull.StatusCode);
        }

        using var push = await _client.PostAsync($"/v2/{Repository}/blobs/uploads/", null);
        Assert.Equal(HttpStatusCode.Forbidden, push.StatusCode);
        Assert.Contains("DENIED", await push.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        using var delete = await _client.DeleteAsync($"/v2/{Repository}/manifests/1.0");
        Assert.Equal(HttpStatusCode.Forbidden, delete.StatusCode);
    }

    [Fact]
    public async Task UserWithoutPullPermissionGetsNotFoundAndAnEmptyCatalog()
    {
        var feed = await _app.CreateOciFeedAsync(Feed);
        var builder = await CreateUserAsync(feed, "builder", canPull: true, canPush: true);
        var stranger = await CreateUserAsync(feed, "stranger", canPull: false);

        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await GetTokenAsync("builder", builder));
        await _client.PushImageAsync(Repository, "1.0");

        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await GetTokenAsync("stranger", stranger));
        using var pull = await _client.GetAsync($"/v2/{Repository}/manifests/1.0");
        Assert.Equal(HttpStatusCode.NotFound, pull.StatusCode);
        Assert.Equal("""{"repositories":[]}""", await _client.GetStringAsync("/v2/_catalog"));
    }

    [Fact]
    public async Task WrongCredentialsGetNoToken()
    {
        var feed = await _app.CreateOciFeedAsync(Feed);
        await CreateUserAsync(feed, "builder", canPull: true);

        using var request = new HttpRequestMessage(HttpMethod.Get, "/v2/token?service=localhost&scope=repository:images/app:pull");
        request.Headers.Authorization = Basic("builder", "wrong");
        using var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task AnonymousTokenCannotPullAProtectedFeed()
    {
        await _app.CreateOciFeedAsync(Feed);

        // A client without credentials asks for a token without them.
        var json = JsonNode.Parse(await _client.GetStringAsync("/v2/token?service=localhost&scope=repository:images/app:pull"))!;
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", json["token"]!.GetValue<string>());

        using var pull = await _client.GetAsync($"/v2/{Repository}/manifests/1.0");

        Assert.Equal(HttpStatusCode.Unauthorized, pull.StatusCode);
    }

    [Fact]
    public async Task ForgedTokenIsRejected()
    {
        await _app.CreateOciFeedAsync(Feed);
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "pgoci.forged");

        using var pull = await _client.GetAsync($"/v2/{Repository}/tags/list");

        Assert.Equal(HttpStatusCode.Unauthorized, pull.StatusCode);
    }

    private async Task<string> GetTokenAsync(string username, string password)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/v2/token?service=localhost&scope=repository:images/app:pull,push");
        request.Headers.Authorization = Basic(username, password);
        using var response = await _client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var json = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        Assert.Equal(3600, json["expires_in"]!.GetValue<int>());
        Assert.Equal(json["token"]!.GetValue<string>(), json["access_token"]!.GetValue<string>());
        return json["token"]!.GetValue<string>();
    }

    private static AuthenticationHeaderValue Basic(string username, string password)
    {
        return new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password}")));
    }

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

        var token = await tokenService.CreateTokenAsync(user.Id, "oci", DateTime.UtcNow.AddDays(1), CancellationToken.None);
        return token.PlaintextToken;
    }

    public void Dispose()
    {
        _client.Dispose();
        _app.Dispose();
    }
}
