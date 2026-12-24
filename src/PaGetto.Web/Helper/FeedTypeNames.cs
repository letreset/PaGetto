using System;
using PaGetto.Core.Entities;
using PaGetto.Core.FeedTypes;

namespace PaGetto.Web.Helper;

/// <summary>
/// What the web UI shows for each feed type.
/// </summary>
public static class FeedTypeNames
{
    /// <summary>
    /// The name of the ecosystem, e.g. "NuGet", "Dart", "npm", "Maven", "Python", "Rust", "Go", "Ruby", "Hex", "PHP", "CocoaPods", "Swift", "R", "Ivy", "VSIX", "VS Code", "OCI", "Generic", "Conan", "Terraform" or "Conda", or the one an extension gives its feed type.
    /// </summary>
    public static string GetDisplayName(FeedType type)
    {
        return type switch
        {
            FeedType.Pub => "Dart",
            FeedType.Npm => "npm",
            FeedType.Maven => "Maven",
            FeedType.PyPI => "Python",
            FeedType.Cargo => "Rust",
            FeedType.Go => "Go",
            FeedType.RubyGems => "Ruby",
            FeedType.Hex => "Hex",
            FeedType.Composer => "PHP",
            FeedType.CocoaPods => "CocoaPods",
            FeedType.Swift => "Swift",
            FeedType.Ivy => "Ivy",
            FeedType.Vsix => "VSIX",
            FeedType.VsCode => "VS Code",
            FeedType.Oci => "OCI",
            FeedType.Generic => "Generic",
            FeedType.Conan => "Conan",
            FeedType.Terraform => "Terraform",
            FeedType.Conda => "Conda",
            FeedType.NuGet => "NuGet",
            _ => FeedTypeRegistry.FindOrNull(type)?.DisplayName ?? $"Unknown ({(int)type})",
        };
    }

    /// <summary>
    /// The URL clients are configured with: the service index of a NuGet feed, the hosted URL of a
    /// Dart feed, the registry URL of an npm feed, the repository URL of a Maven feed, the index
    /// URL of a PyPI feed, the sparse index URL of a Cargo feed, the GOPROXY URL of a Go feed, the
    /// gem source URL of a RubyGems feed, the repository URL of a Hex feed, the repository URL of a
    /// Composer feed, the spec repository URL of a CocoaPods feed, the registry URL of a Swift feed, the
    /// repository URL of a CRAN feed, the repository URL of an Ivy feed, the gallery feed URL of a VSIX feed, the
    /// gallery service URL of a VS Code feed, the registry prefix of an OCI feed (see <see cref="GetOciRegistry"/>), the files URL of a generic feed, the remote URL of a Conan feed, the provider network mirror URL of a Terraform feed, or the channel URL of a conda feed.
    /// </summary>
    /// <param name="type">The feed's type.</param>
    /// <param name="feedUrl">The feed's root URL, e.g. <c>https://example.com/feeds/internal</c>.</param>
    public static string GetClientUrl(FeedType type, string feedUrl)
    {
        feedUrl = feedUrl.TrimEnd('/');

        return type switch
        {
            FeedType.Pub => feedUrl,
            FeedType.Npm => feedUrl + "/npm/",
            FeedType.Maven => feedUrl + "/maven2/",
            FeedType.PyPI => feedUrl + "/pypi/simple/",
            FeedType.Cargo => "sparse+" + feedUrl + "/cargo/index/",
            FeedType.Go => feedUrl + "/go",
            FeedType.RubyGems => feedUrl + "/rubygems/",
            FeedType.Hex => feedUrl + "/hex",
            FeedType.Composer => feedUrl + "/composer",
            FeedType.CocoaPods => feedUrl + "/cocoapods/",
            FeedType.Swift => feedUrl + "/swift",
            FeedType.Ivy => feedUrl + "/ivy",
            FeedType.Vsix => feedUrl + "/vsix/atom.xml",
            FeedType.VsCode => feedUrl + "/vscode/gallery",
            FeedType.Oci => GetOciRegistry(feedUrl),
            FeedType.Generic => feedUrl + "/files/",
            FeedType.Conan => feedUrl + "/conan",
            FeedType.Terraform => feedUrl + "/terraform/mirror/v1/",
            FeedType.Conda => feedUrl + "/conda",
            FeedType.NuGet => feedUrl + "/v3/index.json",
            _ => FeedTypeRegistry.FindOrNull(type)?.GetClientUrl(feedUrl) ?? feedUrl,
        };
    }

    /// <summary>
    /// The registry prefix of an OCI feed's repositories, which container clients put before a
    /// repository name: the host and the feed's slug, e.g. <c>example.com/internal</c>. Clients
    /// only use a registry at the root of its host, so the server's path base is left out.
    /// </summary>
    /// <param name="feedUrl">The feed's root URL, e.g. <c>https://example.com/feeds/internal</c>.</param>
    public static string GetOciRegistry(string feedUrl)
    {
        var uri = new Uri(feedUrl.TrimEnd('/'));
        return $"{uri.Authority}/{uri.Segments[^1].TrimEnd('/')}";
    }

    /// <summary>
    /// A short form of an OCI digest for the web UI: the algorithm and 12 hex digits.
    /// </summary>
    public static string ShortDigest(string digest)
    {
        return digest?.StartsWith("sha256:", StringComparison.Ordinal) == true && digest.Length > 19 ? digest[..19] : digest;
    }

    /// <summary>
    /// The Razor page that shows a package of a feed of this type. Both pages take the route values
    /// <c>id</c> and <c>version</c>.
    /// </summary>
    public static string GetPackagePage(FeedType type)
    {
        return type == FeedType.NuGet ? "/Package" : "/Artifact";
    }

    /// <summary>
    /// The source address of a Terraform module or provider of a feed: the host before its address,
    /// e.g. <c>example.com/acme/network/aws</c>. Terraform resolves the host through its discovery
    /// document or a <c>host</c> block of its CLI configuration (see the Connect page).
    /// </summary>
    /// <param name="feedUrl">The feed's root URL, e.g. <c>https://example.com/feeds/internal</c>.</param>
    /// <param name="address">The module's <c>namespace/name/system</c> or the provider's <c>namespace/type</c>.</param>
    public static string GetTerraformSource(string feedUrl, string address)
    {
        return $"{new Uri(feedUrl).Authority}/{address}";
    }
}
