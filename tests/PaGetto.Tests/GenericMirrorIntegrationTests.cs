using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PaGetto.Core.Entities;
using PaGetto.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace PaGetto.Tests;

/// <summary>
/// A generic feed that mirrors another HTTP location. The upstream is a generic feed of a second
/// PaGetto instance; a test of what such a feed can't serve (a wrong checksum) uses a fixed upstream.
/// </summary>
public class GenericMirrorIntegrationTests : IDisposable
{
    private const string UpstreamFeed = "releases";
    private const string MirrorFeed = "proxy";

    private readonly ITestOutputHelper _output;
    private readonly PaGettoApplication _upstream;
    private readonly PaGettoApplication _downstream;
    private readonly HttpClient _upstreamClient;
    private readonly HttpClient _downstreamClient;

    public GenericMirrorIntegrationTests(ITestOutputHelper output)
    {
        _output = output;
        _upstream = new PaGettoApplication(output);
        _downstream = new PaGettoApplication(output, _upstream.Server.CreateHandler());

        _upstreamClient = _upstream.CreateClient();
        _downstreamClient = _downstream.CreateClient();
    }

    [Fact]
    public async Task StoresAFileOnItsFirstDownload()
    {
        await SetUpAsync();
        await _upstreamClient.UploadAsync(UpstreamFeed, "tools/1.0/tool.zip", [1, 2, 3]);

        var sha256 = await _downstreamClient.GetStringAsync(GenericTestClient.Url(MirrorFeed, "tools/1.0/tool.zip.sha256"));
        var downloaded = await _downstreamClient.GetByteArrayAsync(GenericTestClient.Url(MirrorFeed, "tools/1.0/tool.zip"));

        Assert.Equal([1, 2, 3], downloaded);
        Assert.Equal(MavenTestClient.Checksums([1, 2, 3])["sha256"], sha256);

        var stored = Assert.Single(await GetStoredVersionsAsync(_downstream));
        Assert.Equal("tools/1.0/tool.zip", stored.Artifact.Name);
        Assert.Equal($"http://localhost/feeds/{UpstreamFeed}/files", stored.CachedFrom);
        Assert.Equal(1, stored.Downloads);

        // The mirrored file is listed now.
        Assert.Contains("tool.zip", await _downstreamClient.GetStringAsync(GenericTestClient.Url(MirrorFeed, "tools/1.0/")));
    }

    [Fact]
    public async Task AFileUploadedToTheFeedHidesTheMirror()
    {
        await SetUpAsync();
        await _upstreamClient.UploadAsync(UpstreamFeed, "app.zip", [1]);
        await _downstreamClient.UploadAsync(MirrorFeed, "app.zip", [2]);

        Assert.Equal([2], await _downstreamClient.GetByteArrayAsync(GenericTestClient.Url(MirrorFeed, "app.zip")));
    }

    [Fact]
    public async Task UnknownFileIsNotFound()
    {
        await SetUpAsync();

        using var response = await _downstreamClient.GetAsync(GenericTestClient.Url(MirrorFeed, "unknown.zip"));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task AFileThatDoesNotMatchTheMirrorsChecksumIsNotStored()
    {
        using var upstream = new FixedUpstreamHandler(new Dictionary<string, string>
        {
            ["/releases/app.zip"] = "the app",
            ["/releases/app.zip.sha1"] = "0000000000000000000000000000000000000000",
        });
        using var app = new PaGettoApplication(_output, upstream);
        using var client = app.CreateClient();
        await app.CreateGenericFeedAsync(MirrorFeed, mirrorSource: "https://upstream.test/releases");

        using var response = await client.GetAsync(GenericTestClient.Url(MirrorFeed, "app.zip"));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty(await GetStoredVersionsAsync(app));
    }

    private async Task SetUpAsync()
    {
        await _upstream.CreateGenericFeedAsync(UpstreamFeed);
        await _downstream.CreateGenericFeedAsync(MirrorFeed, mirrorSource: $"http://localhost/feeds/{UpstreamFeed}/files");
    }

    private static async Task<ArtifactVersion[]> GetStoredVersionsAsync(PaGettoApplication app)
    {
        using var scope = app.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<IContext>();

        return await context.ArtifactVersions.AsNoTracking().Include(v => v.Artifact).ToArrayAsync();
    }

    public void Dispose()
    {
        _upstreamClient.Dispose();
        _downstreamClient.Dispose();
        _upstream.Dispose();
        _downstream.Dispose();
    }

    /// <summary>
    /// An upstream that serves fixed text by path, and 404 for anything else.
    /// </summary>
    private sealed class FixedUpstreamHandler : HttpMessageHandler
    {
        private readonly IReadOnlyDictionary<string, string> _files;

        public FixedUpstreamHandler(IReadOnlyDictionary<string, string> files)
        {
            _files = files;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = _files.TryGetValue(request.RequestUri!.AbsolutePath, out var content)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(content) }
                : new HttpResponseMessage(HttpStatusCode.NotFound);

            return Task.FromResult(response);
        }
    }
}
