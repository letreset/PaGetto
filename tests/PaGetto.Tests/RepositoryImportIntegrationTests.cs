using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PaGetto.Core.Entities;
using PaGetto.Core.Migration;
using PaGetto.Core.Tests.Support;
using PaGetto.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace PaGetto.Tests;

/// <summary>
/// Copying a repository of Artifactory or Nexus into a feed, and what clients get from the feed then.
/// </summary>
public class RepositoryImportIntegrationTests : IDisposable
{
    private const string FeedSlug = "target";
    private const string NuGetUrl = "v3/package/testdata/1.2.3/testdata.1.2.3.nupkg";

    private readonly ITestOutputHelper _output;
    private readonly List<ImportedFile> _reports = [];
    private PaGettoApplication _app;
    private HttpClient _client;

    public RepositoryImportIntegrationTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public async Task CopiesNpmPackagesFromNexus()
    {
        using var server = new RepositoryManagerHandler();
        var stable = NpmTarballBuilder.Create("@contoso/lib", "1.0.0");
        var beta = NpmTarballBuilder.Create("@contoso/lib", "2.0.0-beta.1");
        server.AddToNexus("npm", "contoso", "lib", "1.0.0", "@contoso/lib/-/lib-1.0.0.tgz", stable);
        server.AddToNexus("npm", "contoso", "lib", "2.0.0-beta.1", "@contoso/lib/-/lib-2.0.0-beta.1.tgz", beta);
        AddPackument(server, $"/repository/{RepositoryManagerHandler.Repository}/@contoso/lib", deprecated: "Use v2.");
        Start(server);
        await _app.CreateNpmFeedAsync(FeedSlug);

        var counts = await ImportAsync(RepositoryManager.Nexus);

        Assert.Equal(2, counts[ImportOutcome.Copied]);
        Assert.All(_reports, r => Assert.Equal(ImportOutcome.Copied, r.Outcome));
        var document = await _client.GetJsonObjectAsync(NpmTestClient.PackageUrl(FeedSlug, "@contoso/lib"));
        Assert.Equal("1.0.0", (string)document["dist-tags"]["latest"]);
        Assert.Equal("2.0.0-beta.1", (string)document["dist-tags"]["next"]);
        Assert.Equal("Use v2.", (string)document["versions"]["1.0.0"]["deprecated"]);
        Assert.StartsWith("2017-01-02T03:04:05", (string)document["time"]["1.0.0"], StringComparison.Ordinal);
        Assert.Equal(stable, await _client.GetByteArrayAsync((string)document["versions"]["1.0.0"]["dist"]["tarball"]));

        // Nothing is downloaded a second time.
        server.Downloads.Clear();
        var again = await ImportAsync(RepositoryManager.Nexus);
        Assert.Equal((0, 2), (again[ImportOutcome.Copied], again[ImportOutcome.AlreadyThere]));
        Assert.Empty(server.Downloads);
    }

    [Fact]
    public async Task CopiesNpmPackagesFromArtifactory()
    {
        using var server = new RepositoryManagerHandler { PackageType = "Npm" };
        server.AddToArtifactory("lib/-/lib-1.0.0.tgz", NpmTarballBuilder.Create("lib", "1.0.0"));
        server.AddToArtifactory("uploads/lib.tgz", NpmTarballBuilder.Create("lib", "2.0.0-beta.1"), ("npm.name", "lib"), ("npm.version", "2.0.0-beta.1"));
        server.AddToArtifactory(".npm/lib/package.json", "{}"u8.ToArray());
        AddPackument(server, $"/artifactory/api/npm/{RepositoryManagerHandler.Repository}/lib", deprecated: null);
        Start(server);
        await _app.CreateNpmFeedAsync(FeedSlug);

        var counts = await ImportAsync(RepositoryManager.Artifactory);

        Assert.Equal((2, 1), (counts[ImportOutcome.Copied], counts[ImportOutcome.Skipped]));
        Assert.Equal(0, counts[ImportOutcome.Failed]);
        var document = await _client.GetJsonObjectAsync(NpmTestClient.PackageUrl(FeedSlug, "lib"));
        Assert.Equal("2.0.0-beta.1", (string)document["dist-tags"]["next"]);
        Assert.Equal(["1.0.0", "2.0.0-beta.1"], document["versions"].AsObject().Select(v => v.Key));
    }

    [Fact]
    public async Task AppliesADeprecationMadeSinceTheFirstRun()
    {
        using var server = new RepositoryManagerHandler();
        server.AddToNexus("npm", null, "lib", "1.0.0", "lib/-/lib-1.0.0.tgz", NpmTarballBuilder.Create("lib", "1.0.0"));
        Start(server);
        await _app.CreateNpmFeedAsync(FeedSlug);

        // Without the package's document the package is copied, and the rest is reported.
        var first = await ImportAsync(RepositoryManager.Nexus);
        Assert.Equal((1, 1), (first[ImportOutcome.Copied], first[ImportOutcome.Failed]));
        Assert.Contains("dist-tags", _reports[^1].Message, StringComparison.Ordinal);

        // Every run reads the documents again.
        AddPackument(server, $"/repository/{RepositoryManagerHandler.Repository}/lib", deprecated: "Old.");
        await ImportAsync(RepositoryManager.Nexus);

        var document = await _client.GetJsonObjectAsync(NpmTestClient.PackageUrl(FeedSlug, "lib"));
        Assert.Equal("Old.", (string)document["versions"]["1.0.0"]["deprecated"]);
    }

    [Theory]
    [InlineData(RepositoryManager.Artifactory)]
    [InlineData(RepositoryManager.Nexus)]
    public async Task CopiesNuGetPackages(RepositoryManager manager)
    {
        using var server = new RepositoryManagerHandler { PackageType = "NuGet" };
        var package = TestResources.GetResourceStream(TestResources.Package).ToArray();
        var symbols = TestResources.GetResourceStream(TestResources.SymbolPackage).ToArray();
        server.AddToArtifactory("TestData.1.2.3.nupkg", package);
        server.AddToArtifactory("TestData.1.2.3.snupkg", symbols, ("nuget.id", "TestData"), ("nuget.version", "1.2.3"));
        server.AddToNexus("nuget", "", "TestData", "1.2.3", "TestData/1.2.3", package);
        Start(server);

        var counts = await ImportAsync(manager, Feed.DefaultSlug);

        Assert.Equal(1, counts[ImportOutcome.Copied]);
        Assert.Equal(manager == RepositoryManager.Artifactory ? 1 : 0, counts[ImportOutcome.Skipped]);
        Assert.Equal(package, await _client.GetByteArrayAsync(NuGetUrl));

        using var scope = _app.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<IContext>();
        Assert.Equal(RepositoryManagerHandler.Created, (await context.Packages.SingleAsync()).Published);
        var audit = await context.AuditEvents.SingleAsync(e => e.Event == RepositoryImporter.ImportedEvent);
        Assert.Equal((Feed.DefaultSlug, "tester"), (audit.Feed, audit.Actor));

        var again = await ImportAsync(manager, Feed.DefaultSlug);
        Assert.Equal((0, 1), (again[ImportOutcome.Copied], again[ImportOutcome.AlreadyThere]));
    }

    [Fact]
    public async Task CopiesMavenVersionsAndKeepsWhatTheFeedHas()
    {
        using var server = new RepositoryManagerHandler { PackageType = "Maven" };
        var jar = MavenTestClient.Jar("from artifactory");
        foreach (var version in new[] { "1.0", "2.0" })
        {
            server.AddToArtifactory($"com/example/my-lib/{version}/my-lib-{version}.pom", Encoding.UTF8.GetBytes(MavenTestClient.Pom("com.example", "my-lib", version)));
            server.AddToArtifactory($"com/example/my-lib/{version}/my-lib-{version}.jar", jar);
        }

        server.AddToArtifactory("com/example/my-lib/2.0/my-lib-2.0.jar.sha1", "x"u8.ToArray());
        server.AddToArtifactory("com/example/my-lib/maven-metadata.xml", "x"u8.ToArray());
        server.AddToArtifactory("archetype-catalog.xml", "x"u8.ToArray());
        Start(server);
        await _app.CreateMavenFeedAsync(FeedSlug);
        var own = MavenTestClient.Jar("own");
        await _client.PutFileAsync(MavenTestClient.FileUrl(FeedSlug, "com.example", "my-lib", "1.0", "my-lib-1.0.jar"), own);

        var counts = await ImportAsync(RepositoryManager.Artifactory);

        Assert.Equal((3, 1, 1, 0), (counts[ImportOutcome.Copied], counts[ImportOutcome.Conflict], counts[ImportOutcome.Skipped], counts[ImportOutcome.Failed]));
        Assert.Equal("com/example/my-lib/1.0/my-lib-1.0.jar", _reports.Single(r => r.Outcome == ImportOutcome.Conflict).Path);
        Assert.Equal(own, await _client.GetByteArrayAsync(MavenTestClient.FileUrl(FeedSlug, "com.example", "my-lib", "1.0", "my-lib-1.0.jar")));
        Assert.Equal(jar, await _client.GetByteArrayAsync(MavenTestClient.FileUrl(FeedSlug, "com.example", "my-lib", "2.0", "my-lib-2.0.jar")));
        Assert.Equal(RepositoryManagerHandler.Created, await GetPublishedAsync("com.example:my-lib", "2.0"));
    }

    [Theory]
    [InlineData(RepositoryManager.Artifactory)]
    [InlineData(RepositoryManager.Nexus)]
    public async Task CopiesPythonPackages(RepositoryManager manager)
    {
        using var server = new RepositoryManagerHandler { PackageType = "Pypi" };
        var page = new StringBuilder();
        foreach (var version in new[] { "1.0", "2.0" })
        {
            var fileName = PyPITestClient.WheelFileName("my-package", version);
            server.AddToArtifactory($"my-package/{version}/{fileName}", PyPITestClient.Wheel("my-package", version));
            server.AddToNexus("pypi", "", "my-package", version, $"packages/my-package/{version}/{fileName}", PyPITestClient.Wheel("my-package", version));
            page.Append($"""<a href="../../{fileName}"{(version == "1.0" ? " data-yanked=\"broken\"" : "")}>{fileName}</a>""");
        }

        server.AddDocument($"/artifactory/api/pypi/{RepositoryManagerHandler.Repository}/simple/my-package/", "text/html", page.ToString());
        server.AddDocument($"/repository/{RepositoryManagerHandler.Repository}/simple/my-package/", "text/html", page.ToString());
        Start(server);
        await _app.CreatePyPIFeedAsync(FeedSlug);

        var counts = await ImportAsync(manager);

        Assert.Equal((2, 0), (counts[ImportOutcome.Copied], counts[ImportOutcome.Failed]));
        using var project = await _client.GetSimpleJsonAsync(PyPITestClient.ProjectUrl(FeedSlug, "my-package"));
        var files = project.RootElement.GetProperty("files").EnumerateArray().ToList();
        Assert.Equal([true, false], files.Select(f => f.GetProperty("yanked").ValueKind != JsonValueKind.False));
        Assert.Equal(RepositoryManagerHandler.Created, await GetPublishedAsync("my-package", "2.0"));
    }

    [Fact]
    public async Task ContinuesWithWhatAnEarlierRunDidNotCopy()
    {
        using var server = new RepositoryManagerHandler { PackageType = "Maven" };
        var paths = new List<string>();
        for (var i = 1; i <= 15; i++)
        {
            paths.Add($"com/example/my-lib/{i}/my-lib-{i}.jar");
            server.AddToArtifactory(paths[^1], MavenTestClient.Jar($"{i}"));
        }

        server.Broken.Add(paths[0]);
        Start(server);
        await _app.CreateMavenFeedAsync(FeedSlug);

        var first = await ImportAsync(RepositoryManager.Artifactory);
        Assert.Equal((14, 1), (first[ImportOutcome.Copied], first[ImportOutcome.Failed]));
        Assert.Equal(paths[0], _reports.Single(r => r.Outcome == ImportOutcome.Failed).Path);

        server.Broken.Clear();
        server.Downloads.Clear();
        var second = await ImportAsync(RepositoryManager.Artifactory);
        Assert.Equal((1, 14), (second[ImportOutcome.Copied], second[ImportOutcome.AlreadyThere]));
        Assert.Equal([paths[0]], server.Downloads);
    }

    [Fact]
    public async Task StopsWhenTheServerIsGone()
    {
        using var server = new RepositoryManagerHandler { PackageType = "Maven" };
        for (var i = 1; i <= 15; i++)
        {
            server.AddToArtifactory($"com/example/my-lib/{i}/my-lib-{i}.jar", MavenTestClient.Jar($"{i}"));
        }

        server.IsGone = true;
        Start(server);
        await _app.CreateMavenFeedAsync(FeedSlug);

        var e = await Assert.ThrowsAsync<RepositoryImportException>(() => ImportAsync(RepositoryManager.Artifactory));

        Assert.Contains("Run the import again", e.Message, StringComparison.Ordinal);
        Assert.Equal(10, _reports.Count);
    }

    [Fact]
    public async Task RefusesADamagedDownload()
    {
        const string Path = "com/example/my-lib/1/my-lib-1.jar";
        using var server = new RepositoryManagerHandler { PackageType = "Maven" };
        server.AddToArtifactory(Path, MavenTestClient.Jar("1"));
        server.Damage($"/artifactory/{RepositoryManagerHandler.Repository}/{Path}");
        Start(server);
        await _app.CreateMavenFeedAsync(FeedSlug);

        var counts = await ImportAsync(RepositoryManager.Artifactory);

        Assert.Equal(1, counts[ImportOutcome.Failed]);
        Assert.Contains("checksum", _reports[0].Message, StringComparison.Ordinal);
        using var response = await _client.GetAsync(MavenTestClient.Url(FeedSlug, Path));
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData(RepositoryManager.Artifactory, "npm", RepositoryManagerHandler.Password, "has the package type NuGet")]
    [InlineData(RepositoryManager.Nexus, "npm", RepositoryManagerHandler.Password, "has the format nuget")]
    [InlineData(RepositoryManager.Artifactory, "default", "wrong", "refused the credentials")]
    [InlineData(RepositoryManager.Nexus, "default", "wrong", "refused the credentials")]
    [InlineData(RepositoryManager.Nexus, "files", RepositoryManagerHandler.Password, "is a Generic feed")]
    [InlineData(RepositoryManager.Nexus, "missing", RepositoryManagerHandler.Password, "There is no feed")]
    public async Task RefusesWhatDoesNotFit(RepositoryManager manager, string feed, string password, string message)
    {
        using var server = new RepositoryManagerHandler { PackageType = "NuGet" };
        var package = TestResources.GetResourceStream(TestResources.Package).ToArray();
        server.AddToArtifactory("TestData.1.2.3.nupkg", package);
        server.AddToNexus("nuget", "", "TestData", "1.2.3", "TestData/1.2.3", package);
        Start(server);
        await _app.CreateNpmFeedAsync("npm");
        await _app.CreateGenericFeedAsync("files");

        var e = await Assert.ThrowsAsync<RepositoryImportException>(() => ImportAsync(manager, feed, password));

        Assert.Contains(message, e.Message, StringComparison.Ordinal);
        Assert.Empty(server.Downloads);
    }

    public void Dispose()
    {
        _client?.Dispose();
        _app?.Dispose();
    }

    private void Start(RepositoryManagerHandler server)
    {
        _app = new PaGettoApplication(_output, server);
        _client = _app.CreateClient();
    }

    private async Task<IReadOnlyDictionary<ImportOutcome, int>> ImportAsync(RepositoryManager manager, string feed = FeedSlug, string password = RepositoryManagerHandler.Password)
    {
        _reports.Clear();
        var options = new RepositoryImportOptions
        {
            Manager = manager,
            Url = new Uri(manager == RepositoryManager.Artifactory ? RepositoryManagerHandler.ArtifactoryUrl : RepositoryManagerHandler.NexusUrl),
            Repository = RepositoryManagerHandler.Repository,
            Feed = feed,
            Username = RepositoryManagerHandler.Username,
            Password = password,
            Actor = "tester",
        };

        using var scope = _app.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<RepositoryImporter>().ImportAsync(options, _reports.Add, CancellationToken.None);
    }

    private async Task<DateTime> GetPublishedAsync(string name, string version)
    {
        using var scope = _app.Services.CreateScope();
        var stored = await scope.ServiceProvider.GetRequiredService<IContext>().ArtifactVersions
            .SingleAsync(v => v.Artifact.Name == name && v.Version == version);

        return stored.Published;
    }

    /// <summary>
    /// Serves the npm document of a package with the versions 1.0.0 (latest) and 2.0.0-beta.1 (next).
    /// </summary>
    private static void AddPackument(RepositoryManagerHandler server, string path, string deprecated)
    {
        var name = path[(path.IndexOf(RepositoryManagerHandler.Repository, StringComparison.Ordinal) + RepositoryManagerHandler.Repository.Length + 1)..];
        var versions = new JsonObject();
        foreach (var version in new[] { "1.0.0", "2.0.0-beta.1" })
        {
            var manifest = NpmTarballBuilder.CreateManifest(name, version);
            manifest["dist"] = new JsonObject { ["tarball"] = $"http://internal.invalid/{name}-{version}.tgz" };
            if (version == "1.0.0" && deprecated != null)
            {
                manifest["deprecated"] = deprecated;
            }

            versions[version] = manifest;
        }

        server.AddDocument(path, "application/json", new JsonObject
        {
            ["name"] = name,
            ["dist-tags"] = new JsonObject { ["latest"] = "1.0.0", ["next"] = "2.0.0-beta.1" },
            ["versions"] = versions,
            ["time"] = new JsonObject { ["1.0.0"] = "2017-01-02T03:04:05.000Z" },
        }.ToJsonString());
    }
}
