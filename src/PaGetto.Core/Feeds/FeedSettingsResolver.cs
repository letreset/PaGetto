using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using PaGetto.Core.Configuration;
using PaGetto.Core.Entities;
using Microsoft.Extensions.Options;

namespace PaGetto.Core.Feeds;

public class FeedSettingsResolver : IFeedSettingsResolver
{
    private readonly IOptionsSnapshot<PaGettoOptions> _options;
    private readonly IFeedContext _feedContext;

    public FeedSettingsResolver(IOptionsSnapshot<PaGettoOptions> options)
        : this(options, feedContext: null)
    {
    }

    /// <param name="options">The global settings.</param>
    /// <param name="feedContext">The current request's feed, for the mirrors of a group feed; null for none.</param>
    public FeedSettingsResolver(IOptionsSnapshot<PaGettoOptions> options, IFeedContext feedContext)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _feedContext = feedContext;
    }

    public PackageOverwriteAllowed GetAllowPackageOverwrites(Feed feed)
    {
        return feed?.AllowPackageOverwrites ?? _options.Value.AllowPackageOverwrites;
    }

    public PackageDeletionBehavior GetPackageDeletionBehavior(Feed feed)
    {
        return feed?.PackageDeletionBehavior ?? _options.Value.PackageDeletionBehavior;
    }

    public bool GetIsReadOnlyMode(Feed feed)
    {
        // A group stores nothing itself: what is pushed to it goes to its push target instead.
        if (feed?.IsGroup == true)
            return true;

        return feed?.IsReadOnlyMode ?? _options.Value.IsReadOnlyMode;
    }

    public uint GetMaxPackageSizeMiB(Feed feed)
    {
        return feed?.MaxPackageSizeMiB ?? _options.Value.EffectiveMaxPackageSizeMiB;
    }

    public RetentionOptions GetRetentionOptions(Feed feed)
    {
        var global = _options.Value.Retention ?? new RetentionOptions();

        if (feed == null)
            return global;

        return new RetentionOptions
        {
            MaxMajorVersions = feed.RetentionMaxMajorVersions.HasValue
                ? (uint?)feed.RetentionMaxMajorVersions.Value
                : global.MaxMajorVersions,
            MaxMinorVersions = feed.RetentionMaxMinorVersions.HasValue
                ? (uint?)feed.RetentionMaxMinorVersions.Value
                : global.MaxMinorVersions,
            MaxPatchVersions = feed.RetentionMaxPatchVersions.HasValue
                ? (uint?)feed.RetentionMaxPatchVersions.Value
                : global.MaxPatchVersions,
            MaxPrereleaseVersions = feed.RetentionMaxPrereleaseVersions.HasValue
                ? (uint?)feed.RetentionMaxPrereleaseVersions.Value
                : global.MaxPrereleaseVersions,
            DeletePrereleasesOfOlderMajors = feed.RetentionDeletePrereleasesOfOlderMajors ?? global.DeletePrereleasesOfOlderMajors,
        };
    }

    public RetentionOptions GetArtifactRetentionOptions(Feed feed)
    {
        ArgumentNullException.ThrowIfNull(feed);

        return new RetentionOptions
        {
            MaxMajorVersions = (uint?)feed.RetentionMaxMajorVersions,
            MaxMinorVersions = (uint?)feed.RetentionMaxMinorVersions,
            MaxPatchVersions = (uint?)feed.RetentionMaxPatchVersions,
            MaxPrereleaseVersions = (uint?)feed.RetentionMaxPrereleaseVersions,
            DeletePrereleasesOfOlderMajors = feed.RetentionDeletePrereleasesOfOlderMajors == true,
        };
    }

    public TimeSpan GetUpstreamListingCacheDuration(Feed feed)
    {
        var seconds = feed?.UpstreamListingCacheSeconds ?? _options.Value.UpstreamListingCacheSeconds;

        return seconds > 0 ? TimeSpan.FromSeconds(seconds) : TimeSpan.Zero;
    }

    public TimeSpan GetUpstreamIndexCacheDuration(Feed feed)
    {
        var seconds = feed?.UpstreamIndexCacheSeconds ?? _options.Value.UpstreamIndexCacheSeconds;

        if (seconds == null)
            return GetUpstreamListingCacheDuration(feed);

        return seconds > 0 ? TimeSpan.FromSeconds(seconds.Value) : TimeSpan.Zero;
    }

    public int GetMirrorCacheRetentionDays(Feed feed)
    {
        return Math.Max(0, feed?.MirrorCacheRetentionDays ?? _options.Value.MirrorCacheRetentionDays);
    }

    public uint GetStorageQuotaMiB(Feed feed)
    {
        return feed?.StorageQuotaMiB ?? _options.Value.StorageQuotaMiB;
    }

    public int GetRecycleBinRetentionDays()
    {
        return Math.Max(0, _options.Value.RecycleBinRetentionDays);
    }

    public bool GetBlockMaliciousPackages(Feed feed)
    {
        feed = GetMirrorFeed(feed);

        return feed?.BlockMaliciousPackages ?? _options.Value.MaliciousPackages.Enabled;
    }

    public IReadOnlyList<MirrorOptions> GetMirrorOptions(Feed feed)
    {
        feed = GetMirrorFeed(feed);

        if (feed?.Mirrors == null)
            return [];

        return feed.Mirrors
            .Where(m => m.Enabled && !string.IsNullOrEmpty(m.PackageSource))
            .OrderBy(m => m.SortOrder)
            .Select(ToMirrorOptions)
            .ToList();
    }

    /// <summary>
    /// The feed whose mirrors <paramref name="feed"/> uses: a group feed uses those of its mirror
    /// member (see <see cref="IFeedContext.GroupMirrorMember"/>), and has none outside the request
    /// that reads it.
    /// </summary>
    private Feed GetMirrorFeed(Feed feed)
    {
        if (feed?.IsGroup != true)
            return feed;

        return _feedContext?.CurrentFeed?.Id == feed.Id ? _feedContext.GroupMirrorMember : null;
    }

    private static MirrorOptions ToMirrorOptions(FeedMirror mirror)
    {
        var options = new MirrorOptions
        {
            Enabled = true,
            PackageSource = new Uri(mirror.PackageSource),
            Legacy = mirror.Legacy,
            PackageDownloadTimeoutSeconds = mirror.DownloadTimeoutSeconds ?? 600,
            MaxRetries = mirror.MaxRetries ?? MirrorOptions.DefaultMaxRetries,
        };

        if (mirror.AuthType.HasValue && mirror.AuthType.Value != MirrorAuthenticationType.None)
        {
            options.Authentication = new MirrorAuthenticationOptions
            {
                Type = mirror.AuthType.Value,
                Username = mirror.AuthUsername,
                Password = mirror.AuthPassword,
                Token = mirror.AuthToken,
                CustomHeaders = DeserializeCustomHeaders(mirror.AuthCustomHeaders),
            };
        }

        return options;
    }

    private static Dictionary<string, string> DeserializeCustomHeaders(string json)
    {
        if (string.IsNullOrEmpty(json))
            return [];

        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
