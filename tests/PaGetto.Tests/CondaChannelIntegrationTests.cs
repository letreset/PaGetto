using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpZipLib.BZip2;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PaGetto.Core.Artifacts;
using PaGetto.Core.Configuration;
using PaGetto.Core.Entities;
using PaGetto.Core.Tests.Support;
using PaGetto.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace PaGetto.Tests;

/// <summary>
/// The conda channel of a conda feed, in Legacy mode without credentials (open access).
/// </summary>
public class CondaChannelIntegrationTests : IDisposable
{
    private const string Feed = "conda";

    private readonly PaGettoApplication _app;
    private readonly HttpClient _client;

    public CondaChannelIntegrationTests(ITestOutputHelper output)
    {
        _app = new PaGettoApplication(output);
        _client = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
    }

    [Fact]
    public async Task UploadedPackagesAreInTheIndexAndServed()
    {
        await _app.CreateCondaFeedAsync(Feed);
        var conda = CondaPackageBuilder.Create("hello", "1.0.0", "py_0");
        var tarBz2 = CondaPackageBuilder.Create("hello", "1.0.0", "py_0", condaFormat: false);

        using (var upload = await _client.UploadCondaFileAsync(Feed, "noarch", "hello-1.0.0-py_0.conda", conda))
        {
            Assert.Equal(HttpStatusCode.Created, upload.StatusCode);
        }

        using (var upload = await _client.UploadCondaFileAsync(Feed, "noarch", "hello-1.0.0-py_0.tar.bz2", tarBz2))
        {
            Assert.Equal(HttpStatusCode.Created, upload.StatusCode);
        }

        var index = await _client.GetRepodataAsync(Feed);
        Assert.Equal("noarch", index["info"]!["subdir"]!.GetValue<string>());

        var entry = index["packages.conda"]!["hello-1.0.0-py_0.conda"]!;
        Assert.Equal("hello", entry["name"]!.GetValue<string>());
        Assert.Equal("1.0.0", entry["version"]!.GetValue<string>());
        Assert.Equal("generic", entry["noarch"]!.GetValue<string>());
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(conda)), entry["sha256"]!.GetValue<string>());
        Assert.Equal(Convert.ToHexStringLower(MD5.HashData(conda)), entry["md5"]!.GetValue<string>());
        Assert.Equal(conda.Length, entry["size"]!.GetValue<long>());
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(tarBz2)), index["packages"]!["hello-1.0.0-py_0.tar.bz2"]!["sha256"]!.GetValue<string>());

        // The other forms of the index have the same content.
        var json = JsonNode.Parse(await _client.GetByteArrayAsync($"feeds/{Feed}/conda/noarch/repodata.json"));
        Assert.True(JsonNode.DeepEquals(index, json));
        await using (var bzip2 = new BZip2InputStream(new MemoryStream(await _client.GetByteArrayAsync($"feeds/{Feed}/conda/noarch/repodata.json.bz2"))))
        {
            Assert.True(JsonNode.DeepEquals(index, await JsonNode.ParseAsync(bzip2)));
        }

        Assert.Equal(conda, await _client.GetByteArrayAsync($"feeds/{Feed}/conda/noarch/hello-1.0.0-py_0.conda"));

        var stored = await GetVersionAsync("hello", "1.0.0");
        Assert.Equal("The hello test package", stored.Description);
        Assert.False(stored.IsPrerelease);
        Assert.Null(stored.CachedFrom);
        Assert.Equal(1, stored.Downloads);
        Assert.Equal(["noarch/hello-1.0.0-py_0.conda", "noarch/hello-1.0.0-py_0.tar.bz2"], stored.Files.Select(f => f.FileName).Order());
    }

    [Fact]
    public async Task AnUploadWithAFormContentTypeIsReadAsThePackage()
    {
        await _app.CreateCondaFeedAsync(Feed);
        var content = new ByteArrayContent(CondaPackageBuilder.Create("hello", "1.0"));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/x-www-form-urlencoded");

        using var upload = await _client.PutAsync($"feeds/{Feed}/conda/noarch/hello-1.0-0.conda", content);

        Assert.Equal(HttpStatusCode.Created, upload.StatusCode);
    }

    [Fact]
    public async Task EverySubdirCondaKnowsHasAnIndex()
    {
        await _app.CreateCondaFeedAsync(Feed);
        using (await _client.UploadCondaPackageAsync(Feed, "native", "2.0", "h1_0", subdir: "linux-64"))
        {
        }

        var linux = await _client.GetRepodataAsync(Feed, "linux-64");
        var noarch = await _client.GetRepodataAsync(Feed, "noarch");
        using var unknown = await _client.GetAsync($"feeds/{Feed}/conda/amiga-68k/repodata.json");
        using var current = await _client.GetAsync($"feeds/{Feed}/conda/noarch/current_repodata.json");

        Assert.Equal(["native-2.0-h1_0.conda"], linux["packages.conda"]!.AsObject().Select(p => p.Key));
        Assert.Empty(noarch["packages.conda"]!.AsObject());
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, current.StatusCode);
    }

    [Fact]
    public async Task TheIndexIsRevalidatedWithItsETag()
    {
        await _app.CreateCondaFeedAsync(Feed);
        using (await _client.UploadCondaPackageAsync(Feed, "hello", "1.0"))
        {
        }

        using var first = await _client.GetAsync($"feeds/{Feed}/conda/noarch/repodata.json.zst");
        using var request = new HttpRequestMessage(HttpMethod.Get, $"feeds/{Feed}/conda/noarch/repodata.json.zst");
        request.Headers.IfNoneMatch.Add(first.Headers.ETag!);
        using var second = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.NotModified, second.StatusCode);

        // A new package changes the index.
        using (await _client.UploadCondaPackageAsync(Feed, "hello", "1.1"))
        {
        }

        using var request2 = new HttpRequestMessage(HttpMethod.Get, $"feeds/{Feed}/conda/noarch/repodata.json.zst");
        request2.Headers.IfNoneMatch.Add(first.Headers.ETag!);
        using var third = await _client.SendAsync(request2);
        Assert.Equal(HttpStatusCode.OK, third.StatusCode);
    }

    [Fact]
    public async Task HeadOfAPackageDoesNotCountADownload()
    {
        await _app.CreateCondaFeedAsync(Feed);
        using (await _client.UploadCondaPackageAsync(Feed, "hello", "1.0"))
        {
        }

        using var head = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Head, $"feeds/{Feed}/conda/noarch/hello-1.0-0.conda"));
        using var index = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Head, $"feeds/{Feed}/conda/noarch/repodata.json.zst"));

        using var unknown = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Head, $"feeds/{Feed}/conda/amiga-68k/repodata.json.zst"));

        Assert.Equal(HttpStatusCode.OK, head.StatusCode);
        Assert.Equal(HttpStatusCode.OK, index.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(0, (await GetVersionAsync("hello", "1.0")).Downloads);
    }

    [Fact]
    public async Task TheSameFileAgainIsAcceptedAndOtherContentIsAConflict()
    {
        await _app.CreateCondaFeedAsync(Feed);
        using var first = await _client.UploadCondaPackageAsync(Feed, "hello", "1.0");
        using var again = await _client.UploadCondaPackageAsync(Feed, "hello", "1.0");
        using var other = await _client.UploadCondaPackageAsync(Feed, "hello", "1.0", content: "Changed\n");

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, again.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, other.StatusCode);
        Assert.Contains("already exists", await other.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task AFeedThatAllowsOverwritingReplacesTheFile()
    {
        await _app.CreateCondaFeedAsync(Feed, configure: f => f.AllowPackageOverwrites = PackageOverwriteAllowed.True);
        using (await _client.UploadCondaPackageAsync(Feed, "hello", "1.0"))
        {
        }

        using var other = await _client.UploadCondaPackageAsync(Feed, "hello", "1.0", content: "Changed\n");
        var package = await _client.GetByteArrayAsync($"feeds/{Feed}/conda/noarch/hello-1.0-0.conda");

        Assert.Equal(HttpStatusCode.Created, other.StatusCode);
        Assert.Equal(CondaPackageBuilder.Create("hello", "1.0", content: "Changed\n"), package);
        var entry = (await _client.GetRepodataAsync(Feed))["packages.conda"]!["hello-1.0-0.conda"]!;
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(package)), entry["sha256"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("noarch", "hello-1.0-0.zip", "not the file name")]
    [InlineData("amiga-68k", "hello-1.0-0.conda", "not a subdir")]
    [InlineData("linux-64", "hello-1.0-0.conda", "built for the subdir noarch")]
    [InlineData("noarch", "hello-2.0-0.tar.bz2", "doesn't match the file name")]
    public async Task InvalidUploadsAreRejected(string subdir, string fileName, string message)
    {
        await _app.CreateCondaFeedAsync(Feed);

        var package = CondaPackageBuilder.Create("hello", "1.0", condaFormat: !fileName.EndsWith(".tar.bz2", StringComparison.Ordinal));

        using var upload = await _client.UploadCondaFileAsync(Feed, subdir, fileName, package);

        Assert.Equal(HttpStatusCode.BadRequest, upload.StatusCode);
        Assert.Contains(message, await upload.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task AnUnlistedVersionIsLeftOutOfTheIndexButCanBeDownloaded()
    {
        var feed = await _app.CreateCondaFeedAsync(Feed);
        using (await _client.UploadCondaPackageAsync(Feed, "hello", "1.0"))
        {
        }

        using (var scope = _app.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IArtifactDatabase>().SetListedAsync(feed.Id, "hello", "1.0", listed: false, CancellationToken.None);
        }

        var index = await _client.GetRepodataAsync(Feed);
        using var download = await _client.GetAsync($"feeds/{Feed}/conda/noarch/hello-1.0-0.conda");

        Assert.Empty(index["packages.conda"]!.AsObject());
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
    }

    [Fact]
    public async Task AnUnknownPackageIsNotFound()
    {
        await _app.CreateCondaFeedAsync(Feed);

        using var response = await _client.GetAsync($"feeds/{Feed}/conda/noarch/missing-1.0-0.conda");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task AFeedOfAnotherTypeHasNoChannel()
    {
        using var response = await _client.GetAsync("conda/noarch/repodata.json");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private async Task<ArtifactVersion> GetVersionAsync(string name, string version)
    {
        using var scope = _app.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<IContext>();

        return await context.ArtifactVersions.AsNoTracking()
            .Include(v => v.Artifact)
            .Include(v => v.Files)
            .SingleAsync(v => v.Artifact.Name == name && v.Version == version);
    }

    public void Dispose()
    {
        _client.Dispose();
        _app.Dispose();
    }
}
