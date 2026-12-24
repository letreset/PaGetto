using System;
using System.Collections.Generic;
using System.Linq;
using PaGetto.Core.Cargo;
using PaGetto.Core.CocoaPods;
using PaGetto.Core.Composer;
using PaGetto.Core.Conan;
using PaGetto.Core.Conda;
using PaGetto.Core.Entities;
using PaGetto.Core.FeedTypes;
using PaGetto.Core.Go;
using PaGetto.Core.Hex;
using PaGetto.Core.Maven;
using PaGetto.Core.Npm;
using PaGetto.Core.Pub;
using PaGetto.Core.PyPI;
using PaGetto.Core.RubyGems;
using PaGetto.Core.Swift;
using PaGetto.Core.Vsix;

namespace PaGetto.Core.Artifacts;

/// <summary>
/// Orders the versions of an <see cref="Artifact"/>. Each ecosystem has its own version rules, so
/// the order depends on the type of the feed.
/// </summary>
public static class ArtifactVersionOrder
{
    /// <summary>
    /// The tag that names the version clients install by default.
    /// </summary>
    public const string LatestTag = "latest";

    /// <summary>
    /// The comparer for the version strings of a feed type, lowest version first.
    /// </summary>
    public static IComparer<string> GetComparer(FeedType feedType)
    {
        return feedType switch
        {
            FeedType.Pub => PubVersion.StringComparer,
            FeedType.Npm or FeedType.VsCode => NpmVersion.StringComparer,
            FeedType.Maven or FeedType.Ivy => MavenVersion.StringComparer,
            FeedType.PyPI => PyPIVersion.StringComparer,
            FeedType.Cargo => CargoVersion.StringComparer,
            FeedType.Go => GoVersion.StringComparer,
            FeedType.RubyGems => RubyGemsVersion.StringComparer,
            FeedType.Hex => HexVersion.StringComparer,
            FeedType.Composer => ComposerVersion.StringComparer,
            FeedType.CocoaPods => CocoaPodsVersion.StringComparer,
            FeedType.Swift => SwiftVersion.StringComparer,
            FeedType.Vsix => VsixVersion.StringComparer,
            FeedType.Conan => ConanVersion.StringComparer,
            FeedType.Conda => CondaVersion.StringComparer,

            // Module and provider versions are semantic versions, ordered like crate versions.
            FeedType.Terraform => CargoVersion.StringComparer,

            // A manifest is named by its digest, which has no order (see SortDescending).
            FeedType.Oci => StringComparer.Ordinal,

            // A file has one version, GenericPath.Version.
            FeedType.Generic => StringComparer.OrdinalIgnoreCase,
            _ when FeedTypeRegistry.FindOrNull(feedType) is { } extension => extension.VersionComparer,

            // The extension was removed: the feed can still be shown, but its versions have no real order.
            _ when !FeedTypeRegistry.IsKnown(feedType) => StringComparer.OrdinalIgnoreCase,
            _ => throw new NotSupportedException($"Feeds of type {feedType} do not store artifacts."),
        };
    }

    /// <summary>
    /// Sorts versions, newest first. OCI manifests, named by their digests, are sorted by when
    /// they were pushed.
    /// </summary>
    public static List<ArtifactVersion> SortDescending(FeedType feedType, IEnumerable<ArtifactVersion> versions)
    {
        if (feedType == FeedType.Oci)
        {
            return versions.OrderByDescending(v => v.Published).ThenBy(v => v.Version, StringComparer.Ordinal).ToList();
        }

        return versions.OrderByDescending(v => v.Version, GetComparer(feedType)).ToList();
    }

    /// <summary>
    /// The version shown for a package by default: the one its <c>latest</c> tag points at (an npm
    /// dist-tag, which clients install by default), or else the newest listed stable version, or
    /// the newest listed one when there is no stable version, or the newest one when none is listed.
    /// </summary>
    /// <param name="feedType">The type of the package's feed.</param>
    /// <param name="versions">The package's versions.</param>
    /// <param name="tags">The package's tags, or null when it has none.</param>
    /// <returns>The version, or null if there are no versions.</returns>
    public static ArtifactVersion GetLatest(FeedType feedType, IEnumerable<ArtifactVersion> versions, IEnumerable<ArtifactTag> tags = null)
    {
        var sorted = SortDescending(feedType, versions);

        var latestTag = tags?.FirstOrDefault(t => t.Name == LatestTag);
        var tagged = latestTag == null
            ? null
            : sorted.FirstOrDefault(v => string.Equals(v.Version, latestTag.Version, StringComparison.OrdinalIgnoreCase));

        return tagged
            ?? sorted.FirstOrDefault(v => v.Listed && !v.IsPrerelease)
            ?? sorted.FirstOrDefault(v => v.Listed)
            ?? sorted.FirstOrDefault();
    }
}
