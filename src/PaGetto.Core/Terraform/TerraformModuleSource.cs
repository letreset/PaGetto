using System;
using System.Linq;

namespace PaGetto.Core.Terraform;

/// <summary>
/// Where a mirror's module version is downloaded from: the <c>X-Terraform-Get</c> location of its
/// download endpoint, a go-getter address. A feed can store a version from an archive over HTTP, or
/// from a GitHub repository (what the public registries answer), whose archive is fetched from
/// GitHub and repacked without its top folder. Other addresses (other Git hosts, S3, ...) are
/// passed on to the client as they are.
/// </summary>
public sealed class TerraformModuleSource
{
    private TerraformModuleSource()
    {
    }

    /// <summary>
    /// The URL of the archive to download.
    /// </summary>
    public Uri ArchiveUrl { get; private init; }

    /// <summary>
    /// The archive's extension, <see cref="TerraformModuleArchiveReader.TarGzExtension"/> or
    /// <see cref="TerraformModuleArchiveReader.ZipExtension"/>.
    /// </summary>
    public string Extension { get; private init; }

    /// <summary>
    /// Whether the archive is a GitHub repository archive, whose files are in a top folder that is
    /// not part of the module.
    /// </summary>
    public bool IsGitHubArchive { get; private init; }

    /// <summary>
    /// The folder of the module in the repository (go-getter's <c>//subdir</c>), or null for its root.
    /// </summary>
    public string Subdirectory { get; private init; }

    /// <summary>
    /// Reads a location a mirror gave.
    /// </summary>
    /// <param name="location">The location.</param>
    /// <param name="baseUrl">The URL of the download endpoint, which a relative location is resolved against.</param>
    /// <returns>The source, or null if the location is not one a feed can download.</returns>
    public static TerraformModuleSource TryParse(string location, Uri baseUrl)
    {
        if (string.IsNullOrWhiteSpace(location))
        {
            return null;
        }

        if (location.StartsWith("git::", StringComparison.OrdinalIgnoreCase))
        {
            return TryParseGitHub(location["git::".Length..]);
        }

        if (location.StartsWith("github.com/", StringComparison.OrdinalIgnoreCase))
        {
            return TryParseGitHub("https://" + location);
        }

        // Another forced getter (s3::, gcs::, hg::, ...) or a shorthand of another host.
        var forced = location.IndexOf("::", StringComparison.Ordinal);
        var slash = location.IndexOf('/', StringComparison.Ordinal);
        if (forced >= 0 && (slash < 0 || forced < slash))
        {
            return null;
        }

        if (!Uri.TryCreate(baseUrl, location, out var url) || url.Scheme is not ("http" or "https"))
        {
            return null;
        }

        // go-getter takes the archive type from the archive query parameter or the path's extension.
        var query = url.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries);
        var archive = query.FirstOrDefault(p => p.StartsWith("archive=", StringComparison.OrdinalIgnoreCase))?["archive=".Length..];
        var extension = (archive ?? url.AbsolutePath).ToLowerInvariant() switch
        {
            var a when a.EndsWith("tar.gz", StringComparison.Ordinal) || a.EndsWith("tgz", StringComparison.Ordinal) => TerraformModuleArchiveReader.TarGzExtension,
            var a when a.EndsWith("zip", StringComparison.Ordinal) => TerraformModuleArchiveReader.ZipExtension,
            _ => null,
        };

        if (extension == null)
        {
            return null;
        }

        if (archive != null)
        {
            var rest = query.Where(p => !p.StartsWith("archive=", StringComparison.OrdinalIgnoreCase));
            url = new UriBuilder(url) { Query = string.Join('&', rest) }.Uri;
        }

        return new TerraformModuleSource { ArchiveUrl = url, Extension = extension };
    }

    /// <summary>
    /// <c>https://github.com/{owner}/{repo}[.git][//subdir][?ref=...]</c>, downloaded as the
    /// archive GitHub makes of the ref.
    /// </summary>
    private static TerraformModuleSource TryParseGitHub(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var url)
            || url.Scheme != "https"
            || !string.Equals(url.Host, "github.com", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var path = url.AbsolutePath;
        string subdirectory = null;
        var split = path.IndexOf("//", 1, StringComparison.Ordinal);
        if (split >= 0)
        {
            subdirectory = path[(split + 2)..].Trim('/');
            path = path[..split];
        }

        var segments = path.Trim('/').Split('/');
        var reference = url.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(p => p.StartsWith("ref=", StringComparison.Ordinal))?["ref=".Length..];

        if (segments.Length != 2 || string.IsNullOrEmpty(reference) || (subdirectory != null && subdirectory.Split('/').Contains("..")))
        {
            return null;
        }

        var repository = segments[1].EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? segments[1][..^4] : segments[1];

        return new TerraformModuleSource
        {
            ArchiveUrl = new Uri($"https://codeload.github.com/{segments[0]}/{repository}/tar.gz/{reference}"),
            Extension = TerraformModuleArchiveReader.TarGzExtension,
            IsGitHubArchive = true,
            Subdirectory = string.IsNullOrEmpty(subdirectory) ? null : Uri.UnescapeDataString(subdirectory),
        };
    }
}
