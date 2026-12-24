using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using PaGetto.Core.Configuration;
using PaGetto.Core.Entities;
using PaGetto.Core.FeedTypes;

namespace PaGetto.Web.Models;

/// <summary>
/// Safe projection of a <see cref="Feed"/> for API responses.
/// Omits secret fields (password, token, custom headers) and replaces
/// them with boolean presence indicators.
/// </summary>
public class FeedResponse
{
    public Guid Id { get; set; }
    public string Slug { get; set; }
    public string Name { get; set; }
    public string Description { get; set; }
    public int SortOrder { get; set; }

    /// <summary>The package ecosystem the feed serves: <c>"NuGet"</c>, <c>"Pub"</c>, <c>"Npm"</c>, <c>"Maven"</c>, <c>"PyPI"</c>, <c>"Cargo"</c>, <c>"Go"</c>, <c>"RubyGems"</c>, <c>"Hex"</c>, <c>"Composer"</c>, <c>"CocoaPods"</c>, <c>"Swift"</c>, <c>"Cran"</c>, <c>"Ivy"</c>, <c>"Vsix"</c> <c>"VsCode"</c>, <c>"Oci"</c>, <c>"Generic"</c>, <c>"Conan"</c>, <c>"Terraform"</c> or <c>"Conda"</c>, or the key of an extension's feed type.</summary>
    [JsonConverter(typeof(FeedTypeJsonConverter))]
    public FeedType Type { get; set; }

    /// <summary>Whether the feed is a group, which serves the packages of other feeds of its type.</summary>
    public bool IsGroup { get; set; }

    /// <summary>The member a push to a group goes to; null for a feed that is no group, or a read-only group.</summary>
    public Guid? PushTargetFeedId { get; set; }

    public PackageOverwriteAllowed? AllowPackageOverwrites { get; set; }
    public PackageDeletionBehavior? PackageDeletionBehavior { get; set; }
    public bool? IsReadOnlyMode { get; set; }
    public uint? MaxPackageSizeMiB { get; set; }

    /// <summary>
    /// Deprecated: <see cref="MaxPackageSizeMiB"/> in whole GiB (rounded down), kept for existing API clients.
    /// </summary>
    public uint? MaxPackageSizeGiB { get; set; }

    public int? RetentionMaxMajorVersions { get; set; }
    public int? RetentionMaxMinorVersions { get; set; }
    public int? RetentionMaxPatchVersions { get; set; }
    public int? RetentionMaxPrereleaseVersions { get; set; }
    public bool? RetentionDeletePrereleasesOfOlderMajors { get; set; }
    public int? UpstreamListingCacheSeconds { get; set; }
    public int? UpstreamIndexCacheSeconds { get; set; }

    /// <summary>The feed's upstream mirrors, in priority order.</summary>
    public List<FeedMirrorResponse> Mirrors { get; set; }

    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }

    public static FeedResponse FromFeed(Feed feed) => new FeedResponse
    {
        Id = feed.Id,
        Slug = feed.Slug,
        Name = feed.Name,
        Description = feed.Description,
        SortOrder = feed.SortOrder,
        Type = feed.Type,
        IsGroup = feed.IsGroup,
        PushTargetFeedId = feed.PushTargetFeedId,
        AllowPackageOverwrites = feed.AllowPackageOverwrites,
        PackageDeletionBehavior = feed.PackageDeletionBehavior,
        IsReadOnlyMode = feed.IsReadOnlyMode,
        MaxPackageSizeMiB = feed.MaxPackageSizeMiB,
        MaxPackageSizeGiB = feed.MaxPackageSizeMiB / 1024,
        RetentionMaxMajorVersions = feed.RetentionMaxMajorVersions,
        RetentionMaxMinorVersions = feed.RetentionMaxMinorVersions,
        RetentionMaxPatchVersions = feed.RetentionMaxPatchVersions,
        RetentionMaxPrereleaseVersions = feed.RetentionMaxPrereleaseVersions,
        RetentionDeletePrereleasesOfOlderMajors = feed.RetentionDeletePrereleasesOfOlderMajors,
        UpstreamListingCacheSeconds = feed.UpstreamListingCacheSeconds,
        UpstreamIndexCacheSeconds = feed.UpstreamIndexCacheSeconds,
        Mirrors = (feed.Mirrors ?? [])
            .OrderBy(m => m.SortOrder)
            .Select(FeedMirrorResponse.FromMirror)
            .ToList(),
        CreatedAtUtc = feed.CreatedAtUtc,
        UpdatedAtUtc = feed.UpdatedAtUtc,
    };
}
