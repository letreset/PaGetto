using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PaGetto.Core.Entities;
using PaGetto.Core.Transfer;
using PaGetto.Core.Tests.Support;
using PaGetto.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace PaGetto.Tests;

/// <summary>
/// A bundle exported on one server and imported on another that can't reach it.
/// </summary>
public class BundleIntegrationTests : IDisposable
{
    private const string NpmFeed = "npm";
    private const string OciFeed = "images";
    private const string NpmPackage = "carried-pkg";
    private const string NuGetUrl = "v3/package/testdata/1.2.3/testdata.1.2.3.nupkg";
    private const string TarballUrl = $"feeds/{NpmFeed}/npm/{NpmPackage}/-/{NpmPackage}-1.0.0.tgz";
    private const string AdminUsername = "bundle-admin";
    private const string AdminPassword = "BundleAdminPass1!";

    private readonly ITestOutputHelper _output;
    private readonly PaGettoApplication _source;
    private readonly PaGettoApplication _target;
    private readonly HttpClient _sourceClient;
    private readonly HttpClient _targetClient;

    public BundleIntegrationTests(ITestOutputHelper output)
    {
        _output = output;
        _source = new PaGettoApplication(output);
        _target = new PaGettoApplication(output);
        _sourceClient = _source.CreateClient();
        _targetClient = _target.CreateClient();
    }

    [Fact]
    public async Task CarriesFeedsToAnotherServer()
    {
        await SeedSourceAsync();
        await _source.CreateOciFeedAsync(OciFeed);
        await _sourceClient.PushImageAsync($"{OciFeed}/app", "1.0", "carried layer");

        using var bundle = await ExportAsync(new BundleExportOptions());
        var result = await ImportAsync(bundle, new BundleImportOptions { CreateFeeds = true });

        Assert.Equal([NpmFeed, OciFeed], result.CreatedFeeds);
        Assert.Equal(3, result.Added);
        Assert.Empty(result.Failures);
        Assert.Equal(await _sourceClient.GetByteArrayAsync(NuGetUrl), await _targetClient.GetByteArrayAsync(NuGetUrl));
        Assert.Equal(await _sourceClient.GetByteArrayAsync(TarballUrl), await _targetClient.GetByteArrayAsync(TarballUrl));
        Assert.Equal("carried layer", await _targetClient.GetStringAsync($"/v2/{OciFeed}/app/blobs/{OciTestClient.Digest("carried layer")}"));
        using (var manifest = await _targetClient.GetAsync($"/v2/{OciFeed}/app/manifests/1.0"))
        {
            Assert.Equal(HttpStatusCode.OK, manifest.StatusCode);
        }

        var again = await ImportAsync(bundle, new BundleImportOptions());
        Assert.Equal((0, 0, 3), (again.Added, again.Updated, again.Unchanged));
    }

    [Fact]
    public async Task ExportsTheSelectedVersions()
    {
        await SeedSourceAsync();
        using (var other = await _sourceClient.PublishAsync(NpmFeed, "other-pkg", "1.0.0"))
        {
            other.EnsureSuccessStatusCode();
        }

        using var byPackage = await ExportAsync(new BundleExportOptions { Feeds = [NpmFeed], Packages = ["Carried-Pkg"] });
        Assert.Equal([$"{NpmFeed}/{NpmPackage}"], ReadPackages(byPackage));

        // The test clock stands at 2020-01-01.
        await SetChangedAsync(NpmPackage, new DateTime(2020, 3, 1, 0, 0, 0, DateTimeKind.Utc));
        using var byDate = await ExportAsync(new BundleExportOptions { ChangedSinceUtc = new DateTime(2020, 2, 1, 0, 0, 0, DateTimeKind.Utc) });
        Assert.Equal([$"{NpmFeed}/{NpmPackage}"], ReadPackages(byDate));
    }

    [Fact]
    public async Task KeepsAVersionWithOtherContentUnlessToldToReplaceIt()
    {
        await SeedSourceAsync();
        await _target.CreateNpmFeedAsync(NpmFeed);
        var own = NpmTarballBuilder.Create(NpmPackage, "1.0.0", readme: "# Own");
        using (var publish = await _targetClient.PutJsonAsync(NpmTestClient.PackageUrl(NpmFeed, NpmPackage), NpmTestClient.CreatePublishBody(NpmPackage, "1.0.0", own)))
        {
            publish.EnsureSuccessStatusCode();
        }

        using var bundle = await ExportAsync(new BundleExportOptions { Feeds = [NpmFeed] });

        var kept = await ImportAsync(bundle, new BundleImportOptions());
        Assert.Equal([$"{NpmFeed}: {NpmPackage} 1.0.0"], kept.Conflicts);
        Assert.Equal(own, await _targetClient.GetByteArrayAsync(TarballUrl));

        var replaced = await ImportAsync(bundle, new BundleImportOptions { Overwrite = true });
        Assert.Equal(1, replaced.Updated);
        Assert.Equal(await _sourceClient.GetByteArrayAsync(TarballUrl), await _targetClient.GetByteArrayAsync(TarballUrl));
    }

    [Fact]
    public async Task RefusesDamagedContent()
    {
        await SeedSourceAsync();
        using var bundle = await ExportAsync(new BundleExportOptions { Feeds = [NpmFeed] });
        using (var archive = new ZipArchive(bundle, ZipArchiveMode.Update, leaveOpen: true))
        {
            var path = archive.Entries.Single(e => e.FullName.EndsWith("/archive", StringComparison.Ordinal)).FullName;
            archive.GetEntry(path).Delete();
            using var content = archive.CreateEntry(path).Open();
            content.Write("damaged"u8);
        }

        var result = await ImportAsync(bundle, new BundleImportOptions { CreateFeeds = true });

        Assert.Contains("doesn't match its checksum", Assert.Single(result.Failures), StringComparison.Ordinal);
        using var response = await _targetClient.GetAsync(TarballUrl);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task RefusesFeedsThatDoNotFit()
    {
        await SeedSourceAsync();
        using var bundle = await ExportAsync(new BundleExportOptions { Feeds = [NpmFeed] });

        var missing = await Assert.ThrowsAsync<InvalidDataException>(() => ImportAsync(bundle, new BundleImportOptions()));
        Assert.Contains("no feed 'npm'", missing.Message, StringComparison.Ordinal);

        await _target.CreateGenericFeedAsync(NpmFeed);
        await Assert.ThrowsAsync<InvalidDataException>(() => ImportAsync(bundle, new BundleImportOptions()));

        using var noBundle = new MemoryStream([1, 2, 3]);
        await Assert.ThrowsAsync<InvalidDataException>(() => ImportAsync(noBundle, new BundleImportOptions()));
    }

    [Fact]
    public async Task AdministratorsExportAndImportOnTheAdminPage()
    {
        using var app = new PaGettoApplication(_output, null, dict => dict["Authentication:Mode"] = "Local");
        await WebUiSession.SeedLocalUserAsync(app, AdminUsername, AdminPassword, isAdmin: true);
        await WebUiSession.SeedLocalUserAsync(app, "reader", AdminPassword);
        await app.AddPackageAsync(TestResources.GetResourceStream(TestResources.Package));

        using (var reader = await WebUiSession.SignInAsync(app, "reader", AdminPassword))
        {
            using var refused = await reader.Client.GetAsync("/Admin/Transfer");
            Assert.Equal(HttpStatusCode.Redirect, refused.StatusCode);
        }

        using var admin = await WebUiSession.SignInAsync(app, AdminUsername, AdminPassword);
        byte[] bundle;
        using (var export = await admin.PostFormAsync("/Admin/Transfer", "Export", new Dictionary<string, string> { ["ExportFeeds"] = "default" }))
        {
            Assert.Equal("application/zip", export.Content.Headers.ContentType?.MediaType);
            bundle = await export.Content.ReadAsByteArrayAsync();
        }

        using var import = await admin.PostFileAsync("/Admin/Transfer", "Import", new MemoryStream(bundle), "bundle.zip", fieldName: "Bundle");
        Assert.Contains("1 were there already", await import.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    public void Dispose()
    {
        _sourceClient.Dispose();
        _targetClient.Dispose();
        _source.Dispose();
        _target.Dispose();
    }

    private async Task SeedSourceAsync()
    {
        await _source.AddPackageAsync(TestResources.GetResourceStream(TestResources.Package));
        await _source.CreateNpmFeedAsync(NpmFeed);
        using var publish = await _sourceClient.PublishAsync(NpmFeed, NpmPackage, "1.0.0");
        publish.EnsureSuccessStatusCode();
    }

    private async Task<MemoryStream> ExportAsync(BundleExportOptions options)
    {
        using var scope = _source.Services.CreateScope();
        var bundle = new MemoryStream();
        var manifest = await scope.ServiceProvider.GetRequiredService<BundleService>().ExportAsync(options, bundle, CancellationToken.None);
        Assert.Empty(manifest.Skipped);
        return bundle;
    }

    private async Task<BundleImportResult> ImportAsync(Stream bundle, BundleImportOptions options)
    {
        bundle.Position = 0;
        using var scope = _target.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<BundleService>().ImportAsync(bundle, options, CancellationToken.None);
    }

    private static List<string> ReadPackages(Stream bundle)
    {
        bundle.Position = 0;
        using var archive = new ZipArchive(bundle, ZipArchiveMode.Read, leaveOpen: true);
        using var stream = archive.GetEntry("manifest.json").Open();
        var manifest = System.Text.Json.Nodes.JsonNode.Parse(stream);
        return manifest["feeds"].AsArray()
            .SelectMany(f => f["packages"].AsArray().Select(p => $"{f["slug"]}/{p["name"]}"))
            .ToList();
    }

    private async Task SetChangedAsync(string name, DateTime changedAtUtc)
    {
        using var scope = _source.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IContext>().ArtifactVersions
            .Where(v => v.Artifact.Name == name)
            .ExecuteUpdateAsync(s => s.SetProperty(v => v.ChangedAtUtc, changedAtUtc));
    }
}
