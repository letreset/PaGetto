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
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using PaGetto.Core.Entities;
using PaGetto.Core.Extensions;
using PaGetto.Core.Oci;
using PaGetto.Core.Storage;
using PaGetto.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace PaGetto.Tests;

/// <summary>
/// The OCI distribution API of an OCI feed, in Legacy mode without credentials (open access).
/// </summary>
public class OciRegistryIntegrationTests : IDisposable
{
    private const string Feed = "images";
    private const string Repository = Feed + "/team/app";

    private readonly PaGettoApplication _app;
    private readonly HttpClient _client;

    public OciRegistryIntegrationTests(ITestOutputHelper output)
    {
        _app = new PaGettoApplication(output);
        _client = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
    }

    [Fact]
    public async Task ImagePushedInChunksIsPulledBack()
    {
        await _app.CreateOciFeedAsync(Feed);

        using (var ping = await _client.GetAsync("/v2/"))
        {
            Assert.Equal(HttpStatusCode.OK, ping.StatusCode);
            Assert.Equal("registry/2.0", ping.Headers.GetValues("Docker-Distribution-API-Version").Single());
        }

        var config = Encoding.UTF8.GetBytes("{\"architecture\":\"amd64\",\"os\":\"linux\"}");
        var layer = Encoding.UTF8.GetBytes(new string('x', 1000));
        await _client.PushBlobInChunksAsync(Repository, config, chunkSize: 1000);
        await _client.PushBlobInChunksAsync(Repository, layer, chunkSize: 300);

        var manifest = OciTestClient.ImageManifest(config, layer);
        var digest = OciTestClient.Digest(manifest);
        using (var push = await _client.PushManifestAsync(Repository, "1.0", manifest))
        {
            Assert.Equal(HttpStatusCode.Created, push.StatusCode);
            Assert.Equal(digest, push.Headers.GetValues("Docker-Content-Digest").Single());
            Assert.Equal($"/v2/{Repository}/manifests/{digest}", push.Headers.Location?.ToString());
        }

        using (var head = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Head, $"/v2/{Repository}/manifests/1.0")))
        {
            Assert.Equal(HttpStatusCode.OK, head.StatusCode);
            Assert.Equal(digest, head.Headers.GetValues("Docker-Content-Digest").Single());
            Assert.Equal(OciTestClient.ImageManifestType, head.Content.Headers.ContentType?.MediaType);
            Assert.Equal(Encoding.UTF8.GetByteCount(manifest), head.Content.Headers.ContentLength);
        }

        foreach (var reference in new[] { "1.0", digest })
        {
            using var pull = await _client.GetAsync($"/v2/{Repository}/manifests/{reference}");
            Assert.Equal(HttpStatusCode.OK, pull.StatusCode);
            Assert.Equal(OciTestClient.ImageManifestType, pull.Content.Headers.ContentType?.MediaType);
            Assert.Equal(manifest, await pull.Content.ReadAsStringAsync());
        }

        using (var blob = await _client.GetAsync($"/v2/{Repository}/blobs/{OciTestClient.Digest(layer)}"))
        {
            Assert.Equal(HttpStatusCode.OK, blob.StatusCode);
            Assert.Equal(layer, await blob.Content.ReadAsByteArrayAsync());
        }

        using (var head = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Head, $"/v2/{Repository}/blobs/{OciTestClient.Digest(config)}")))
        {
            Assert.Equal(HttpStatusCode.OK, head.StatusCode);
            Assert.Equal(config.Length, head.Content.Headers.ContentLength);
        }

        using (var range = new HttpRequestMessage(HttpMethod.Get, $"/v2/{Repository}/blobs/{OciTestClient.Digest(layer)}"))
        {
            range.Headers.Range = new RangeHeaderValue(10, 19);
            using var partial = await _client.SendAsync(range);
            Assert.Equal(HttpStatusCode.PartialContent, partial.StatusCode);
            Assert.Equal(layer[10..20], await partial.Content.ReadAsByteArrayAsync());
        }

        Assert.Equal("""{"name":"images/team/app","tags":["1.0"]}""", await _client.GetStringAsync($"/v2/{Repository}/tags/list"));
        Assert.Equal("""{"repositories":["images/team/app"]}""", await _client.GetStringAsync("/v2/_catalog"));

        using var scope = _app.Services.CreateScope();
        var version = await scope.ServiceProvider.GetRequiredService<IContext>().ArtifactVersions
            .Include(v => v.Artifact)
            .SingleAsync();
        Assert.Equal("team/app", version.Artifact.Name);
        Assert.Equal(digest, version.Version);
        Assert.Equal(Encoding.UTF8.GetByteCount(manifest) + config.Length + layer.Length, version.Size);
        Assert.Equal(2, version.Downloads);
    }

    [Fact]
    public async Task BlobOfAnotherRepositoryOfTheFeedIsMounted()
    {
        await _app.CreateOciFeedAsync(Feed);
        var layer = Encoding.UTF8.GetBytes("shared");
        using (var push = await _client.PushBlobAsync(Repository, layer))
        {
            Assert.Equal(HttpStatusCode.Created, push.StatusCode);
        }

        var digest = OciTestClient.Digest(layer);
        using var mount = await _client.PostAsync($"/v2/{Feed}/other/blobs/uploads/?mount={digest}&from={Repository}", null);

        Assert.Equal(HttpStatusCode.Created, mount.StatusCode);
        Assert.Equal($"/v2/{Feed}/other/blobs/{digest}", mount.Headers.Location?.ToString());

        // A blob the feed doesn't have starts an upload instead.
        using var upload = await _client.PostAsync($"/v2/{Feed}/other/blobs/uploads/?mount={OciTestClient.Digest("missing")}&from={Repository}", null);
        Assert.Equal(HttpStatusCode.Accepted, upload.StatusCode);
    }

    [Fact]
    public async Task UploadWithTheWrongDigestIsRefused()
    {
        await _app.CreateOciFeedAsync(Feed);

        using var push = await _client.PushBlobAsync(Repository, Encoding.UTF8.GetBytes("content"), OciTestClient.Digest("other"));

        Assert.Equal(HttpStatusCode.BadRequest, push.StatusCode);
        Assert.Contains("DIGEST_INVALID", await push.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        using var blob = await _client.GetAsync($"/v2/{Repository}/blobs/{OciTestClient.Digest("other")}");
        Assert.Equal(HttpStatusCode.NotFound, blob.StatusCode);
    }

    [Fact]
    public async Task ChunkThatDoesNotStartAtTheEndIsRefused()
    {
        await _app.CreateOciFeedAsync(Feed);
        using var start = await _client.PostAsync($"/v2/{Repository}/blobs/uploads/", null);

        using var request = new HttpRequestMessage(HttpMethod.Patch, start.Headers.Location) { Content = new ByteArrayContent(new byte[10]) };
        request.Content.Headers.TryAddWithoutValidation("Content-Range", "5-14");
        using var patch = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.RequestedRangeNotSatisfiable, patch.StatusCode);
        Assert.Equal("0-0", patch.Headers.GetValues("Range").Single());
    }

    [Fact]
    public async Task ManifestWithAMissingBlobIsRefused()
    {
        await _app.CreateOciFeedAsync(Feed);
        var config = Encoding.UTF8.GetBytes("{}");
        using (await _client.PushBlobAsync(Repository, config))
        {
        }

        var layer = Encoding.UTF8.GetBytes("never pushed");
        using var push = await _client.PushManifestAsync(Repository, "1.0", OciTestClient.ImageManifest(config, layer));

        Assert.Equal(HttpStatusCode.BadRequest, push.StatusCode);
        var error = JsonNode.Parse(await push.Content.ReadAsStringAsync())!["errors"]![0]!;
        Assert.Equal("MANIFEST_BLOB_UNKNOWN", error["code"]!.GetValue<string>());
        Assert.Equal(OciTestClient.Digest(layer), error["detail"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"schemaVersion":1,"name":"app"}""")]
    [InlineData("""{"schemaVersion":2,"mediaType":"application/vnd.oci.image.manifest.v1+json","layers":[]}""")]
    public async Task InvalidManifestIsRefused(string manifest)
    {
        await _app.CreateOciFeedAsync(Feed);

        using var push = await _client.PushManifestAsync(Repository, "1.0", manifest);

        Assert.Equal(HttpStatusCode.BadRequest, push.StatusCode);
        Assert.Contains("MANIFEST_INVALID", await push.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task IndexAndReferrersAreServed()
    {
        await _app.CreateOciFeedAsync(Feed);
        var image = await _client.PushImageAsync(Repository, "amd64");
        var imageSize = (await _client.GetByteArrayAsync($"/v2/{Repository}/manifests/{image}")).Length;

        var index = new JsonObject
        {
            ["schemaVersion"] = 2,
            ["mediaType"] = OciTestClient.IndexType,
            ["manifests"] = new JsonArray(new JsonObject
            {
                ["mediaType"] = OciTestClient.ImageManifestType,
                ["digest"] = image,
                ["size"] = imageSize,
                ["platform"] = new JsonObject { ["os"] = "linux", ["architecture"] = "amd64" },
            }),
        }.ToJsonString();
        using (var push = await _client.PushManifestAsync(Repository, "latest", index, OciTestClient.IndexType))
        {
            Assert.Equal(HttpStatusCode.Created, push.StatusCode);
        }

        // A signature of the image: an artifact manifest whose subject is the image.
        var empty = Encoding.UTF8.GetBytes("{}");
        using (await _client.PushBlobAsync(Repository, empty))
        {
        }

        var signature = new JsonObject
        {
            ["schemaVersion"] = 2,
            ["mediaType"] = OciTestClient.ImageManifestType,
            ["artifactType"] = "application/vnd.dev.cosign.artifact.sig.v1+json",
            ["config"] = OciTestClient.Descriptor("application/vnd.oci.empty.v1+json", empty),
            ["layers"] = new JsonArray(),
            ["subject"] = new JsonObject { ["mediaType"] = OciTestClient.ImageManifestType, ["digest"] = image, ["size"] = imageSize },
        }.ToJsonString();
        using (var push = await _client.PushManifestAsync(Repository, OciTestClient.Digest(signature), signature))
        {
            Assert.Equal(HttpStatusCode.Created, push.StatusCode);
            Assert.Equal(image, push.Headers.GetValues("OCI-Subject").Single());
        }

        using var referrers = await _client.GetAsync($"/v2/{Repository}/referrers/{image}");
        Assert.Equal(HttpStatusCode.OK, referrers.StatusCode);
        Assert.Equal(OciTestClient.IndexType, referrers.Content.Headers.ContentType?.MediaType);
        var manifests = JsonNode.Parse(await referrers.Content.ReadAsStringAsync())!["manifests"]!.AsArray();
        var referrer = Assert.Single(manifests)!;
        Assert.Equal(OciTestClient.Digest(signature), referrer["digest"]!.GetValue<string>());
        Assert.Equal("application/vnd.dev.cosign.artifact.sig.v1+json", referrer["artifactType"]!.GetValue<string>());
        Assert.Equal(Encoding.UTF8.GetByteCount(signature), referrer["size"]!.GetValue<long>());

        using var filtered = await _client.GetAsync($"/v2/{Repository}/referrers/{image}?artifactType=application/spdx%2Bjson");
        Assert.Equal("artifactType", filtered.Headers.GetValues("OCI-Filters-Applied").Single());
        Assert.Empty(JsonNode.Parse(await filtered.Content.ReadAsStringAsync())!["manifests"]!.AsArray());

        // An index of a manifest the repository doesn't have is refused.
        var missing = index.Replace(image, OciTestClient.Digest("missing"), StringComparison.Ordinal);
        using var refused = await _client.PushManifestAsync(Repository, "broken", missing, OciTestClient.IndexType);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
    }

    [Fact]
    public async Task TagsArePagedInLexicalOrder()
    {
        await _app.CreateOciFeedAsync(Feed);
        var digest = await _client.PushImageAsync(Repository, "b");
        foreach (var tag in new[] { "c", "a" })
        {
            var manifest = await _client.GetStringAsync($"/v2/{Repository}/manifests/{digest}");
            using var push = await _client.PushManifestAsync(Repository, tag, manifest);
            Assert.Equal(HttpStatusCode.Created, push.StatusCode);
        }

        using var first = await _client.GetAsync($"/v2/{Repository}/tags/list?n=2");
        Assert.Equal("""{"name":"images/team/app","tags":["a","b"]}""", await first.Content.ReadAsStringAsync());
        Assert.Equal($"</v2/{Repository}/tags/list?n=2&last=b>; rel=\"next\"", first.Headers.GetValues("Link").Single());

        Assert.Equal("""{"name":"images/team/app","tags":["c"]}""", await _client.GetStringAsync($"/v2/{Repository}/tags/list?n=2&last=b"));
    }

    [Fact]
    public async Task DeletedTagAndManifestAreGoneAndTheirBlobsAreCollected()
    {
        await _app.CreateOciFeedAsync(Feed);
        var digest = await _client.PushImageAsync(Repository, "1.0", layerText: "only here");
        var layer = OciTestClient.Digest("only here");

        using (var untag = await _client.DeleteAsync($"/v2/{Repository}/manifests/1.0"))
        {
            Assert.Equal(HttpStatusCode.Accepted, untag.StatusCode);
        }

        Assert.Equal("""{"name":"images/team/app","tags":[]}""", await _client.GetStringAsync($"/v2/{Repository}/tags/list"));
        using (var byDigest = await _client.GetAsync($"/v2/{Repository}/manifests/{digest}"))
        {
            Assert.Equal(HttpStatusCode.OK, byDigest.StatusCode);
        }

        using (var delete = await _client.DeleteAsync($"/v2/{Repository}/manifests/{digest}"))
        {
            Assert.Equal(HttpStatusCode.Accepted, delete.StatusCode);
        }

        using (var gone = await _client.GetAsync($"/v2/{Repository}/manifests/{digest}"))
        {
            Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
            Assert.Contains("MANIFEST_UNKNOWN", await gone.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        using (var upload = await _client.PostAsync($"/v2/{Repository}/blobs/uploads/", null))
        {
            Assert.Equal(HttpStatusCode.Accepted, upload.StatusCode);
        }

        var now = DateTime.Parse("2020-01-01T00:00:00Z").ToUniversalTime();

        // The first run only notes the unreferenced blobs: a new blob has no manifest yet.
        Assert.Equal((0, 0), await CollectGarbageAsync(now));
        await AssertBlobAsync(layer, HttpStatusCode.OK);

        Assert.Equal((0, 0), await CollectGarbageAsync(now.AddMinutes(30)));
        await AssertBlobAsync(layer, HttpStatusCode.OK);

        Assert.Equal((2, 1), await CollectGarbageAsync(now.AddDays(2)));
        await AssertBlobAsync(layer, HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task BlobsOfAManifestAreKeptByTheGarbageCollection()
    {
        await _app.CreateOciFeedAsync(Feed);
        await _client.PushImageAsync(Repository, "1.0", layerText: "kept");

        var now = DateTime.Parse("2020-01-01T00:00:00Z").ToUniversalTime();
        Assert.Equal((0, 0), await CollectGarbageAsync(now));
        Assert.Equal((0, 0), await CollectGarbageAsync(now.AddDays(1)));

        await AssertBlobAsync(OciTestClient.Digest("kept"), HttpStatusCode.OK);
    }

    [Theory]
    // The API is only at /v2/{feed}/ on the host.
    [InlineData("feeds/images/v2/images/team/app/tags/list")]
    // The feed must be an OCI feed.
    [InlineData("v2/default/team/app/tags/list")]
    // An invalid repository name.
    [InlineData("v2/images/Team/App/tags/list")]
    public async Task OtherPathsAreNotFound(string path)
    {
        await _app.CreateOciFeedAsync(Feed);
        await _client.PushImageAsync(Repository, "1.0");

        using var response = await _client.GetAsync(path);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private async Task AssertBlobAsync(string digest, HttpStatusCode expected)
    {
        using var response = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Head, $"/v2/{Repository}/blobs/{digest}"));
        Assert.Equal(expected, response.StatusCode);
    }

    private async Task<(int, int)> CollectGarbageAsync(DateTime now)
    {
        using var scope = _app.Services.CreateScope();
        var services = scope.ServiceProvider;
        var time = new Mock<SystemTime>();
        time.Setup(t => t.UtcNow).Returns(now);

        var collector = new OciGarbageCollector(
            services.GetRequiredService<IContext>(),
            services.GetRequiredService<IStorageService>(),
            services.GetRequiredService<OciBlobStore>(),
            time.Object,
            NullLogger<OciGarbageCollector>.Instance);

        return await collector.RunAsync(CancellationToken.None);
    }

    public void Dispose()
    {
        _client.Dispose();
        _app.Dispose();
    }
}
