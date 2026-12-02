using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using PaGetto.Core.Authentication;
using PaGetto.Core.Entities;
using PaGetto.Core.Feeds;
using PaGetto.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace PaGetto.Tests;

/// <summary>
/// The permissions of a group feed with user accounts: a group serves only the members the caller
/// may pull from, and a push through it needs the push permission on its push target.
/// </summary>
public class GroupFeedPermissionTests : IDisposable
{
    private const string Group = "group";
    private const string Open = "open";
    private const string Closed = "closed";

    private readonly PaGettoApplication _app;
    private readonly HttpClient _client;

    public GroupFeedPermissionTests(ITestOutputHelper output)
    {
        _app = new PaGettoApplication(output, null, dict =>
        {
            dict["Authentication:Mode"] = "Local";
        });
        _client = _app.CreateClient();
    }

    [Fact]
    public async Task GroupServesOnlyTheMembersTheCallerMayPull()
    {
        await CreateGroupAsync(pushTarget: null);
        await _app.AddPackageToFeedAsync(CreatePackage("1.0.0"), Open);
        await _app.AddPackageToFeedAsync(CreatePackage("2.0.0"), Closed);
        var token = await SeedUserAsync((Group, false), (Open, false));

        using var response = await SendAsync(HttpMethod.Get, $"feeds/{Group}/v3/package/contoso.lib/index.json", token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var index = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("1.0.0", Assert.Single(index.RootElement.GetProperty("versions").EnumerateArray()).GetString());

        using var hidden = await SendAsync(HttpMethod.Get, $"feeds/{Group}/v3/package/contoso.lib/2.0.0/contoso.lib.2.0.0.nupkg", token);
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
    }

    [Fact]
    public async Task GroupNeedsItsOwnPullPermission()
    {
        await CreateGroupAsync(pushTarget: null);
        await _app.AddPackageToFeedAsync(CreatePackage("1.0.0"), Open);
        var token = await SeedUserAsync((Open, false));

        using var response = await SendAsync(HttpMethod.Get, $"feeds/{Group}/v3/package/contoso.lib/index.json", token);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task PushThroughGroupNeedsPushPermissionOnThePushTarget()
    {
        await CreateGroupAsync(pushTarget: Open);
        var token = await SeedUserAsync((Group, true), (Open, false));

        using var response = await PushAsync(token);

        Assert.False(response.IsSuccessStatusCode);
    }

    [Fact]
    public async Task PushThroughGroupWithPushPermissionOnThePushTargetIsStoredThere()
    {
        await CreateGroupAsync(pushTarget: Open);
        var token = await SeedUserAsync((Group, false), (Open, true));

        using var response = await PushAsync(token);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var stored = await SendAsync(HttpMethod.Get, $"feeds/{Open}/v3/package/contoso.lib/index.json", token);
        Assert.Equal(HttpStatusCode.OK, stored.StatusCode);
    }

    private async Task CreateGroupAsync(string pushTarget)
    {
        using var scope = _app.Services.CreateScope();
        var feeds = scope.ServiceProvider.GetRequiredService<IFeedService>();

        var open = await feeds.CreateFeedAsync(new Feed { Slug = Open, Name = Open }, CancellationToken.None);
        var closed = await feeds.CreateFeedAsync(new Feed { Slug = Closed, Name = Closed }, CancellationToken.None);
        var group = await feeds.CreateFeedAsync(new Feed { Slug = Group, Name = Group, IsGroup = true }, CancellationToken.None);
        await feeds.SetGroupMembersAsync(group, [open.Id, closed.Id], pushTarget == Open ? open.Id : null, CancellationToken.None);
    }

    /// <summary>
    /// Creates a user who may pull from the given feeds, and push to those marked, and returns a
    /// personal access token of theirs.
    /// </summary>
    private async Task<string> SeedUserAsync(params (string Slug, bool CanPush)[] feeds)
    {
        using var scope = _app.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<IUserService>();
        var permissions = scope.ServiceProvider.GetRequiredService<IPermissionService>();
        var tokens = scope.ServiceProvider.GetRequiredService<ITokenService>();
        var feedService = scope.ServiceProvider.GetRequiredService<IFeedService>();

        var user = await users.CreateLocalUserAsync("grouptest", "Group Test User", null, "GroupTest123!", canLoginToUI: false, createdByUserId: null, CancellationToken.None);
        foreach (var (slug, canPush) in feeds)
        {
            var feed = await feedService.GetFeedBySlugAsync(slug, CancellationToken.None);
            await permissions.GrantPermissionAsync(user.Id, PrincipalType.User, feed.Id, canPush: canPush, canPull: true, CancellationToken.None);
        }

        var token = await tokens.CreateTokenAsync(user.Id, "group-test", DateTime.UtcNow.AddDays(30), TokenPermissions.All, CancellationToken.None);
        return token.PlaintextToken;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, string token, HttpContent content = null)
    {
        using var request = new HttpRequestMessage(method, url) { Content = content };
        request.Headers.Add("X-NuGet-ApiKey", token);
        return await _client.SendAsync(request);
    }

    private async Task<HttpResponseMessage> PushAsync(string token)
    {
        using var content = new MultipartFormDataContent
        {
            { new StreamContent(CreatePackage("1.0.0")), "package", "package.nupkg" },
        };

        return await SendAsync(HttpMethod.Put, $"feeds/{Group}/api/v2/package", token, content);
    }

    private static MemoryStream CreatePackage(string version)
    {
        var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = archive.CreateEntry("Contoso.Lib.nuspec");
            using var writer = new StreamWriter(entry.Open());
            writer.Write(
                "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
                "<package xmlns=\"http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd\">" +
                $"<metadata><id>Contoso.Lib</id><version>{version}</version><authors>test</authors><description>test</description></metadata>" +
                "</package>");
        }

        stream.Position = 0;
        return stream;
    }

    public void Dispose()
    {
        _client.Dispose();
        _app.Dispose();
    }
}
