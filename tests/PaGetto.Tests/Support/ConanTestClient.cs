using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using PaGetto.Core.Entities;
using PaGetto.Core.Feeds;
using Xunit;

namespace PaGetto.Tests.Support;

/// <summary>
/// What tests of Conan feeds share: creating a feed, and uploading a recipe revision and a binary
/// the way <c>conan upload</c> does, one file at a time with the manifest last.
/// </summary>
internal static class ConanTestClient
{
    public const string RecipeRevision = "0123456789abcdef0123456789abcdef";
    public const string PackageId = "ae31f4f7984f94788aa6945a68ab71ea3440d27f";
    public const string PackageRevision = "53e89aa9ec473a74caab0c3307574757";

    public const string Conanfile = """
        from conan import ConanFile

        class HelloConan(ConanFile):
            name = "hello"
            description = "Says hello"
            license = "MIT"
            settings = "os", "arch"
        """;

    public const string Info = "[settings]\narch=x86_64\nos=Linux\n\n[options]\nshared=False\n";

    /// <summary>
    /// Creates a Conan feed, optionally with one mirror.
    /// </summary>
    public static async Task<Feed> CreateConanFeedAsync(
        this WebApplicationFactory<Startup> factory,
        string slug,
        string mirrorSource = null,
        Action<Feed> configure = null)
    {
        using var scope = factory.Services.CreateScope();
        var feedService = scope.ServiceProvider.GetRequiredService<IFeedService>();

        var feed = new Feed { Slug = slug, Name = slug, Type = FeedType.Conan };
        if (mirrorSource != null)
        {
            feed.Mirrors.Add(new FeedMirror { Enabled = true, PackageSource = mirrorSource });
        }

        configure?.Invoke(feed);

        return await feedService.CreateFeedAsync(feed, CancellationToken.None);
    }

    /// <summary>
    /// The URL of a recipe in the feed's REST API, e.g. for <c>hello/1.0/_/_</c>.
    /// </summary>
    public static string Url(string feedSlug, string reference, string rest = null)
    {
        return $"feeds/{feedSlug}/conan/v2/conans/{reference}" + (rest == null ? string.Empty : "/" + rest);
    }

    /// <summary>
    /// The URL of a binary's revision below a recipe revision.
    /// </summary>
    public static string PackageUrl(string feedSlug, string reference, string rest, string recipeRevision = RecipeRevision)
    {
        return Url(feedSlug, reference, $"revisions/{recipeRevision}/packages/{PackageId}/revisions/{PackageRevision}/{rest}");
    }

    /// <summary>
    /// Uploads the files of a recipe revision, the manifest last.
    /// </summary>
    public static async Task UploadConanRecipeAsync(
        this HttpClient client,
        string feedSlug,
        string reference,
        string recipeRevision = RecipeRevision,
        string conanfile = Conanfile)
    {
        var files = Url(feedSlug, reference, $"revisions/{recipeRevision}/files");
        await client.PutConanFileAsync($"{files}/conan_export.tgz", [1, 2, 3]);
        await client.PutConanFileAsync($"{files}/conanfile.py", Encoding.UTF8.GetBytes(conanfile));
        await client.PutConanFileAsync($"{files}/conanmanifest.txt", Encoding.UTF8.GetBytes("1700000000\nconanfile.py: abc\n"));
    }

    /// <summary>
    /// Uploads the files of a binary's revision, the manifest last.
    /// </summary>
    public static async Task UploadConanPackageAsync(this HttpClient client, string feedSlug, string reference, string recipeRevision = RecipeRevision)
    {
        var files = PackageUrl(feedSlug, reference, "files", recipeRevision);
        await client.PutConanFileAsync($"{files}/conan_package.tgz", [4, 5, 6]);
        await client.PutConanFileAsync($"{files}/conaninfo.txt", Encoding.UTF8.GetBytes(Info));
        await client.PutConanFileAsync($"{files}/conanmanifest.txt", Encoding.UTF8.GetBytes("1700000000\nconaninfo.txt: def\n"));
    }

    /// <summary>
    /// Uploads a file and asserts that it was stored.
    /// </summary>
    public static async Task PutConanFileAsync(this HttpClient client, string url, byte[] content)
    {
        using var response = await client.PutAsync(url, new ByteArrayContent(content));
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"PUT {url}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
    }
}
