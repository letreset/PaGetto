using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PaGetto.Core.Authentication;
using PaGetto.Core.Configuration;
using PaGetto.Core.Entities;
using PaGetto.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace PaGetto.Tests;

/// <summary>
/// An OCI feed that mirrors another registry as a pull-through cache. The upstream is an OCI feed
/// of a second PaGetto instance, so the mirror client is tested against a real registry, with
/// its Bearer token flow where the upstream has user accounts.
/// </summary>
public class OciMirrorIntegrationTests : IDisposable
{
    private const string UpstreamFeed = "images";
    private const string MirrorFeed = "proxy";

    // The mirror's URL has the upstream feed as its path, which goes before the repository name.
    private const string MirrorSource = "http://localhost/" + UpstreamFeed;

    private readonly ITestOutputHelper _output;
    private PaGettoApplication _upstream;
    private PaGettoApplication _downstream;
    private HttpClient _upstreamClient;
    private HttpClient _downstreamClient;

    public OciMirrorIntegrationTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public async Task PullsAnImageThroughTheMirrorAndStoresIt()
    {
        await SetUpAsync();
        var digest = await _upstreamClient.PushImageAsync($"{UpstreamFeed}/tools/app", "1.0", layerText: "upstream layer");
        var upstreamManifest = await _upstreamClient.GetStringAsync($"/v2/{UpstreamFeed}/tools/app/manifests/1.0");

        using (var pull = await _downstreamClient.GetAsync($"/v2/{MirrorFeed}/tools/app/manifests/1.0"))
        {
            Assert.Equal(HttpStatusCode.OK, pull.StatusCode);
            Assert.Equal(digest, pull.Headers.GetValues("Docker-Content-Digest").Single());
            Assert.Equal(OciTestClient.ImageManifestType, pull.Content.Headers.ContentType?.MediaType);
            Assert.Equal(upstreamManifest, await pull.Content.ReadAsStringAsync());
        }

        var layer = Encoding.UTF8.GetBytes("upstream layer");
        Assert.Equal(layer, await _downstreamClient.GetByteArrayAsync($"/v2/{MirrorFeed}/tools/app/blobs/{OciTestClient.Digest(layer)}"));

        // Both are stored: the tag lists, and a pull by digest needs no mirror.
        Assert.Equal("""{"name":"proxy/tools/app","tags":["1.0"]}""", await _downstreamClient.GetStringAsync($"/v2/{MirrorFeed}/tools/app/tags/list"));
        var stored = await GetStoredVersionAsync(digest);
        Assert.Equal(MirrorSource, stored.CachedFrom);
        Assert.Equal("tools/app", stored.Artifact.Name);

        await DeleteUpstreamAsync("tools/app", digest);
        using var byDigest = await _downstreamClient.GetAsync($"/v2/{MirrorFeed}/tools/app/manifests/{digest}");
        Assert.Equal(HttpStatusCode.OK, byDigest.StatusCode);
        Assert.Equal(layer, await _downstreamClient.GetByteArrayAsync($"/v2/{MirrorFeed}/tools/app/blobs/{OciTestClient.Digest(layer)}"));
    }

    [Fact]
    public async Task FollowsATagThatMovedUpstream()
    {
        await SetUpAsync();
        var first = await _upstreamClient.PushImageAsync($"{UpstreamFeed}/app", "latest", layerText: "one");
        Assert.Equal(first, await GetDigestAsync("app", "latest"));

        var second = await _upstreamClient.PushImageAsync($"{UpstreamFeed}/app", "latest", layerText: "two");

        Assert.Equal(second, await GetDigestAsync("app", "latest"));
        Assert.NotNull(await GetStoredVersionAsync(first));
        Assert.NotNull(await GetStoredVersionAsync(second));
    }

    [Fact]
    public async Task KeepsServingAStoredTagTheMirrorNoLongerHas()
    {
        await SetUpAsync();
        var digest = await _upstreamClient.PushImageAsync($"{UpstreamFeed}/app", "1.0");
        Assert.Equal(digest, await GetDigestAsync("app", "1.0"));

        await DeleteUpstreamAsync("app", digest);

        Assert.Equal(digest, await GetDigestAsync("app", "1.0"));
    }

    [Fact]
    public async Task TagPushedToTheFeedWinsOverTheMirror()
    {
        await SetUpAsync();
        await _upstreamClient.PushImageAsync($"{UpstreamFeed}/app", "1.0", layerText: "upstream");
        var own = await _downstreamClient.PushImageAsync($"{MirrorFeed}/app", "1.0", layerText: "own");

        Assert.Equal(own, await GetDigestAsync("app", "1.0"));
    }

    [Fact]
    public async Task WhatNoMirrorHasIsNotFound()
    {
        await SetUpAsync();

        using var manifest = await _downstreamClient.GetAsync($"/v2/{MirrorFeed}/app/manifests/1.0");
        using var blob = await _downstreamClient.GetAsync($"/v2/{MirrorFeed}/app/blobs/{OciTestClient.Digest("missing")}");

        Assert.Equal(HttpStatusCode.NotFound, manifest.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, blob.StatusCode);
    }

    [Fact]
    public async Task SignsInAtTheTokenServiceOfTheUpstream()
    {
        // The upstream has user accounts, so it answers with a Bearer challenge, and its token
        // endpoint takes the mirror's Basic credentials: a username and a personal access token.
        var credentials = await SetUpAsync(upstreamAccounts: true);

        _upstreamClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await GetUpstreamTokenAsync(credentials));
        var digest = await _upstreamClient.PushImageAsync($"{UpstreamFeed}/app", "1.0", layerText: "private");

        Assert.Equal(digest, await GetDigestAsync("app", "1.0"));
        var layer = Encoding.UTF8.GetBytes("private");
        Assert.Equal(layer, await _downstreamClient.GetByteArrayAsync($"/v2/{MirrorFeed}/app/blobs/{OciTestClient.Digest(layer)}"));
    }

    [Fact]
    public async Task WithoutCredentialsAProtectedUpstreamIsNotFound()
    {
        var credentials = await SetUpAsync(upstreamAccounts: true, mirrorCredentials: false);
        _upstreamClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await GetUpstreamTokenAsync(credentials));
        await _upstreamClient.PushImageAsync($"{UpstreamFeed}/app", "1.0");

        using var pull = await _downstreamClient.GetAsync($"/v2/{MirrorFeed}/app/manifests/1.0");

        Assert.Equal(HttpStatusCode.NotFound, pull.StatusCode);
    }

    /// <summary>
    /// Starts the upstream with an OCI feed, and the downstream with an OCI feed that mirrors it,
    /// checking tags upstream on every request.
    /// </summary>
    /// <returns>The username and personal access token of the upstream account, with accounts.</returns>
    private async Task<(string Username, string Token)> SetUpAsync(bool upstreamAccounts = false, bool mirrorCredentials = true)
    {
        _upstream = upstreamAccounts
            ? new PaGettoApplication(_output, null, dict => dict["Authentication:Mode"] = "Local")
            : new PaGettoApplication(_output);
        _downstream = new PaGettoApplication(_output, _upstream.Server.CreateHandler());
        _upstreamClient = _upstream.CreateClient();
        _downstreamClient = _downstream.CreateClient();

        var upstreamFeed = await _upstream.CreateOciFeedAsync(UpstreamFeed);
        (string, string) credentials = default;
        if (upstreamAccounts)
        {
            credentials = ("builder", await CreateUpstreamUserAsync(upstreamFeed));
        }

        await _downstream.CreateOciFeedAsync(MirrorFeed, feed =>
        {
            feed.UpstreamListingCacheSeconds = 0;
            feed.Mirrors.Add(new FeedMirror
            {
                Enabled = true,
                PackageSource = MirrorSource,
                AuthType = upstreamAccounts && mirrorCredentials ? MirrorAuthenticationType.Basic : null,
                AuthUsername = upstreamAccounts && mirrorCredentials ? credentials.Item1 : null,
                AuthPassword = upstreamAccounts && mirrorCredentials ? credentials.Item2 : null,
            });
        });

        return credentials;
    }

    private async Task<string> GetDigestAsync(string repository, string reference)
    {
        using var response = await _downstreamClient.GetAsync($"/v2/{MirrorFeed}/{repository}/manifests/{reference}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return response.Headers.GetValues("Docker-Content-Digest").Single();
    }

    private async Task DeleteUpstreamAsync(string repository, string digest)
    {
        using var delete = await _upstreamClient.DeleteAsync($"/v2/{UpstreamFeed}/{repository}/manifests/{digest}");
        Assert.Equal(HttpStatusCode.Accepted, delete.StatusCode);
    }

    private async Task<ArtifactVersion> GetStoredVersionAsync(string digest)
    {
        using var scope = _downstream.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IContext>().ArtifactVersions
            .Include(v => v.Artifact)
            .SingleOrDefaultAsync(v => v.Version == digest);
    }

    private async Task<string> GetUpstreamTokenAsync((string Username, string Token) credentials)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/v2/token");
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{credentials.Username}:{credentials.Token}")));
        using var response = await _upstreamClient.SendAsync(request);
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())!["token"]!.GetValue<string>();
    }

    private async Task<string> CreateUpstreamUserAsync(Feed feed)
    {
        using var scope = _upstream.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<IUserService>();
        var permissions = scope.ServiceProvider.GetRequiredService<IPermissionService>();
        var tokens = scope.ServiceProvider.GetRequiredService<ITokenService>();

        var user = await users.CreateLocalUserAsync("builder", "builder", null, "TestPassword123!", canLoginToUI: false, createdByUserId: null, CancellationToken.None);
        await permissions.GrantPermissionAsync(user.Id, PrincipalType.User, feed.Id, canPush: true, canPull: true, CancellationToken.None, canDelete: true);

        return (await tokens.CreateTokenAsync(user.Id, "mirror", DateTime.UtcNow.AddDays(1), CancellationToken.None)).PlaintextToken;
    }

    public void Dispose()
    {
        _upstreamClient?.Dispose();
        _downstreamClient?.Dispose();
        _upstream?.Dispose();
        _downstream?.Dispose();
    }
}
