using System;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using PaGetto.Core.Entities;
using PaGetto.Core.Feeds;
using PaGetto.Core.Tests.Support;
using ZstdSharp;

namespace PaGetto.Tests.Support;

/// <summary>
/// What tests of conda feeds share: creating a feed, the requests of conda, and uploads.
/// </summary>
internal static class CondaTestClient
{
    /// <summary>
    /// Creates a conda feed, optionally with one mirror.
    /// </summary>
    public static async Task<Feed> CreateCondaFeedAsync(
        this WebApplicationFactory<Startup> factory,
        string slug,
        string mirrorSource = null,
        Action<Feed> configure = null)
    {
        using var scope = factory.Services.CreateScope();
        var feedService = scope.ServiceProvider.GetRequiredService<IFeedService>();

        var feed = new Feed { Slug = slug, Name = slug, Type = FeedType.Conda };
        if (mirrorSource != null)
        {
            feed.Mirrors.Add(new FeedMirror { Enabled = true, PackageSource = mirrorSource });
        }

        configure?.Invoke(feed);

        return await feedService.CreateFeedAsync(feed, CancellationToken.None);
    }

    /// <summary>
    /// Reads a subdir's index as conda does, from <c>repodata.json.zst</c>.
    /// </summary>
    public static async Task<JsonObject> GetRepodataAsync(this HttpClient client, string feedSlug, string subdir = "noarch")
    {
        var compressed = await client.GetByteArrayAsync($"feeds/{feedSlug}/conda/{subdir}/repodata.json.zst");
        using var decompressor = new Decompressor();
        return JsonNode.Parse(decompressor.Unwrap(compressed))!.AsObject();
    }

    /// <summary>
    /// Uploads a package built by <see cref="CondaPackageBuilder"/> to its subdir.
    /// </summary>
    public static async Task<HttpResponseMessage> UploadCondaPackageAsync(
        this HttpClient client,
        string feedSlug,
        string name,
        string version,
        string build = "0",
        string subdir = "noarch",
        bool condaFormat = true,
        string content = "Hello\n")
    {
        var package = CondaPackageBuilder.Create(name, version, build, subdir, condaFormat, content: content);
        return await client.UploadCondaFileAsync(feedSlug, subdir, CondaPackageBuilder.FileName(name, version, build, condaFormat), package);
    }

    /// <summary>
    /// Uploads a file to <c>{subdir}/{fileName}</c>.
    /// </summary>
    public static async Task<HttpResponseMessage> UploadCondaFileAsync(this HttpClient client, string feedSlug, string subdir, string fileName, byte[] package)
    {
        var content = new ByteArrayContent(package);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

        return await client.PutAsync($"feeds/{feedSlug}/conda/{subdir}/{fileName}", content);
    }
}
