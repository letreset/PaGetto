using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using PaGetto.Core.Cran;
using PaGetto.Core.Entities;
using PaGetto.Core.Feeds;
using PaGetto.Core.Tests.Support;
using PaGetto.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace PaGetto.Tests;

/// <summary>
/// Group feeds, in Legacy mode without credentials (open access): every feed type serves the
/// versions of its members through the group's URL, and a push to a group goes to its push target.
/// </summary>
public class GroupFeedIntegrationTests : IDisposable
{
    private const string Group = "group";
    private const string First = "first";
    private const string Second = "second";

    private readonly PaGettoApplication _app;
    private readonly HttpClient _client;

    public GroupFeedIntegrationTests(ITestOutputHelper output)
    {
        _app = new PaGettoApplication(output);
        _client = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
    }

    [Fact]
    public async Task NuGetVersionsOfEveryMemberAreServed()
    {
        await CreateGroupAsync(FeedType.NuGet);
        await _app.AddPackageToFeedAsync(CreateNuGetPackage("Contoso.Lib", "1.0.0", "first"), First);
        await _app.AddPackageToFeedAsync(CreateNuGetPackage("Contoso.Lib", "2.0.0", "second"), Second);

        Assert.Equal(["1.0.0", "2.0.0"], await GetNuGetVersionsAsync(Group));

        using (var download = await _client.GetAsync($"feeds/{Group}/v3/package/contoso.lib/2.0.0/contoso.lib.2.0.0.nupkg"))
        {
            Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        }

        using (var registration = await _client.GetAsync($"feeds/{Group}/v3/registration/contoso.lib/index.json"))
        {
            Assert.Equal(HttpStatusCode.OK, registration.StatusCode);
            Assert.Contains($"http://localhost/feeds/{Group}/", await registration.Content.ReadAsStringAsync());
        }

        using var search = JsonDocument.Parse(await _client.GetStringAsync($"feeds/{Group}/v3/search?q=contoso&prerelease=true"));
        var result = Assert.Single(search.RootElement.GetProperty("data").EnumerateArray());
        Assert.Equal("2.0.0", result.GetProperty("version").GetString());
        Assert.Equal(2, result.GetProperty("versions").GetArrayLength());
    }

    [Fact]
    public async Task NuGetVersionInSeveralMembersComesFromTheFirst()
    {
        var group = await CreateGroupAsync(FeedType.NuGet);
        await _app.AddPackageToFeedAsync(CreateNuGetPackage("Contoso.Lib", "1.0.0", "from first"), First);
        await _app.AddPackageToFeedAsync(CreateNuGetPackage("Contoso.Lib", "1.0.0", "from second"), Second);

        Assert.Equal(["1.0.0"], await GetNuGetVersionsAsync(Group));
        Assert.Contains("from first", await GetNuspecAsync());

        await SetMembersAsync(group, [Second, First]);

        Assert.Contains("from second", await GetNuspecAsync());
    }

    [Fact]
    public async Task NuGetPushToGroupWithoutPushTargetIsRefused()
    {
        await CreateGroupAsync(FeedType.NuGet);

        using var push = await PushNuGetAsync(Group, CreateNuGetPackage("Contoso.Lib", "1.0.0", "pushed"));

        Assert.False(push.IsSuccessStatusCode);
        Assert.Empty(await GetNuGetVersionsAsync(First));
        Assert.Empty(await GetNuGetVersionsAsync(Second));
    }

    [Fact]
    public async Task NuGetPushToGroupGoesToThePushTarget()
    {
        await CreateGroupAsync(FeedType.NuGet, pushTarget: Second);

        using var push = await PushNuGetAsync(Group, CreateNuGetPackage("Contoso.Lib", "1.0.0", "pushed"));

        Assert.Equal(HttpStatusCode.Created, push.StatusCode);
        Assert.Empty(await GetNuGetVersionsAsync(First));
        Assert.Equal(["1.0.0"], await GetNuGetVersionsAsync(Second));
        Assert.Equal(["1.0.0"], await GetNuGetVersionsAsync(Group));
    }

    [Fact]
    public async Task NpmVersionsOfEveryMemberAreServed()
    {
        await CreateGroupAsync(FeedType.Npm);
        var tarball = NpmTarballBuilder.Create("my-package", "2.0.0");
        using (await _client.PublishAsync(First, "my-package", "1.0.0"))
        using (await _client.PutJsonAsync(NpmTestClient.PackageUrl(Second, "my-package"), NpmTestClient.CreatePublishBody("my-package", "2.0.0", tarball)))
        {
        }

        var packument = await _client.GetJsonObjectAsync(NpmTestClient.PackageUrl(Group, "my-package"));

        Assert.Equal(["1.0.0", "2.0.0"], packument["versions"]!.AsObject().Select(v => v.Key));

        // Of a tag that several members have, the first member's.
        Assert.Equal("1.0.0", packument["dist-tags"]?["latest"]?.GetValue<string>());

        var url = packument["versions"]!["2.0.0"]!["dist"]!["tarball"]!.GetValue<string>();
        Assert.StartsWith($"http://localhost/feeds/{Group}/", url);
        Assert.Equal(tarball, await _client.GetByteArrayAsync(url));
    }

    [Fact]
    public async Task NpmPushToGroupGoesToThePushTarget()
    {
        await CreateGroupAsync(FeedType.Npm, pushTarget: First);

        using var publish = await _client.PublishAsync(Group, "my-package", "1.0.0");

        Assert.Equal(HttpStatusCode.Created, publish.StatusCode);
        using var second = await _client.GetAsync(NpmTestClient.PackageUrl(Second, "my-package"));
        Assert.Equal(HttpStatusCode.NotFound, second.StatusCode);
        var first = await _client.GetJsonObjectAsync(NpmTestClient.PackageUrl(First, "my-package"));
        Assert.Equal(["1.0.0"], first["versions"]!.AsObject().Select(v => v.Key));
    }

    [Fact]
    public async Task PubVersionsOfEveryMemberAreServed()
    {
        await CreateGroupAsync(FeedType.Pub);
        var archive = PubArchiveBuilder.Create("my_package", "2.0.0").ToArray();
        using (await _client.PublishAsync(First, PubArchiveBuilder.Create("my_package", "1.0.0")))
        using (await _client.PublishAsync(Second, new MemoryStream(archive)))
        {
        }

        using var response = await _client.GetAsync($"feeds/{Group}/api/packages/my_package");
        var package = await response.ReadJsonAsync();
        var versions = package.GetProperty("versions").EnumerateArray().ToList();

        Assert.Equal(["1.0.0", "2.0.0"], versions.Select(v => v.GetProperty("version").GetString()));
        Assert.Equal(archive, await _client.GetByteArrayAsync(versions[1].GetProperty("archive_url").GetString()));
    }

    [Fact]
    public async Task MavenVersionsOfEveryMemberAreServed()
    {
        await CreateGroupAsync(FeedType.Maven);
        await _client.DeployAsync(First, "com.example", "my-lib", "1.0");
        var jar = await _client.DeployAsync(Second, "com.example", "my-lib", "2.0");

        var metadata = await _client.GetStringAsync(MavenTestClient.Url(Group, "com/example/my-lib/maven-metadata.xml"));

        Assert.Contains("<version>1.0</version>", metadata);
        Assert.Contains("<version>2.0</version>", metadata);
        Assert.Equal(jar, await _client.GetByteArrayAsync(MavenTestClient.FileUrl(Group, "com.example", "my-lib", "2.0", "my-lib-2.0.jar")));
    }

    [Fact]
    public async Task MavenDeployToGroupGoesToThePushTarget()
    {
        await CreateGroupAsync(FeedType.Maven, pushTarget: Second);

        var jar = await _client.DeployAsync(Group, "com.example", "my-lib", "1.0");

        Assert.Equal(jar, await _client.GetByteArrayAsync(MavenTestClient.FileUrl(Second, "com.example", "my-lib", "1.0", "my-lib-1.0.jar")));
        using var first = await _client.GetAsync(MavenTestClient.FileUrl(First, "com.example", "my-lib", "1.0", "my-lib-1.0.jar"));
        Assert.Equal(HttpStatusCode.NotFound, first.StatusCode);
    }

    [Fact]
    public async Task PyPIVersionsOfEveryMemberAreServed()
    {
        await CreateGroupAsync(FeedType.PyPI);
        await _client.PublishPythonAsync(First, "my-package", "1.0");
        var wheel = await _client.PublishPythonAsync(Second, "my-package", "2.0");

        using var page = await _client.GetSimpleJsonAsync(PyPITestClient.ProjectUrl(Group, "my-package"));

        Assert.Equal(["1.0", "2.0"], page.RootElement.GetProperty("versions").EnumerateArray().Select(v => v.GetString()));
        var file = page.RootElement.GetProperty("files").EnumerateArray()
            .Single(f => f.GetProperty("filename").GetString() == PyPITestClient.WheelFileName("my-package", "2.0"));
        Assert.Equal(wheel, await _client.GetByteArrayAsync(file.GetProperty("url").GetString()));
    }

    [Fact]
    public async Task CargoVersionsOfEveryMemberAreServed()
    {
        await CreateGroupAsync(FeedType.Cargo);
        using (await _client.PublishCrateAsync(First, "my_crate", "1.0.0"))
        using (await _client.PublishCrateAsync(Second, "my_crate", "2.0.0"))
        {
        }

        var lines = await _client.GetIndexLinesAsync(Group, "my_crate");

        Assert.Equal(["1.0.0", "2.0.0"], lines.Select(l => l.GetProperty("vers").GetString()));
        using var download = await _client.GetAsync(CargoTestClient.DownloadUrl(Group, "my_crate", "2.0.0"));
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
    }

    [Fact]
    public async Task GoVersionsOfEveryMemberAreServed()
    {
        const string module = "example.com/team/tool";
        await CreateGroupAsync(FeedType.Go);
        var zip = GoModuleZipBuilder.Create(module, "v1.1.0");
        using (await _client.UploadModuleAsync(First, module, "v1.0.0"))
        using (await _client.UploadModuleAsync(Second, module, "v1.1.0", zip))
        {
        }

        Assert.Equal("v1.0.0\nv1.1.0\n", await _client.GetStringAsync(GoTestClient.ProxyUrl(Group, module, "@v/list")));
        Assert.Equal(zip, await _client.GetByteArrayAsync(GoTestClient.VersionUrl(Group, module, "v1.1.0", ".zip")));
    }

    [Fact]
    public async Task RubyGemsVersionsOfEveryMemberAreServed()
    {
        await CreateGroupAsync(FeedType.RubyGems);
        var gem = RubyGemBuilder.Create("my_gem", "2.0.0");
        using (await _client.PushGemAsync(First, "my_gem", "1.0.0"))
        using (await _client.PushGemAsync(Second, gem))
        {
        }

        var info = await _client.GetStringAsync(RubyGemsTestClient.SourceUrl(Group) + "info/my_gem");

        Assert.Contains("\n1.0.0 ", info);
        Assert.Contains("\n2.0.0 ", info);
        Assert.Equal("---\nmy_gem\n", await _client.GetStringAsync(RubyGemsTestClient.SourceUrl(Group) + "names"));
        Assert.Equal(gem, await _client.GetByteArrayAsync(RubyGemsTestClient.SourceUrl(Group) + "gems/my_gem-2.0.0.gem"));
    }

    [Fact]
    public async Task HexVersionsOfEveryMemberAreServed()
    {
        await CreateGroupAsync(FeedType.Hex);
        using (await _client.PublishHexAsync(First, "my_lib", "1.0.0"))
        using (await _client.PublishHexAsync(Second, "my_lib", "2.0.0"))
        {
        }

        var releases = await _client.GetReleasesAsync(Group, "my_lib");

        Assert.Equal(["1.0.0", "2.0.0"], releases.Select(r => r.Version));
        using var download = await _client.GetAsync(HexTestClient.TarballUrl(Group, "my_lib", "2.0.0"));
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
    }

    [Fact]
    public async Task ComposerVersionsOfEveryMemberAreServed()
    {
        await CreateGroupAsync(FeedType.Composer);
        using (await _client.UploadPackageAsync(First, "acme/hello", "1.0.0"))
        using (await _client.UploadPackageAsync(Second, "acme/hello", "2.0.0"))
        {
        }

        var versions = await _client.GetVersionsAsync(Group, "acme/hello");

        Assert.Equal(2, versions.Count);
        var url = versions.FindVersion("2.0.0")["dist"]!["url"]!.GetValue<string>();
        Assert.StartsWith($"http://localhost/feeds/{Group}/", url);
        using var download = await _client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
    }

    [Fact]
    public async Task CocoaPodsVersionsOfEveryMemberAreServed()
    {
        await CreateGroupAsync(FeedType.CocoaPods);
        using (await _client.PublishAsync(First, CocoaPodsTestClient.Podspec("MyLib", "1.0.0")))
        using (await _client.PublishAsync(Second, CocoaPodsTestClient.Podspec("MyLib", "2.0.0")))
        {
        }

        Assert.Equal(["1.0.0", "2.0.0"], (await _client.GetPodVersionsAsync(Group, "MyLib")).Order());
        Assert.Equal("2.0.0", (await _client.GetPodspecAsync(Group, "MyLib", "2.0.0"))["version"]?.GetValue<string>());
    }

    [Fact]
    public async Task SwiftVersionsOfEveryMemberAreServed()
    {
        const string package = "mona.LinkedList";
        await CreateGroupAsync(FeedType.Swift);
        using (await _client.PublishAsync(First, package, "1.0.0", SwiftTestClient.SourceArchive(), SwiftTestClient.Metadata()))
        using (await _client.PublishAsync(Second, package, "2.0.0", SwiftTestClient.SourceArchive(), SwiftTestClient.Metadata()))
        {
        }

        Assert.Equal(["1.0.0", "2.0.0"], (await _client.GetReleaseVersionsAsync(Group, package)).Order());
        Assert.Equal("2.0.0", (await _client.GetReleaseAsync(Group, package, "2.0.0"))["version"]?.GetValue<string>());
    }

    [Fact]
    public async Task CranVersionsOfEveryMemberAreServed()
    {
        await CreateGroupAsync(FeedType.Cran);
        var package = CranPackageBuilder.Create("hello", "2.0.0");
        using (await _client.UploadCranPackageAsync(First, "hello", "1.0.0"))
        using (await _client.UploadCranPackageAsync(Second, "hello", "2.0.0", package))
        {
        }

        var entry = (await _client.GetCranIndexAsync(Group))["hello"];

        Assert.Equal("2.0.0", CranDcf.GetValue(entry, "Version"));
        Assert.Equal(package, await _client.GetByteArrayAsync($"feeds/{Group}/cran/src/contrib/hello_2.0.0.tar.gz"));
    }

    [Fact]
    public async Task IvyVersionsOfEveryMemberAreServed()
    {
        await CreateGroupAsync(FeedType.Ivy);
        var first = await _client.PublishPluginAsync(First, "sbt-tool", "1.0.0");
        var second = await _client.PublishPluginAsync(Second, "sbt-tool", "2.0.0");

        Assert.Equal(first, await _client.GetByteArrayAsync(IvyTestClient.PluginFileUrl(Group, "sbt-tool", "1.0.0", "jars/sbt-tool.jar")));
        Assert.Equal(second, await _client.GetByteArrayAsync(IvyTestClient.PluginFileUrl(Group, "sbt-tool", "2.0.0", "jars/sbt-tool.jar")));
    }

    [Fact]
    public async Task VsixVersionsOfEveryMemberAreServed()
    {
        const string id = "Contoso.HelloTools";
        await CreateGroupAsync(FeedType.Vsix);
        using (await _client.UploadVsixAsync(First, id, "1.0.0"))
        using (await _client.UploadVsixAsync(Second, id, "2.0.0"))
        {
        }

        Assert.Equal("2.0.0", (await _client.GetVsixGalleryAsync(Group))[id].Manifest.Version);
    }

    [Fact]
    public async Task VsCodeVersionsOfEveryMemberAreServed()
    {
        await CreateGroupAsync(FeedType.VsCode);
        using (await _client.UploadVsCodeAsync(First, VsCodePackageBuilder.Create("Contoso", "hello-world", "1.0.0")))
        using (await _client.UploadVsCodeAsync(Second, VsCodePackageBuilder.Create("Contoso", "hello-world", "2.0.0")))
        {
        }

        var extension = await _client.FindVsCodeExtensionAsync(Group, "contoso.hello-world");

        Assert.NotNull(extension);
        Assert.Equal(["1.0.0", "2.0.0"], extension.Versions.Select(v => v.Version).Order());
    }

    /// <summary>
    /// Creates the feeds <see cref="First"/> and <see cref="Second"/> of a type, and the group
    /// <see cref="Group"/> that serves them in that order.
    /// </summary>
    private async Task<Feed> CreateGroupAsync(FeedType type, string pushTarget = null)
    {
        using var scope = _app.Services.CreateScope();
        var feeds = scope.ServiceProvider.GetRequiredService<IFeedService>();

        var first = await feeds.CreateFeedAsync(new Feed { Slug = First, Name = First, Type = type }, CancellationToken.None);
        var second = await feeds.CreateFeedAsync(new Feed { Slug = Second, Name = Second, Type = type }, CancellationToken.None);
        var group = await feeds.CreateFeedAsync(new Feed { Slug = Group, Name = Group, Type = type, IsGroup = true }, CancellationToken.None);

        var target = pushTarget switch
        {
            First => first.Id,
            Second => second.Id,
            _ => (Guid?)null,
        };
        await feeds.SetGroupMembersAsync(group, [first.Id, second.Id], target, CancellationToken.None);
        return group;
    }

    private async Task SetMembersAsync(Feed group, IReadOnlyList<string> slugs)
    {
        using var scope = _app.Services.CreateScope();
        var feeds = scope.ServiceProvider.GetRequiredService<IFeedService>();

        var ids = new List<Guid>();
        foreach (var slug in slugs)
        {
            ids.Add((await feeds.GetFeedBySlugAsync(slug, CancellationToken.None)).Id);
        }

        var stored = await feeds.GetFeedBySlugAsync(group.Slug, CancellationToken.None);
        await feeds.SetGroupMembersAsync(stored, ids, stored.PushTargetFeedId, CancellationToken.None);
    }

    private async Task<List<string>> GetNuGetVersionsAsync(string feed)
    {
        using var response = await _client.GetAsync($"feeds/{feed}/v3/package/contoso.lib/index.json");
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return [];
        }

        using var index = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return index.RootElement.GetProperty("versions").EnumerateArray().Select(v => v.GetString()).ToList();
    }

    private async Task<string> GetNuspecAsync()
    {
        return await _client.GetStringAsync($"feeds/{Group}/v3/package/contoso.lib/1.0.0/contoso.lib.nuspec");
    }

    private async Task<HttpResponseMessage> PushNuGetAsync(string feed, Stream package)
    {
        using var content = new MultipartFormDataContent
        {
            { new StreamContent(package), "package", "package.nupkg" },
        };

        return await _client.PutAsync($"feeds/{feed}/api/v2/package", content);
    }

    private static MemoryStream CreateNuGetPackage(string id, string version, string description)
    {
        var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = archive.CreateEntry($"{id}.nuspec");
            using var writer = new StreamWriter(entry.Open());
            writer.Write(
                "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
                "<package xmlns=\"http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd\">" +
                $"<metadata><id>{id}</id><version>{version}</version><authors>test</authors><description>{description}</description></metadata>" +
                "</package>");
        }

        stream.Position = 0;
        return stream;
    }

    public void Dispose()
    {
        _client.Dispose();
        _app.Dispose();
    }
}
