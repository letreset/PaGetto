using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using PaGetto.Core.Entities;

namespace PaGetto.Core.Feeds;

/// <summary>
/// Applies a feed's storage quota to pushes. Versions stored from a mirror count toward the
/// usage but are never refused, so a full feed keeps serving its mirrors.
/// </summary>
public partial class FeedStorageQuota
{
    /// <summary>
    /// The share of the quota above which every accepted push logs a warning.
    /// </summary>
    public const double WarningThreshold = 0.9;

    private readonly IFeedSettingsResolver _feedSettings;
    private readonly IFeedStorageUsageService _usage;
    private readonly ILogger<FeedStorageQuota> _logger;

    public FeedStorageQuota(
        IFeedSettingsResolver feedSettings,
        IFeedStorageUsageService usage,
        ILogger<FeedStorageQuota> logger)
    {
        _feedSettings = feedSettings ?? throw new ArgumentNullException(nameof(feedSettings));
        _usage = usage ?? throw new ArgumentNullException(nameof(usage));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Whether the feed can store a push of the given size without going over its quota.
    /// </summary>
    /// <param name="feed">The feed pushed to.</param>
    /// <param name="incomingBytes">The size of the push, or 0 when it is not known.</param>
    /// <param name="cancellationToken">A token to cancel the task.</param>
    /// <returns>False if the feed is full, or the push would take it over its quota.</returns>
    public async Task<bool> CanStoreAsync(Feed feed, long incomingBytes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(feed);

        var quotaBytes = _feedSettings.GetStorageQuotaBytes(feed);
        if (quotaBytes == 0)
        {
            return true;
        }

        var usedBytes = await _usage.GetUsedBytesAsync(feed.Id, cancellationToken);
        var afterBytes = usedBytes + Math.Max(0, incomingBytes);
        if (usedBytes >= quotaBytes || afterBytes > quotaBytes)
        {
            LogQuotaExceeded(feed.Slug, usedBytes, incomingBytes, quotaBytes);
            return false;
        }

        if (afterBytes >= quotaBytes * WarningThreshold)
        {
            LogQuotaNearlyFull(feed.Slug, afterBytes, quotaBytes);
        }

        return true;
    }

    /// <summary>
    /// The message a refused push gets.
    /// </summary>
    public string GetExceededMessage(Feed feed)
    {
        return $"The push would exceed the feed's storage quota of {_feedSettings.GetStorageQuotaMiB(feed)} MiB. Delete packages to free space, or ask an administrator to raise the quota.";
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Refused a push to feed {FeedSlug}: {UsedBytes} bytes used, {IncomingBytes} bytes pushed, quota {QuotaBytes} bytes")]
    private partial void LogQuotaExceeded(string feedSlug, long usedBytes, long incomingBytes, long quotaBytes);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Feed {FeedSlug} uses {UsedBytes} of its {QuotaBytes} bytes storage quota")]
    private partial void LogQuotaNearlyFull(string feedSlug, long usedBytes, long quotaBytes);
}
