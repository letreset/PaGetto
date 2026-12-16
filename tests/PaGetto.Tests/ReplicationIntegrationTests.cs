using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PaGetto.Core.Authentication;
using PaGetto.Core.Entities;
using PaGetto.Core.Feeds;
using PaGetto.Core.Replication;
using PaGetto.Core.Webhooks;
using PaGetto.Core.Tests.Support;
using PaGetto.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace PaGetto.Tests;

/// <summary>
/// Replication of feeds between two servers: a <c>main</c> one and a <c>site</c> one whose requests
/// go to it.
/// </summary>
public class ReplicationIntegrationTests : IDisposable
{
    private const string MainFeed = "main";
    private const string SiteFeed = "site";
    private const string MainUrl = "http://localhost/feeds/" + MainFeed;
    private const string Package = "replicated-pkg";
    private const string WebhookSecret = "webhook-secret";

    private readonly ITestOutputHelper _output;
    private PaGettoApplication _main;
    private PaGettoApplication _site;
    private HttpClient _mainClient;
    private HttpClient _siteClient;

    public ReplicationIntegrationTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public async Task PullFollowsVersionsListingTagsAndDeletes()
    {
        Start();
        await _main.CreateNpmFeedAsync(MainFeed);
        await _site.CreateNpmFeedAsync(SiteFeed, configure: Pull);
        await PublishAsync(_mainClient, MainFeed, "1.0.0", "latest");
        await PublishAsync(_mainClient, MainFeed, "1.1.0-beta", "next");

        Assert.Equal("2 copied; 2 tags changed", await ReplicateAsync());

        Assert.Equal(await DownloadAsync(_mainClient, MainFeed, "1.0.0"), await DownloadAsync(_siteClient, SiteFeed, "1.0.0"));
        Assert.Equal(await GetTagsAsync(_mainClient, MainFeed), await GetTagsAsync(_siteClient, SiteFeed));
        Assert.Equal("Nothing changed", await ReplicateAsync());

        // Unlisted, retagged and deleted at the source.
        await EditAsync(_main, MainFeed, (e, f) => e.SetListedAsync(f, Package, "1.0.0", false, CancellationToken.None));
        await PublishAsync(_mainClient, MainFeed, "1.1.0", "latest");
        await EditAsync(_main, MainFeed, (e, f) => e.DeleteAsync(f, Package, "1.1.0-beta", "test", CancellationToken.None));

        await ReplicateAsync();

        var versions = await GetVersionsAsync(_site, SiteFeed);
        Assert.Equal(["1.0.0", "1.1.0"], versions.Select(v => v.Version));
        Assert.Equal([false, true], versions.Select(v => v.Listed));
        Assert.Equal(await GetTagsAsync(_mainClient, MainFeed), await GetTagsAsync(_siteClient, SiteFeed));
        using var deleted = await _siteClient.GetAsync(TarballUrl(SiteFeed, "1.1.0-beta"));
        Assert.Equal(HttpStatusCode.NotFound, deleted.StatusCode);
    }

    [Fact]
    public async Task PullKeepsThePackagesAndDeletionsOfTheTarget()
    {
        Start();
        await _main.CreateNpmFeedAsync(MainFeed);
        await _site.CreateNpmFeedAsync(SiteFeed, configure: Pull);
        await PublishAsync(_mainClient, MainFeed, "1.0.0");
        await PublishAsync(_mainClient, MainFeed, "2.0.0");
        await ReplicateAsync();

        using (var own = await _siteClient.PublishAsync(SiteFeed, "own-pkg", "1.0.0"))
        {
            own.EnsureSuccessStatusCode();
        }

        await EditAsync(_site, SiteFeed, (e, f) => e.DeleteAsync(f, Package, "1.0.0", "test", CancellationToken.None));

        Assert.Equal("Nothing changed", await ReplicateAsync());
        Assert.Equal(["2.0.0"], (await GetVersionsAsync(_site, SiteFeed)).Select(v => v.Version));
        using var kept = await _siteClient.GetAsync($"feeds/{SiteFeed}/npm/own-pkg/-/own-pkg-1.0.0.tgz");
        Assert.Equal(HttpStatusCode.OK, kept.StatusCode);

        // Until everything is copied again.
        using (var scope = _site.Services.CreateScope())
        {
            var feed = await GetFeedAsync(scope, SiteFeed);
            await scope.ServiceProvider.GetRequiredService<FeedReplicator>().ForgetAsync(feed.Id, CancellationToken.None);
        }

        Assert.Equal("1 copied", await ReplicateAsync());
        Assert.Equal(2, (await GetVersionsAsync(_site, SiteFeed)).Length);
    }

    [Fact]
    public async Task PullReplacesAChangedVersionAndKeepsItsTag()
    {
        Start();
        await _main.CreateNpmFeedAsync(MainFeed);
        await _site.CreateNpmFeedAsync(SiteFeed, configure: Pull);
        await PublishAsync(_mainClient, MainFeed, "1.0.0");
        await ReplicateAsync();

        await EditAsync(_main, MainFeed, (e, f) => e.DeleteAsync(f, Package, "1.0.0", "test", CancellationToken.None));
        var changed = NpmTarballBuilder.Create(Package, "1.0.0", readme: "# Other content");
        using (var publish = await _mainClient.PutJsonAsync(NpmTestClient.PackageUrl(MainFeed, Package), NpmTestClient.CreatePublishBody(Package, "1.0.0", changed)))
        {
            publish.EnsureSuccessStatusCode();
        }

        Assert.Equal("1 copied", await ReplicateAsync());

        Assert.Equal(changed, await DownloadAsync(_siteClient, SiteFeed, "1.0.0"));
        Assert.Equal(await GetTagsAsync(_mainClient, MainFeed), await GetTagsAsync(_siteClient, SiteFeed));
    }

    [Fact]
    public async Task PullFollowsANuGetFeed()
    {
        Start();
        await _main.CreateFeedAsync(MainFeed);
        await CreateNuGetFeedAsync(_site, SiteFeed, Pull);
        await _main.AddPackageToFeedAsync(TestResources.GetResourceStream(TestResources.Package), MainFeed);

        Assert.Equal("1 copied", await ReplicateAsync());

        const string path = "v3/package/testdata/1.2.3/testdata.1.2.3.nupkg";
        Assert.Equal(
            await _mainClient.GetByteArrayAsync($"feeds/{MainFeed}/{path}"),
            await _siteClient.GetByteArrayAsync($"feeds/{SiteFeed}/{path}"));

        await EditAsync(_main, MainFeed, (e, f) => e.SetListedAsync(f, "TestData", "1.2.3", false, CancellationToken.None));
        Assert.Equal("1 listed or unlisted", await ReplicateAsync());
        Assert.False(await IsNuGetListedAsync());

        await EditAsync(_main, MainFeed, (e, f) => e.DeleteAsync(f, "TestData", "1.2.3", "test", CancellationToken.None));
        Assert.Equal("1 deleted", await ReplicateAsync());
        using var deleted = await _siteClient.GetAsync($"feeds/{SiteFeed}/{path}");
        Assert.Equal(HttpStatusCode.NotFound, deleted.StatusCode);
    }

    [Fact]
    public async Task PullFollowsAFeedWhoseVersionsAreFiles()
    {
        Start();
        await _main.CreateGenericFeedAsync(MainFeed);
        await _site.CreateGenericFeedAsync(SiteFeed, configure: Pull);
        await _mainClient.UploadAsync(MainFeed, "Tools/setup.bin", [1, 2, 3]);

        Assert.Equal("1 copied", await ReplicateAsync());

        Assert.Equal([1, 2, 3], await _siteClient.GetByteArrayAsync(GenericTestClient.Url(SiteFeed, "Tools/setup.bin")));
        Assert.Equal(
            await _mainClient.GetStringAsync(GenericTestClient.Url(MainFeed, "Tools/setup.bin.sha512")),
            await _siteClient.GetStringAsync(GenericTestClient.Url(SiteFeed, "Tools/setup.bin.sha512")));
    }

    [Fact]
    public async Task PullCopiesImagesWithTheirLayers()
    {
        Start();
        await _main.CreateOciFeedAsync(MainFeed);
        await _site.CreateOciFeedAsync(SiteFeed, Pull);
        var digest = await _mainClient.PushImageAsync($"{MainFeed}/tools/app", "1.0", "some layer");

        Assert.Equal("1 copied; 1 tags changed", await ReplicateAsync());

        using var manifest = await _siteClient.GetAsync($"/v2/{SiteFeed}/tools/app/manifests/1.0");
        Assert.Equal(digest, manifest.Headers.GetValues("Docker-Content-Digest").Single());
        Assert.Equal("some layer", await _siteClient.GetStringAsync($"/v2/{SiteFeed}/tools/app/blobs/{OciTestClient.Digest("some layer")}"));
    }

    [Fact]
    public async Task PullDoesNotCopyWhatTheTargetQuarantinedAgain()
    {
        Start();
        await _main.CreateNpmFeedAsync(MainFeed);
        await _site.CreateNpmFeedAsync(SiteFeed, configure: Pull);
        await PublishAsync(_mainClient, MainFeed, "1.0.0");
        await ReplicateAsync();
        await ChangeVersionsAsync(_site, v => v.QuarantinedAtUtc = DateTime.UtcNow);

        Assert.Equal("Nothing changed", await ReplicateAsync());

        // A version quarantined at the source is gone for those who follow it.
        await ChangeVersionsAsync(_main, v => v.QuarantinedAtUtc = DateTime.UtcNow);
        Assert.Equal("1 deleted; 1 tags changed", await ReplicateAsync());
    }

    [Fact]
    public async Task RefusesAFeedOfAnotherType()
    {
        Start();
        await _main.CreateNpmFeedAsync(MainFeed);
        await _site.CreateGenericFeedAsync(SiteFeed, configure: Pull);

        Assert.Equal("A Npm feed can't be replicated to a Generic feed.", await ReplicateAsync(succeeds: false));
    }

    [Fact]
    public async Task PushSendsChangesWhenTheFeedChanges()
    {
        Start(mainMode: "Local");
        var main = await _main.CreateNpmFeedAsync(MainFeed);
        var token = await CreateTokenAsync(main, canDelete: true);
        await _site.CreateNpmFeedAsync(SiteFeed, configure: f =>
        {
            f.ReplicationMode = ReplicationMode.Push;
            f.ReplicationUrl = MainUrl + "/v3/index.json";
            f.ReplicationToken = token;
        });

        // The background job hears of the change; nothing replicates the feed here.
        await PublishAsync(_siteClient, SiteFeed, "1.0.0");
        await WaitUntilAsync(async () => (await GetVersionsAsync(_main, MainFeed)).Length == 1);
        await WaitUntilAsync(async () => (await GetResultAsync()).Result != null);

        await EditAsync(_site, SiteFeed, (e, f) => e.SetListedAsync(f, Package, "1.0.0", false, CancellationToken.None));
        Assert.Equal("1 listed or unlisted", await ReplicateAsync());
        Assert.False(Assert.Single(await GetVersionsAsync(_main, MainFeed)).Listed);

        await EditAsync(_site, SiteFeed, (e, f) => e.DeleteAsync(f, Package, "1.0.0", "test", CancellationToken.None));
        await ReplicateAsync();
        Assert.Empty(await GetVersionsAsync(_main, MainFeed));
    }

    [Fact]
    public async Task PushNeedsTheDeletePermission()
    {
        Start(mainMode: "Local");
        var main = await _main.CreateNpmFeedAsync(MainFeed);
        var token = await CreateTokenAsync(main, canDelete: false);
        await _site.CreateNpmFeedAsync(SiteFeed, configure: f =>
        {
            f.ReplicationMode = ReplicationMode.Push;
            f.ReplicationUrl = MainUrl;
            f.ReplicationToken = token;
        });

        Assert.Equal(
            "The other server answered 403: Replication needs the pull, push and delete permissions on the feed.",
            await ReplicateAsync(succeeds: false));
    }

    [Fact]
    public async Task PullNeedsThePullPermission()
    {
        Start(mainMode: "Local");
        await _main.CreateNpmFeedAsync(MainFeed);
        await _site.CreateNpmFeedAsync(SiteFeed, configure: Pull);

        Assert.Equal("The other server answered 401.", await ReplicateAsync(succeeds: false));
    }

    [Fact]
    public async Task WebhookStartsAPull()
    {
        Start();
        await _main.CreateNpmFeedAsync(MainFeed);
        await _site.CreateNpmFeedAsync(SiteFeed, configure: f =>
        {
            Pull(f);
            f.ReplicationWebhookSecret = WebhookSecret;
        });
        await ReplicateAsync();
        await PublishAsync(_mainClient, MainFeed, "1.0.0");

        using (var unsigned = await NotifyAsync("wrong"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, unsigned.StatusCode);
        }

        using (var signed = await NotifyAsync(WebhookSecret))
        {
            Assert.Equal(HttpStatusCode.Accepted, signed.StatusCode);
        }

        await WaitUntilAsync(async () => (await GetVersionsAsync(_site, SiteFeed)).Length == 1);
    }

    [Fact]
    public async Task WebhookIsRefusedByAFeedThatFollowsNone()
    {
        Start();
        await _site.CreateNpmFeedAsync(SiteFeed);

        using var response = await NotifyAsync(WebhookSecret);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("../other/pkg", "1.0.0", "a.bin")]
    [InlineData("pkg", "..", "a.bin")]
    [InlineData("pkg", "1.0.0", "../../../evil.bin")]
    [InlineData("pkg", "1.0.0", "/evil.bin")]
    [InlineData("pkg", "1.0.0", "..\\evil.bin")]
    public async Task RefusesNamesThatLeaveTheirFolder(string name, string version, string fileName)
    {
        Start();
        await _main.CreateGenericFeedAsync(MainFeed);

        using var bundle = new MemoryStream();
        using (var archive = new ZipArchive(bundle, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var content = archive.CreateEntry("0/files/0").Open())
            {
                content.Write("x"u8);
            }

            var manifest = new JsonObject
            {
                ["formatVersion"] = 1,
                ["feeds"] = new JsonArray(new JsonObject
                {
                    ["type"] = "Generic",
                    ["packages"] = new JsonArray(new JsonObject
                    {
                        ["name"] = name,
                        ["versions"] = new JsonArray(new JsonObject
                        {
                            ["version"] = version,
                            ["files"] = new JsonArray(new JsonObject
                            {
                                ["name"] = fileName,
                                ["path"] = "0/files/0",
                                ["sha256"] = OciTestClient.Digest("x")["sha256:".Length..],
                            }),
                        }),
                    }),
                }),
            };
            using var writer = new StreamWriter(archive.CreateEntry("manifest.json").Open());
            writer.Write(manifest.ToJsonString());
        }

        using var response = await _mainClient.PostAsync($"feeds/{MainFeed}/api/v1/replication/versions", new ByteArrayContent(bundle.ToArray()));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("is not a valid package, version or file name", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Empty(await GetVersionsAsync(_main, MainFeed));
    }

    public void Dispose()
    {
        _mainClient?.Dispose();
        _siteClient?.Dispose();
        _site?.Dispose();
        _main?.Dispose();
    }

    private void Start(string mainMode = "Legacy")
    {
        _main = new PaGettoApplication(_output, null, dict => dict["Authentication:Mode"] = mainMode);
        _site = new PaGettoApplication(_output, _main.Server.CreateHandler());
        _mainClient = _main.CreateClient();
        _siteClient = _site.CreateClient();
    }

    private static void Pull(Feed feed)
    {
        feed.ReplicationMode = ReplicationMode.Pull;
        feed.ReplicationUrl = MainUrl;
    }

    /// <summary>
    /// Replicates the site's feed.
    /// </summary>
    /// <returns>The result its settings page shows.</returns>
    private async Task<string> ReplicateAsync(bool succeeds = true)
    {
        using (var scope = _site.Services.CreateScope())
        {
            var feed = await GetFeedAsync(scope, SiteFeed);
            await scope.ServiceProvider.GetRequiredService<FeedReplicator>().RunAsync(feed, CancellationToken.None);
        }

        var (result, failed) = await GetResultAsync();
        Assert.True(failed != succeeds, result);
        return result;
    }

    private async Task<(string Result, bool Failed)> GetResultAsync()
    {
        using var scope = _site.Services.CreateScope();
        var feed = await GetFeedAsync(scope, SiteFeed);
        return (feed.ReplicationLastResult, feed.ReplicationLastFailed);
    }

    private static async Task<Feed> GetFeedAsync(IServiceScope scope, string slug)
    {
        return await scope.ServiceProvider.GetRequiredService<IContext>().Feeds.AsNoTracking().SingleAsync(f => f.Slug == slug);
    }

    private static async Task EditAsync(PaGettoApplication app, string slug, Func<LocalFeedEditor, Feed, Task<bool>> edit)
    {
        using var scope = app.Services.CreateScope();
        Assert.True(await edit(scope.ServiceProvider.GetRequiredService<LocalFeedEditor>(), await GetFeedAsync(scope, slug)));
    }

    private static async Task ChangeVersionsAsync(PaGettoApplication app, Action<ArtifactVersion> change)
    {
        using var scope = app.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<IContext>();
        foreach (var version in await context.ArtifactVersions.ToListAsync())
        {
            change(version);
        }

        await context.SaveChangesAsync(CancellationToken.None);
    }

    private static async Task<ArtifactVersion[]> GetVersionsAsync(PaGettoApplication app, string slug)
    {
        using var scope = app.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IContext>().ArtifactVersions
            .Where(v => v.Artifact.Feed.Slug == slug && v.Artifact.Name != "own-pkg")
            .OrderBy(v => v.Version)
            .ToArrayAsync();
    }

    private async Task<bool> IsNuGetListedAsync()
    {
        using var scope = _site.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<IContext>().Packages.SingleAsync()).Listed;
    }

    private static async Task CreateNuGetFeedAsync(PaGettoApplication app, string slug, Action<Feed> configure)
    {
        using var scope = app.Services.CreateScope();
        var feed = new Feed { Slug = slug, Name = slug };
        configure(feed);
        await scope.ServiceProvider.GetRequiredService<IFeedService>().CreateFeedAsync(feed, CancellationToken.None);
    }

    private async Task<string> CreateTokenAsync(Feed feed, bool canDelete)
    {
        using var scope = _main.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<IUserService>();
        var permissions = scope.ServiceProvider.GetRequiredService<IPermissionService>();
        var tokens = scope.ServiceProvider.GetRequiredService<ITokenService>();

        var user = await users.CreateLocalUserAsync("replicator", "replicator", null, "TestPassword123!", canLoginToUI: false, createdByUserId: null, CancellationToken.None);
        await permissions.GrantPermissionAsync(user.Id, PrincipalType.User, feed.Id, canPush: true, canPull: true, CancellationToken.None, canDelete: canDelete);

        return (await tokens.CreateTokenAsync(user.Id, "replication", DateTime.UtcNow.AddDays(1), CancellationToken.None)).PlaintextToken;
    }

    private async Task<HttpResponseMessage> NotifyAsync(string secret)
    {
        var body = Encoding.UTF8.GetBytes("{\"event\":\"package_upload_succeeded\"}");
        using var request = new HttpRequestMessage(HttpMethod.Post, $"feeds/{SiteFeed}/api/v1/replication/notify") { Content = new ByteArrayContent(body) };
        request.Headers.Add(WebhookDeliveryService.SignatureHeader, WebhookDeliveryService.Sign(secret, body));
        return await _siteClient.SendAsync(request);
    }

    private static async Task PublishAsync(HttpClient client, string feed, string version, string tag = "latest")
    {
        using var response = await client.PublishAsync(feed, Package, version, tag);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private static string TarballUrl(string feed, string version)
    {
        return $"feeds/{feed}/npm/{Package}/-/{Package}-{version}.tgz";
    }

    private static Task<byte[]> DownloadAsync(HttpClient client, string feed, string version)
    {
        return client.GetByteArrayAsync(TarballUrl(feed, version));
    }

    private static async Task<SortedDictionary<string, string>> GetTagsAsync(HttpClient client, string feed)
    {
        var document = await client.GetJsonObjectAsync(NpmTestClient.PackageUrl(feed, Package));
        return new SortedDictionary<string, string>(document["dist-tags"].AsObject().ToDictionary(t => t.Key, t => t.Value.GetValue<string>()));
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        for (var i = 0; i < 300; i++)
        {
            if (await condition())
            {
                return;
            }

            await Task.Delay(100);
        }

        Assert.Fail("The background job didn't replicate the feed in 30 seconds.");
    }
}
