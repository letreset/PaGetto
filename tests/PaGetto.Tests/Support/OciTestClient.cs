using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using PaGetto.Core.Entities;
using PaGetto.Core.Feeds;
using Xunit;

namespace PaGetto.Tests.Support;

/// <summary>
/// What tests of OCI feeds share: creating a feed, and the requests container clients send.
/// </summary>
internal static class OciTestClient
{
    public const string ImageManifestType = "application/vnd.oci.image.manifest.v1+json";
    public const string IndexType = "application/vnd.oci.image.index.v1+json";
    public const string ConfigType = "application/vnd.oci.image.config.v1+json";
    public const string LayerType = "application/vnd.oci.image.layer.v1.tar+gzip";

    public static async Task<Feed> CreateOciFeedAsync(this WebApplicationFactory<Startup> factory, string slug, Action<Feed> configure = null)
    {
        using var scope = factory.Services.CreateScope();
        var feedService = scope.ServiceProvider.GetRequiredService<IFeedService>();

        var feed = new Feed { Slug = slug, Name = slug, Type = FeedType.Oci };
        configure?.Invoke(feed);

        return await feedService.CreateFeedAsync(feed, CancellationToken.None);
    }

    public static string Digest(byte[] content)
    {
        return "sha256:" + Convert.ToHexStringLower(SHA256.HashData(content));
    }

    public static string Digest(string content)
    {
        return Digest(Encoding.UTF8.GetBytes(content));
    }

    /// <summary>
    /// An image manifest with a config and layers.
    /// </summary>
    public static string ImageManifest(byte[] config, params byte[][] layers)
    {
        var json = new JsonObject
        {
            ["schemaVersion"] = 2,
            ["mediaType"] = ImageManifestType,
            ["config"] = Descriptor(ConfigType, config),
            ["layers"] = new JsonArray(layers.Select(l => (JsonNode)Descriptor(LayerType, l)).ToArray()),
        };

        return json.ToJsonString();
    }

    public static JsonObject Descriptor(string mediaType, byte[] content)
    {
        return new JsonObject { ["mediaType"] = mediaType, ["digest"] = Digest(content), ["size"] = content.Length };
    }

    /// <summary>
    /// Uploads a blob as Docker does: a POST, a PATCH per chunk, and a PUT with the digest.
    /// </summary>
    public static async Task PushBlobInChunksAsync(this HttpClient client, string repository, byte[] content, int chunkSize)
    {
        using var start = await client.PostAsync($"/v2/{repository}/blobs/uploads/", null);
        Assert.Equal(HttpStatusCode.Accepted, start.StatusCode);
        var location = start.Headers.Location!.ToString();

        for (var offset = 0; offset < content.Length; offset += chunkSize)
        {
            var length = Math.Min(chunkSize, content.Length - offset);
            using var request = new HttpRequestMessage(HttpMethod.Patch, location)
            {
                Content = new ByteArrayContent(content, offset, length),
            };
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            request.Content.Headers.TryAddWithoutValidation("Content-Range", $"{offset}-{offset + length - 1}");

            using var patch = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.Accepted, patch.StatusCode);
            Assert.Equal($"0-{offset + length - 1}", patch.Headers.GetValues("Range").Single());
            location = patch.Headers.Location!.ToString();
        }

        using var finish = await client.PutAsync($"{location}?digest={Digest(content)}", null);
        Assert.Equal(HttpStatusCode.Created, finish.StatusCode);
    }

    /// <summary>
    /// Uploads a blob in one request, as Helm and ORAS do.
    /// </summary>
    public static async Task<HttpResponseMessage> PushBlobAsync(this HttpClient client, string repository, byte[] content, string digest = null)
    {
        return await client.PostAsync($"/v2/{repository}/blobs/uploads/?digest={digest ?? Digest(content)}", new ByteArrayContent(content));
    }

    public static async Task<HttpResponseMessage> PushManifestAsync(this HttpClient client, string repository, string reference, string manifest, string mediaType = ImageManifestType)
    {
        var content = new StringContent(manifest, Encoding.UTF8);
        content.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
        return await client.PutAsync($"/v2/{repository}/manifests/{reference}", content);
    }

    /// <summary>
    /// Pushes an image with one config and one layer under a tag.
    /// </summary>
    /// <returns>The manifest's digest.</returns>
    public static async Task<string> PushImageAsync(this HttpClient client, string repository, string tag, string layerText = "layer")
    {
        var config = Encoding.UTF8.GetBytes("{\"architecture\":\"amd64\",\"os\":\"linux\"}");
        var layer = Encoding.UTF8.GetBytes(layerText);
        using (var pushConfig = await client.PushBlobAsync(repository, config))
        {
            Assert.Equal(HttpStatusCode.Created, pushConfig.StatusCode);
        }

        using (var pushLayer = await client.PushBlobAsync(repository, layer))
        {
            Assert.Equal(HttpStatusCode.Created, pushLayer.StatusCode);
        }

        var manifest = ImageManifest(config, layer);
        using var push = await client.PushManifestAsync(repository, tag, manifest);
        Assert.Equal(HttpStatusCode.Created, push.StatusCode);

        return Digest(manifest);
    }
}
