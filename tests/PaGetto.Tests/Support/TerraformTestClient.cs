using System;
using System.Collections.Concurrent;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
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
/// What tests of Terraform feeds share: creating a feed, and publishing a module and a provider
/// version the way the Connect page's upload commands do.
/// </summary>
internal static class TerraformTestClient
{
    /// <summary>
    /// An OpenPGP public key made for these tests only, whose key id is <see cref="KeyId"/>.
    /// </summary>
    public const string KeyId = "499187C9EE3F7558";

    public const string SigningKey = """
-----BEGIN PGP PUBLIC KEY BLOCK-----

mQENBGsaqaUBCACsSL6D8ZrFmVxU5ICRu4edsxt6ocgqJBD4GoIsMuUyU4qk70+u
aZXOp+h8HiLc+cgi4lO9P5TT4iNMlXH2UOxgGegLZirTqXEeGK3/qk89QFV0rcSK
Y8YTUabxC92y3/AgyX1TRbyPfOKngpL+YsCv0wDzLa9fKN1s6aagLZk9LutyFw3t
+7cua3qjldTOs6C/A1g2n9naU1DQ/D7D6UZy8qmUpTWXMFhab4OJ21qwCPKrNWnU
kQiWmtI5cuyNTwOltHIsLTYTt84dRAKj486sluIPsAcIAeIlNT9UgJ2EBLyAeDW9
LG4lFnIBDOfiC0ylIDob+AQ3bTkpuKP+XCmFABEBAAG0I1BhR2V0dG8gVGVzdCA8
dGVzdEBleGFtcGxlLmludmFsaWQ+iQFOBBMBCgA4FiEEIn99pQWbh1aFKSETSZGH
ye4/dVgFAmsaqaUCGwMFCwkIBwIGFQoJCAsCBBYCAwECHgECF4AACgkQSZGHye4/
dVgkzQf8DLLlMpjZCpfoxObQdd+hU3nf97wYms0Eni0NR3HBfzAUhWBx7ZNvPxQt
5K0swRYI9TEdrgidjQCWtuithTyjZVXkU3FF4hhLmShCUreAbw4iho92XnXz6BFS
ReLVDkYkW0fVjO7uafKhwy+VzMKJIJCPoCA5op+PIH++PVxLLmr7XD0IPyivqTmI
LJiL8YP2ghqiUz39r7mWOYcMA95ymH7+0GUBrt5zs1tb1jdCpufh22O7UfsQ3vAc
U7Pudk9NcxD6zWHTZTCpYFlBBR4VudcQthjD/RPIfH2MP0ZuSK3w7ZoED71ab0RC
iGDgPoPf9b+MAOQvBBUU/utpADtJTA==
=4yHH
-----END PGP PUBLIC KEY BLOCK-----
""";

    public static readonly string[] Platforms = ["linux_amd64", "darwin_arm64"];

    public static async Task<Feed> CreateTerraformFeedAsync(
        this WebApplicationFactory<Startup> factory,
        string slug,
        string mirrorSource = null,
        Action<Feed> configure = null)
    {
        using var scope = factory.Services.CreateScope();
        var feedService = scope.ServiceProvider.GetRequiredService<IFeedService>();

        var feed = new Feed { Slug = slug, Name = slug, Type = FeedType.Terraform };
        if (mirrorSource != null)
        {
            feed.Mirrors.Add(new FeedMirror { Enabled = true, PackageSource = mirrorSource });
        }

        configure?.Invoke(feed);

        return await feedService.CreateFeedAsync(feed, CancellationToken.None);
    }

    private static readonly ConcurrentDictionary<string, byte[]> ModuleArchives = new();

    /// <summary>
    /// A module archive: a .tar.gz with main.tf and a readme at its top level. The same readme
    /// gives the same bytes, since a tar entry has the time it was written.
    /// </summary>
    public static byte[] ModuleArchive(string readme = "# Network")
    {
        return ModuleArchives.GetOrAdd(readme, BuildModuleArchive);
    }

    private static byte[] BuildModuleArchive(string readme)
    {
        using var stream = new MemoryStream();
        using (var gzip = new GZipStream(stream, CompressionLevel.Fastest, leaveOpen: true))
        using (var tar = new TarWriter(gzip, TarEntryFormat.Pax, leaveOpen: true))
        {
            foreach (var (path, content) in new[] { ("./main.tf", "variable \"cidr\" {}\n"), ("./README.md", readme) })
            {
                tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, path) { DataStream = new MemoryStream(Encoding.UTF8.GetBytes(content)) });
            }
        }

        return stream.ToArray();
    }

    private static readonly ConcurrentDictionary<string, byte[]> ProviderPackages = new();

    /// <summary>
    /// The package of a provider for a platform: a zip with a fake binary. The same arguments give
    /// the same bytes, since a zip entry has the time it was written.
    /// </summary>
    public static byte[] ProviderPackage(string type, string version, string platform)
    {
        return ProviderPackages.GetOrAdd($"{type}_{version}_{platform}", _ => BuildProviderPackage(type, version, platform));
    }

    private static byte[] BuildProviderPackage(string type, string version, string platform)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var writer = new StreamWriter(zip.CreateEntry($"terraform-provider-{type}_v{version}").Open());
            writer.Write($"binary for {platform}");
        }

        return stream.ToArray();
    }

    public static string ModuleUrl(string feedSlug, string address, string rest)
    {
        return $"feeds/{feedSlug}/terraform/modules/v1/{address}/{rest}";
    }

    public static string ProviderUrl(string feedSlug, string address, string rest)
    {
        return $"feeds/{feedSlug}/terraform/providers/v1/{address}/{rest}";
    }

    public static async Task PublishModuleAsync(this HttpClient client, string feedSlug, string address, string version, byte[] archive = null)
    {
        using var response = await client.PutAsync(ModuleUrl(feedSlug, address, version), new ByteArrayContent(archive ?? ModuleArchive()));
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"PUT module: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
    }

    /// <summary>
    /// The multipart body of a provider version: a package per platform, the checksums file, its
    /// signature and the signing key.
    /// </summary>
    public static MultipartFormDataContent ProviderUpload(string type, string version, Func<string, string, string> changeSums = null)
    {
        var form = new MultipartFormDataContent();
        var sums = new StringBuilder();
        foreach (var platform in Platforms)
        {
            var fileName = $"terraform-provider-{type}_{version}_{platform}.zip";
            var package = ProviderPackage(type, version, platform);
            sums.Append(Convert.ToHexStringLower(SHA256.HashData(package))).Append("  ").Append(fileName).Append('\n');
            form.Add(new ByteArrayContent(package), "file", fileName);
        }

        var sumsText = changeSums == null ? sums.ToString() : changeSums(sums.ToString(), type);
        form.Add(new ByteArrayContent(Encoding.UTF8.GetBytes(sumsText)), "file", $"terraform-provider-{type}_{version}_SHA256SUMS");
        form.Add(new ByteArrayContent([1, 2, 3]), "file", $"terraform-provider-{type}_{version}_SHA256SUMS.sig");
        form.Add(new ByteArrayContent(Encoding.UTF8.GetBytes("""{"version": 1, "metadata": {"protocol_versions": ["6.0"]}}""")), "file", $"terraform-provider-{type}_{version}_manifest.json");
        form.Add(new StringContent(SigningKey), "signing-key");
        return form;
    }

    public static async Task PublishProviderAsync(this HttpClient client, string feedSlug, string @namespace, string type, string version)
    {
        using var form = ProviderUpload(type, version);
        using var response = await client.PostAsync(ProviderUrl(feedSlug, $"{@namespace}/{type}", version), form);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"POST provider: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
    }

    /// <summary>
    /// The path and query of an absolute URL the server answered, for the test client.
    /// </summary>
    public static string Local(string url)
    {
        return new Uri(url).PathAndQuery.TrimStart('/');
    }
}
