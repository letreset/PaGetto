using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PaGetto.Core.Configuration;
using PaGetto.Core.Entities;
using PaGetto.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace PaGetto.Tests;

/// <summary>
/// The files of a generic feed, in Legacy mode without credentials (open access), with the requests
/// curl and wget send.
/// </summary>
public class GenericRepositoryIntegrationTests : IDisposable
{
    private const string Feed = "files";

    private readonly PaGettoApplication _app;
    private readonly HttpClient _client;

    public GenericRepositoryIntegrationTests(ITestOutputHelper output)
    {
        _app = new PaGettoApplication(output);
        _client = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
    }

    [Fact]
    public async Task UploadedFileIsServedWithItsChecksums()
    {
        await _app.CreateGenericFeedAsync(Feed);
        var content = Encoding.UTF8.GetBytes("a tool");

        await _client.UploadAsync(Feed, "tools/My Tool/1.0.0/tool.tar.gz", content);

        var url = GenericTestClient.Url(Feed, "tools/My%20Tool/1.0.0/tool.tar.gz");
        using var download = await _client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal(content, await download.Content.ReadAsByteArrayAsync());
        Assert.Equal("application/x-gzip", download.Content.Headers.ContentType?.MediaType);

        var checksums = MavenTestClient.Checksums(content);
        Assert.Equal(checksums["sha1"], download.Headers.GetValues("X-Checksum-SHA1").Single());
        Assert.Equal(checksums["md5"], download.Headers.GetValues("X-Checksum-MD5").Single());
        Assert.Equal(checksums["sha256"], download.Headers.GetValues("X-Checksum-SHA256").Single());
        foreach (var (extension, value) in checksums)
        {
            Assert.Equal(value, await _client.GetStringAsync($"{url}.{extension}"));
        }

        // Paths are matched regardless of case.
        Assert.Equal(content, await _client.GetByteArrayAsync(GenericTestClient.Url(Feed, "TOOLS/my%20tool/1.0.0/TOOL.tar.gz")));

        using var head = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Head, url));
        Assert.Equal(HttpStatusCode.OK, head.StatusCode);
        Assert.Equal(content.Length, head.Content.Headers.ContentLength);

        using var missing = await _client.GetAsync(GenericTestClient.Url(Feed, "tools/other.zip"));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task DownloadsAreCounted()
    {
        await _app.CreateGenericFeedAsync(Feed);
        await _client.UploadAsync(Feed, "app.zip", [1, 2, 3]);
        var url = GenericTestClient.Url(Feed, "app.zip");

        await _client.GetByteArrayAsync(url);
        await _client.GetByteArrayAsync(url);
        await _client.GetStringAsync(url + ".sha256");
        using (await _client.SendAsync(new HttpRequestMessage(HttpMethod.Head, url)))
        {
        }

        Assert.Equal(2, (await GetStoredVersionAsync("app.zip")).Downloads);
    }

    [Fact]
    public async Task AFolderIsADirectoryListing()
    {
        await _app.CreateGenericFeedAsync(Feed);
        await _client.UploadAsync(Feed, "Tools/a.zip", [1]);
        await _client.UploadAsync(Feed, "Tools/sub/b.zip", [1, 2]);
        await _client.UploadAsync(Feed, "readme.txt", [1, 2, 3]);

        using var html = await _client.GetAsync(GenericTestClient.Url(Feed, "tools/"));
        var listing = await html.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, html.StatusCode);
        Assert.Equal("text/html", html.Content.Headers.ContentType?.MediaType);
        Assert.Contains("<a href=\"../\">../</a>", listing);
        Assert.Contains("<a href=\"sub/\">sub/</a>", listing);
        Assert.Contains("<a href=\"a.zip\">a.zip</a>", listing);
        Assert.DoesNotContain("readme.txt", listing);

        using var request = new HttpRequestMessage(HttpMethod.Get, GenericTestClient.Url(Feed, ""));
        request.Headers.Accept.ParseAdd("application/json");
        using var json = await _client.SendAsync(request);
        var root = JsonNode.Parse(await json.Content.ReadAsStringAsync());
        Assert.Equal("application/json", json.Content.Headers.ContentType?.MediaType);
        Assert.Equal(string.Empty, (string)root["path"]);
        Assert.Equal(
            new[] { "Tools/:folder:3", "readme.txt:file:3" },
            root["entries"].AsArray().Select(e => $"{e["path"]}:{e["type"]}:{e["size"]}"));

        var sub = JsonNode.Parse(await _client.GetStringAsync(GenericTestClient.Url(Feed, "tools/sub/?format=json")));
        Assert.Equal("Tools/sub/b.zip", (string)Assert.Single(sub["entries"].AsArray())["path"]);
        Assert.Equal(0, (long)sub["entries"][0]["downloads"]);

        // A folder without its slash, and the root without one, lead to the listing.
        using var withoutSlash = await _client.GetAsync(GenericTestClient.Url(Feed, "tools"));
        Assert.Equal(HttpStatusCode.Redirect, withoutSlash.StatusCode);
        Assert.Equal("/feeds/files/files/tools/", withoutSlash.Headers.Location?.OriginalString);
        using var root2 = await _client.GetAsync($"feeds/{Feed}/files");
        Assert.Equal("/feeds/files/files/", root2.Headers.Location?.OriginalString);

        using var unknown = await _client.GetAsync(GenericTestClient.Url(Feed, "unknown/"));
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task TheRootOfAnEmptyFeedIsAnEmptyListing()
    {
        await _app.CreateGenericFeedAsync(Feed);

        var root = JsonNode.Parse(await _client.GetStringAsync(GenericTestClient.Url(Feed, "?format=json")));

        Assert.Empty(root["entries"].AsArray());
    }

    [Theory]
    [InlineData(PackageOverwriteAllowed.True, true)]
    [InlineData(PackageOverwriteAllowed.PrereleaseOnly, false)]
    [InlineData(PackageOverwriteAllowed.False, false)]
    public async Task TheOverwritePolicyApplies(PackageOverwriteAllowed policy, bool replaced)
    {
        await _app.CreateGenericFeedAsync(Feed, configure: f => f.AllowPackageOverwrites = policy);
        await _client.UploadAsync(Feed, "app.zip", [1]);

        using var again = await _client.PutAsync(GenericTestClient.Url(Feed, "app.zip"), new ByteArrayContent([1]));
        using var overwrite = await _client.PutAsync(GenericTestClient.Url(Feed, "APP.zip"), new ByteArrayContent([2]));

        // The same content again changes nothing, as a retried upload.
        Assert.Equal(HttpStatusCode.Created, again.StatusCode);
        Assert.Equal(replaced ? HttpStatusCode.Created : HttpStatusCode.Conflict, overwrite.StatusCode);
        Assert.Equal(replaced ? [2] : [1], await _client.GetByteArrayAsync(GenericTestClient.Url(Feed, "app.zip")));
    }

    [Fact]
    public async Task AFileCantBeWhereAFolderIsOrBelowAFile()
    {
        await _app.CreateGenericFeedAsync(Feed);
        await _client.UploadAsync(Feed, "a/b.zip", [1]);

        using var folder = await _client.PutAsync(GenericTestClient.Url(Feed, "A"), new ByteArrayContent([1]));
        using var belowFile = await _client.PutAsync(GenericTestClient.Url(Feed, "a/b.zip/c"), new ByteArrayContent([1]));

        Assert.Equal(HttpStatusCode.Conflict, folder.StatusCode);
        Assert.Contains("is a folder", await folder.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Conflict, belowFile.StatusCode);
        Assert.Contains("a/b.zip is a file", await belowFile.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task InvalidUploadsAreRejected()
    {
        await _app.CreateGenericFeedAsync(Feed);
        await _client.UploadAsync(Feed, "app.zip", [1]);

        using var folder = await _client.PutAsync(GenericTestClient.Url(Feed, "tools/"), new ByteArrayContent([1]));
        using var invalidName = await _client.PutAsync(GenericTestClient.Url(Feed, "tools/a*b"), new ByteArrayContent([1]));
        using var tooLong = await _client.PutAsync(GenericTestClient.Url(Feed, new string('a', 129)), new ByteArrayContent([1]));
        using var wrongChecksum = await _client.PutAsync(GenericTestClient.Url(Feed, "app.zip.sha256"), new StringContent(new string('0', 64)));
        using var rightChecksum = await _client.PutAsync(
            GenericTestClient.Url(Feed, "app.zip.sha1"),
            new StringContent(MavenTestClient.Checksums([1])["sha1"] + "  app.zip"));

        Assert.Equal(HttpStatusCode.BadRequest, folder.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, invalidName.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, wrongChecksum.StatusCode);
        Assert.Contains("does not match", await wrongChecksum.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Created, rightChecksum.StatusCode);

        // Checksums are checked, not stored.
        Assert.Equal(["app.zip"], await GetStoredNamesAsync());
    }

    [Fact]
    public async Task ReadOnlyFeedRejectsUploadsAndDeletes()
    {
        await _app.CreateGenericFeedAsync(Feed, configure: f => f.IsReadOnlyMode = true);

        using var upload = await _client.PutAsync(GenericTestClient.Url(Feed, "app.zip"), new ByteArrayContent([1]));
        using var delete = await _client.DeleteAsync(GenericTestClient.Url(Feed, "app.zip"));

        Assert.Equal(HttpStatusCode.Forbidden, upload.StatusCode);
        Assert.Equal("This feed is read-only.", (await upload.Content.ReadAsStringAsync()).Trim());
        Assert.Equal(HttpStatusCode.Forbidden, delete.StatusCode);
    }

    [Fact]
    public async Task FileLargerThanTheFeedAllowsIsRejected()
    {
        await _app.CreateGenericFeedAsync(Feed, configure: f => f.MaxPackageSizeMiB = 1);

        using var response = await _client.PutAsync(GenericTestClient.Url(Feed, "big.bin"), new ByteArrayContent(new byte[(1024 * 1024) + 1]));

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Contains("1 MiB", await response.Content.ReadAsStringAsync());
        Assert.Empty(await GetStoredNamesAsync());
    }

    [Fact]
    public async Task DeleteRemovesTheFile()
    {
        await _app.CreateGenericFeedAsync(Feed);
        await _client.UploadAsync(Feed, "tools/app.zip", [1]);

        using var delete = await _client.DeleteAsync(GenericTestClient.Url(Feed, "Tools/App.zip"));
        using var again = await _client.DeleteAsync(GenericTestClient.Url(Feed, "tools/app.zip"));
        using var download = await _client.GetAsync(GenericTestClient.Url(Feed, "tools/app.zip"));
        using var listing = await _client.GetAsync(GenericTestClient.Url(Feed, "tools/"));

        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, download.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, listing.StatusCode);

        // The same path can be uploaded again.
        await _client.UploadAsync(Feed, "tools/app.zip", [2]);
        Assert.Equal([2], await _client.GetByteArrayAsync(GenericTestClient.Url(Feed, "tools/app.zip")));
    }

    [Fact]
    public async Task OtherFeedTypesDontServeFiles()
    {
        await _app.CreateIvyFeedAsync("sbt");

        using var response = await _client.GetAsync("feeds/sbt/files/");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private async Task<ArtifactVersion> GetStoredVersionAsync(string name)
    {
        using var scope = _app.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<IContext>();

        return await context.ArtifactVersions.AsNoTracking().Include(v => v.Artifact).SingleAsync(v => v.Artifact.Name == name);
    }

    private async Task<string[]> GetStoredNamesAsync()
    {
        using var scope = _app.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<IContext>();

        return await context.Artifacts.AsNoTracking().Select(a => a.Name).OrderBy(n => n).ToArrayAsync();
    }

    public void Dispose()
    {
        _client.Dispose();
        _app.Dispose();
    }
}
