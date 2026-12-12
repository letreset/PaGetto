using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using PaGetto.Core.Artifacts;
using PaGetto.Core.Configuration;
using PaGetto.Core.Entities;
using PaGetto.Core.Feeds;
using PaGetto.Core.Upstream;
using ZstdSharp;

namespace PaGetto.Core.Conda;

/// <summary>
/// Reads packages from the mirrors of a conda feed, which are conda channels such as
/// <c>https://conda.anaconda.org/conda-forge</c>. A mirror's index of a subdir is read whole
/// (<c>repodata.json.zst</c>, else <c>repodata.json</c>), kept as a file by <see cref="CondaIndexFiles"/>
/// for the feed's upstream index cache duration and then revalidated with its <c>ETag</c>.
/// </summary>
public partial class CondaUpstreamClient
{
    // The largest index read, once decompressed. conda-forge's linux-64 index is several hundred MiB.
    private const long MaxIndexBytes = 8L * 1024 * 1024 * 1024;

    private readonly IFeedSettingsResolver _feedSettings;
    private readonly IUpstreamClientFactory _clients;
    private readonly CondaIndexFiles _files;
    private readonly ILogger<CondaUpstreamClient> _logger;

    public CondaUpstreamClient(
        IFeedSettingsResolver feedSettings,
        IUpstreamClientFactory clients,
        CondaIndexFiles files,
        ILogger<CondaUpstreamClient> logger)
    {
        _feedSettings = feedSettings ?? throw new ArgumentNullException(nameof(feedSettings));
        _clients = clients ?? throw new ArgumentNullException(nameof(clients));
        _files = files ?? throw new ArgumentNullException(nameof(files));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// The index of a subdir of each of the feed's mirrors, in the mirrors' order. A mirror that
    /// can't be read is left out; one that was read before and fails now keeps its last index.
    /// </summary>
    public virtual async Task<IReadOnlyList<CondaUpstreamIndex>> GetIndexesAsync(Feed feed, string subdir, CancellationToken cancellationToken)
    {
        var mirrors = _feedSettings.GetMirrorOptions(feed);
        var indexes = await Task.WhenAll(mirrors.Select(mirror => GetIndexAsync(feed, mirror, subdir, cancellationToken)));

        return indexes.Where(i => i?.Path != null).ToList();
    }

    /// <summary>
    /// Finds the first mirror whose index of the subdir has a file, and the file's entry there.
    /// </summary>
    /// <returns>The mirror and the entry, or null if no mirror has the file.</returns>
    public virtual async Task<(MirrorOptions Mirror, JsonObject Entry)?> FindEntryAsync(Feed feed, string subdir, string fileName, CancellationToken cancellationToken)
    {
        foreach (var mirror in _feedSettings.GetMirrorOptions(feed))
        {
            var index = await GetIndexAsync(feed, mirror, subdir, cancellationToken);
            if (index?.Path == null)
            {
                continue;
            }

            JsonObject entry;
            try
            {
                await using var stream = OpenIndex(index);
                entry = CondaRepodata.FindEntryOrNull(stream, fileName);
            }
            catch (FileNotFoundException)
            {
                // Replaced by a newer index meanwhile.
                continue;
            }

            if (entry != null)
            {
                return (mirror, entry);
            }
        }

        return null;
    }

    /// <summary>
    /// Downloads a package file to a temporary file, checked against the SHA-256 or MD5 of the mirror's entry.
    /// </summary>
    /// <returns>The file, or null if it can't be downloaded or doesn't match its entry.</returns>
    public virtual async Task<ArtifactFileContent> DownloadOrNullAsync(Feed feed, MirrorOptions mirror, string subdir, string fileName, JsonObject entry, long maxBytes, CancellationToken cancellationToken)
    {
        var url = GetSubdirUrl(mirror, subdir) + Uri.EscapeDataString(fileName);

        try
        {
            using var client = _clients.CreateHttpClient(mirror, feed.Id, authenticate: true);
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                UpstreamListingCache.ReportFailure(response);
                LogUpstreamFailed(url, (int)response.StatusCode);
                return null;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var content = await ArtifactFileContent.ReadAsync(stream, maxBytes, cancellationToken);

            var sha256 = GetString(entry, "sha256");
            var md5 = GetString(entry, "md5");
            if ((!string.IsNullOrEmpty(sha256) && !string.Equals(sha256, content.Sha256, StringComparison.OrdinalIgnoreCase))
                || (string.IsNullOrEmpty(sha256) && !string.IsNullOrEmpty(md5) && !string.Equals(md5, content.Md5, StringComparison.OrdinalIgnoreCase)))
            {
                content.Dispose();
                LogChecksumMismatch(url);
                return null;
            }

            return content;
        }
        catch (Exception e) when (e is HttpRequestException or ArtifactFileTooLargeException
            || (e is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            UpstreamListingCache.ReportFailure();
            LogRequestFailed(e, url);
            return null;
        }
    }

    /// <summary>
    /// Opens a mirror's index for reading. It may be deleted while it is read, when a newer one replaces it.
    /// </summary>
    public static FileStream OpenIndex(CondaUpstreamIndex index)
    {
        return new FileStream(index.Path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1024 * 1024);
    }

    private async Task<CondaUpstreamIndex> GetIndexAsync(Feed feed, MirrorOptions mirror, string subdir, CancellationToken cancellationToken)
    {
        var duration = _feedSettings.GetUpstreamIndexCacheDuration(feed);
        var slot = $"upstream/{feed.Id}/{mirror.PackageSource.AbsoluteUri}/{subdir}";

        return await _files.GetUpstreamAsync(
            slot,
            feed.UpdatedAtUtc,
            (current, path) => ReadIndexAsync(feed, mirror, subdir, current, path, duration),
            cancellationToken);
    }

    /// <summary>
    /// Reads a mirror's index of a subdir to <paramref name="path"/>, or revalidates the current one.
    /// </summary>
    private async Task<CondaUpstreamIndex> ReadIndexAsync(Feed feed, MirrorOptions mirror, string subdir, CondaUpstreamIndex current, string path, TimeSpan duration)
    {
        var baseUrl = GetSubdirUrl(mirror, subdir);
        var expires = DateTime.UtcNow + (duration > TimeSpan.Zero ? duration : TimeSpan.Zero);

        foreach (var (fileName, compressed) in new[] { ("repodata.json.zst", true), ("repodata.json", false) })
        {
            var url = baseUrl + fileName;
            try
            {
                using var client = _clients.CreateHttpClient(mirror, feed.Id, authenticate: true);
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                if (current?.ETag != null && current.Id.EndsWith(fileName, StringComparison.Ordinal))
                {
                    request.Headers.IfNoneMatch.Add(EntityTagHeaderValue.Parse(current.ETag));
                }

                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, CancellationToken.None);
                if (response.StatusCode == HttpStatusCode.NotModified && current != null)
                {
                    return new CondaUpstreamIndex
                    {
                        Path = current.Path,
                        Id = current.Id,
                        ETag = current.ETag,
                        FeedUpdatedAtUtc = feed.UpdatedAtUtc,
                        ExpiresAtUtc = expires,
                    };
                }

                if (compressed && response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden)
                {
                    // Not every channel has the compressed index (and some answer 403 for files they lack).
                    continue;
                }

                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    // The mirror has no such subdir.
                    return new CondaUpstreamIndex { FeedUpdatedAtUtc = feed.UpdatedAtUtc, ExpiresAtUtc = expires };
                }

                if (!response.IsSuccessStatusCode)
                {
                    UpstreamListingCache.ReportFailure(response);
                    LogUpstreamFailed(url, (int)response.StatusCode);
                    return Failed(feed, current);
                }

                await using (var body = await response.Content.ReadAsStreamAsync(CancellationToken.None))
                await using (var decompressed = compressed ? new DecompressionStream(body) : body)
                await using (var limited = new LimitedReadStream(decompressed, MaxIndexBytes, () => new InvalidDataException($"The index is larger than {MaxIndexBytes / 1024 / 1024} MiB.")))
                await using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1024 * 1024, useAsync: true))
                {
                    await limited.CopyToAsync(file, CancellationToken.None);
                }

                LogIndexRead(url);
                return new CondaUpstreamIndex
                {
                    Path = path,
                    Id = $"{Guid.NewGuid():N}/{fileName}",
                    ETag = response.Headers.ETag?.ToString(),
                    FeedUpdatedAtUtc = feed.UpdatedAtUtc,
                    ExpiresAtUtc = expires,
                };
            }
            catch (Exception e) when (e is HttpRequestException or InvalidDataException or ZstdException or IOException or TaskCanceledException)
            {
                UpstreamListingCache.ReportFailure();
                LogRequestFailed(e, url);
                return Failed(feed, current);
            }
        }

        return Failed(feed, current);
    }

    /// <summary>
    /// What is kept when a mirror fails: the index read before, or nothing, for a short time.
    /// </summary>
    private static CondaUpstreamIndex Failed(Feed feed, CondaUpstreamIndex current)
    {
        return new CondaUpstreamIndex
        {
            Path = current?.Path,
            Id = current?.Id,
            ETag = current?.ETag,
            FeedUpdatedAtUtc = feed.UpdatedAtUtc,
            ExpiresAtUtc = DateTime.UtcNow + UpstreamListingCache.MissDuration,
        };
    }

    private static string GetSubdirUrl(MirrorOptions mirror, string subdir)
    {
        var baseUrl = mirror.PackageSource.AbsoluteUri;
        return (baseUrl.EndsWith('/') ? baseUrl : baseUrl + "/") + subdir + "/";
    }

    private static string GetString(JsonObject entry, string property)
    {
        return entry[property] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Read the conda index {UpstreamUrl}")]
    private partial void LogIndexRead(string upstreamUrl);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Upstream answered {StatusCode} for {UpstreamUrl}")]
    private partial void LogUpstreamFailed(string upstreamUrl, int statusCode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to read {UpstreamUrl}")]
    private partial void LogRequestFailed(Exception exception, string upstreamUrl);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The package at {UpstreamUrl} does not match the checksum of the mirror's index")]
    private partial void LogChecksumMismatch(string upstreamUrl);
}
