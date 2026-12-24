using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using PaGetto.Core.Entities;
using PaGetto.Core.Feeds;
using PaGetto.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace PaGetto.Tests;

/// <summary>
/// A server with the sample extension (<c>samples/TemplateFeedType</c>) in its extensions folder.
/// </summary>
public class FeedTypeExtensionIntegrationTests : IDisposable
{
    private const string Feed = "templates";
    private const FeedType TemplateType = (FeedType)1000;

    private readonly ITestOutputHelper _output;
    private readonly PaGettoApplication _app;
    private readonly HttpClient _client;

    public FeedTypeExtensionIntegrationTests(ITestOutputHelper output)
    {
        _output = output;
        _app = CreateApp(output);
        _client = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
    }

    [Fact]
    public async Task ServesTheProtocolOfTheExtension()
    {
        await CreateFeedAsync();
        var archive = CreateTemplate("Web-App", "1.10.0");

        using var upload = await UploadAsync("Web-App", "1.10.0", archive);
        Assert.Equal(HttpStatusCode.Created, upload.StatusCode);
        using var older = await UploadAsync("Web-App", "1.9.0");
        Assert.Equal(HttpStatusCode.Created, older.StatusCode);
        using var again = await UploadAsync("Web-App", "1.10.0");
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        using var mismatch = await UploadAsync("Web-App", "2.0.0", archive);
        Assert.Equal(HttpStatusCode.BadRequest, mismatch.StatusCode);

        // Ordered by the extension's comparer.
        Assert.Equal("""{"web-app":["1.10.0","1.9.0"]}""", await _client.GetStringAsync($"feeds/{Feed}/templates/index.json"));
        Assert.Equal(archive, await _client.GetByteArrayAsync($"feeds/{Feed}/templates/Web-App/1.10.0.zip"));
    }

    [Fact]
    public async Task RoutesOnlyAnswerOnFeedsOfTheType()
    {
        using var response = await _client.GetAsync("feeds/default/templates/index.json");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task AdminCreatesAFeedOfTheType()
    {
        const string password = "LocalPassword123!";
        using var app = CreateApp(_output, dict => dict["Authentication:Mode"] = "Local");
        await WebUiSession.SeedLocalUserAsync(app, "admin", password, isAdmin: true);
        using var admin = await WebUiSession.SignInAsync(app, "admin", password);

        Assert.Contains("<option value=\"Template\">Template</option>", await admin.GetStringAsync("/Admin/Feeds"), StringComparison.Ordinal);

        using var created = await admin.PostFormAsync("/Admin/Feeds", "Create", new Dictionary<string, string>
        {
            { "NewSlug", "from-ui" },
            { "NewName", "From the UI" },
            { "NewType", "Template" },
        });
        Assert.Contains("data-copy=\"http://localhost/feeds/from-ui/templates\"", await created.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Contains("This feed type doesn't support mirrors.", WebUtility.HtmlDecode(await admin.GetStringAsync("/Admin/Feeds/from-ui/Settings")), StringComparison.Ordinal);

        using var unknown = await admin.PostFormAsync("/Admin/Feeds", "Create", new Dictionary<string, string>
        {
            { "NewSlug", "unknown" },
            { "NewName", "Unknown" },
            { "NewType", "1999" },
        });
        Assert.Contains("Unknown feed type.", await unknown.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        // The API has the type by its key.
        using var viaApi = await admin.Client.PostAsJsonAsync("/api/v1/feeds", new { slug = "from-api", name = "From the API", type = "Template" });
        Assert.Equal(HttpStatusCode.Created, viaApi.StatusCode);
        Assert.Contains("\"type\":\"Template\"", await viaApi.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        // Without credentials, the extension's routes ask for them as those of other types do.
        using var anonymous = await app.CreateClient().GetAsync("/feeds/from-ui/templates/index.json");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal("Basic realm=\"PaGetto\"", anonymous.Headers.WwwAuthenticate.ToString());
    }

    [Fact]
    public async Task WebUiShowsTheFeed()
    {
        await CreateFeedAsync();
        using var upload = await UploadAsync("Web-App", "1.10.0");
        Assert.Equal(HttpStatusCode.Created, upload.StatusCode);

        var list = await _client.GetStringAsync($"feeds/{Feed}/");
        Assert.Contains("Web-App", list, StringComparison.Ordinal);
        Assert.Contains($"curl -O http://localhost/feeds/{Feed}/templates/Web-App/1.10.0.zip", list, StringComparison.Ordinal);

        var page = await _client.GetStringAsync($"feeds/{Feed}/artifacts/web-app");
        Assert.Contains("<h1>Web-App</h1>", page, StringComparison.Ordinal);
        Assert.Contains("<span>Author</span><span>Contoso &lt;dev&gt;</span>", page, StringComparison.Ordinal);
        Assert.Contains($"href=\"http://localhost/feeds/{Feed}/templates/Web-App/1.10.0.zip\"", page, StringComparison.Ordinal);

        // The homepage of the package is a script, which is not a link.
        Assert.DoesNotContain("javascript:alert", page, StringComparison.Ordinal);

        // The Razor view is the extension's own.
        var connect = await _client.GetStringAsync($"feeds/{Feed}/connect");
        Assert.Contains("Use this feed as a repository of project templates.", connect, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SbomReadsTheManifestThroughTheExtension()
    {
        await CreateFeedAsync();
        using var upload = await UploadAsync("Web-App", "1.10.0");

        var sbom = await _client.GetStringAsync($"feeds/{Feed}/api/v1/sbom/web-app/1.10.0");

        Assert.Contains("Web-App", sbom, StringComparison.Ordinal);
        Assert.Contains("MIT", sbom, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FeedOfAMissingExtensionIsStillShown()
    {
        using (var scope = _app.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IFeedService>()
                .CreateFeedAsync(new Feed { Slug = "gone", Name = "gone", Type = (FeedType)1999 }, CancellationToken.None);
        }

        Assert.Contains("Unknown (1999)", await _client.GetStringAsync("feeds/gone/"), StringComparison.Ordinal);
        Assert.Contains("http://localhost/feeds/gone", await _client.GetStringAsync("feeds/gone/connect"), StringComparison.Ordinal);
    }

    [Fact]
    public void ConfiguredFolderMustExist()
    {
        using var app = new PaGettoApplication(_output, inMemoryConfiguration: dict => dict["ExtensionsPath"] = "missing-extensions");

        Assert.ThrowsAny<DirectoryNotFoundException>(() => app.CreateClient());
    }

    public void Dispose()
    {
        _client.Dispose();
        _app.Dispose();
    }

    private static PaGettoApplication CreateApp(ITestOutputHelper output, Action<Dictionary<string, string>> configure = null)
    {
        return new PaGettoApplication(output, inMemoryConfiguration: dict =>
        {
            dict["ExtensionsPath"] = Path.Combine(AppContext.BaseDirectory, "extensions");
            configure?.Invoke(dict);
        });
    }

    private async Task<Feed> CreateFeedAsync()
    {
        using var scope = _app.Services.CreateScope();

        return await scope.ServiceProvider.GetRequiredService<IFeedService>()
            .CreateFeedAsync(new Feed { Slug = Feed, Name = Feed, Type = TemplateType }, CancellationToken.None);
    }

    private async Task<HttpResponseMessage> UploadAsync(string name, string version, byte[] archive = null)
    {
        return await _client.PutAsync($"feeds/{Feed}/templates/{name}/{version}.zip", new ByteArrayContent(archive ?? CreateTemplate(name, version)));
    }

    private static byte[] CreateTemplate(string name, string version)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var entry = zip.CreateEntry("template.json").Open();
            entry.Write(Encoding.UTF8.GetBytes($$"""{"name":"{{name}}","version":"{{version}}","description":"A template","author":"Contoso <dev>","license":"MIT","homepage":"javascript:alert(1)"}"""));
        }

        return stream.ToArray();
    }
}
