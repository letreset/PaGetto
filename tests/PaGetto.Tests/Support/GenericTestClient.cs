using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using PaGetto.Core.Entities;
using PaGetto.Core.Feeds;
using Xunit;

namespace PaGetto.Tests.Support;

/// <summary>
/// What tests of generic feeds share: creating a feed, and uploading files the way <c>curl -T</c> does.
/// </summary>
internal static class GenericTestClient
{
    /// <summary>
    /// Creates a generic feed, optionally with one mirror.
    /// </summary>
    public static async Task<Feed> CreateGenericFeedAsync(
        this WebApplicationFactory<Startup> factory,
        string slug,
        string mirrorSource = null,
        Action<Feed> configure = null)
    {
        using var scope = factory.Services.CreateScope();
        var feedService = scope.ServiceProvider.GetRequiredService<IFeedService>();

        var feed = new Feed { Slug = slug, Name = slug, Type = FeedType.Generic };
        if (mirrorSource != null)
        {
            feed.Mirrors.Add(new FeedMirror { Enabled = true, PackageSource = mirrorSource });
        }

        configure?.Invoke(feed);

        return await feedService.CreateFeedAsync(feed, CancellationToken.None);
    }

    /// <summary>
    /// The URL of a path in the feed's files.
    /// </summary>
    public static string Url(string feedSlug, string path)
    {
        return $"feeds/{feedSlug}/files/{path}";
    }

    /// <summary>
    /// Uploads a file and asserts that it was stored.
    /// </summary>
    public static async Task UploadAsync(this HttpClient client, string feedSlug, string path, byte[] content)
    {
        using var response = await client.PutAsync(Url(feedSlug, path), new ByteArrayContent(content));
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"PUT {path}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
    }
}
