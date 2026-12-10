using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using PaGetto.Core.Artifacts;
using PaGetto.Core.Configuration;
using PaGetto.Core.Entities;
using PaGetto.Core.Feeds;
using PaGetto.Core.Upstream;

namespace PaGetto.Core.Conan;

/// <summary>
/// Reads from the mirrors of a Conan feed, which are Conan 2 remotes such as ConanCenter
/// (<c>https://center2.conan.io</c>): the REST API v2 below the remote's URL. The first mirror that
/// lists a recipe's or a binary's revisions serves them; searches combine every mirror's results.
/// Listings are cached for the feed's upstream listing cache duration.
/// </summary>
public partial class ConanUpstreamClient
{
    // Listings and searches are small; this bounds what a mirror can make the server read.
    private const long MaxListingBytes = 16L * 1024 * 1024;

    private readonly IFeedSettingsResolver _feedSettings;
    private readonly IUpstreamClientFactory _clients;
    private readonly UpstreamListingCache _cache;
    private readonly ILogger<ConanUpstreamClient> _logger;

    public ConanUpstreamClient(
        IFeedSettingsResolver feedSettings,
        IUpstreamClientFactory clients,
        UpstreamListingCache cache,
        ILogger<ConanUpstreamClient> logger)
    {
        _feedSettings = feedSettings ?? throw new ArgumentNullException(nameof(feedSettings));
        _clients = clients ?? throw new ArgumentNullException(nameof(clients));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// The revisions of a recipe on the first mirror that has it.
    /// </summary>
    /// <returns>The revisions, newest first. Empty if the feed has no mirrors or none has the recipe.</returns>
    public virtual Task<IReadOnlyList<ConanRevision>> ListRecipeRevisionsAsync(Feed feed, ConanReference reference, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reference);

        return ListRevisionsAsync(feed, $"{reference.ToPath()}/revisions", cancellationToken);
    }

    /// <summary>
    /// The revisions of a binary of a recipe revision on the first mirror that has it.
    /// </summary>
    /// <returns>The revisions, newest first. Empty if the feed has no mirrors or none has the binary.</returns>
    public virtual Task<IReadOnlyList<ConanRevision>> ListPackageRevisionsAsync(
        Feed feed,
        ConanReference reference,
        string recipeRevision,
        string packageId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reference);

        return ListRevisionsAsync(feed, $"{reference.ToPath()}/revisions/{recipeRevision}/packages/{packageId}/revisions", cancellationToken);
    }

    /// <summary>
    /// Searches every mirror for recipes, with the pattern as the client sent it.
    /// </summary>
    /// <returns>The references the mirrors found, as they wrote them, e.g. <c>zlib/1.3.1@_/_</c>.</returns>
    public virtual async Task<IReadOnlyList<string>> SearchAsync(Feed feed, string query, bool ignoreCase, CancellationToken cancellationToken)
    {
        var mirrors = _feedSettings.GetMirrorOptions(feed);
        if (mirrors.Count == 0)
        {
            return [];
        }

        var path = $"search?q={Uri.EscapeDataString(query ?? string.Empty)}" + (ignoreCase ? string.Empty : "&ignorecase=False");

        return await GetCachedAsync<string>(feed, ("conan-search", path), async token =>
        {
            var results = new List<string>();
            foreach (var mirror in mirrors)
            {
                var json = await GetJsonOrNullAsync(mirror, feed.Id, path, token);
                if (json?["results"] is JsonArray array)
                {
                    results.AddRange(array.OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var s) ? s : null).Where(s => s != null));
                }
            }

            return results.Distinct(StringComparer.Ordinal).ToList();
        }, cancellationToken);
    }

    /// <summary>
    /// The binaries of a recipe revision on the first mirror that lists any, as its package search
    /// returns them: each package id with its settings, options, requirements and <c>conaninfo.txt</c>.
    /// </summary>
    /// <returns>Each package id with its entry as JSON. Empty if no mirror has a binary of the revision.</returns>
    public virtual async Task<IReadOnlyList<KeyValuePair<string, string>>> SearchPackagesAsync(
        Feed feed,
        ConanReference reference,
        string recipeRevision,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reference);

        var mirrors = _feedSettings.GetMirrorOptions(feed);
        if (mirrors.Count == 0)
        {
            return [];
        }

        var path = $"{reference.ToPath()}/revisions/{recipeRevision}/search";

        // Kept as JSON text: a cached JsonNode would be shared by every caller.
        return await GetCachedAsync<KeyValuePair<string, string>>(feed, ("conan-packages", path), async token =>
        {
            foreach (var mirror in mirrors)
            {
                if (await GetJsonOrNullAsync(mirror, feed.Id, path, token) is JsonObject packages && packages.Count > 0)
                {
                    return packages
                        .Where(p => p.Value is JsonObject && ConanReference.IsValidId(p.Key))
                        .Select(p => KeyValuePair.Create(p.Key, p.Value.ToJsonString()))
                        .ToList();
                }
            }

            return [];
        }, cancellationToken);
    }

    /// <summary>
    /// The files of a revision on the first mirror that has it.
    /// </summary>
    /// <param name="feed">The feed.</param>
    /// <param name="revisionPath">
    /// The revision below <c>v2/conans/</c>, e.g. <c>zlib/1.3.1/_/_/revisions/{rrev}</c> or, for a
    /// binary, with <c>/packages/{package id}/revisions/{prev}</c> after it.
    /// </param>
    /// <param name="cancellationToken">A token to cancel the task.</param>
    /// <returns>The files and the mirror that has them, or null if no mirror has the revision.</returns>
    public virtual async Task<ConanUpstreamFiles> ListFilesOrNullAsync(Feed feed, string revisionPath, CancellationToken cancellationToken)
    {
        foreach (var mirror in _feedSettings.GetMirrorOptions(feed))
        {
            if (await GetJsonOrNullAsync(mirror, feed.Id, revisionPath + "/files", cancellationToken) is { } json
                && json["files"] is JsonObject files)
            {
                return new ConanUpstreamFiles { Mirror = mirror, Paths = files.Select(f => f.Key).ToList() };
            }
        }

        return null;
    }

    /// <summary>
    /// Downloads a file of a revision from a mirror.
    /// </summary>
    /// <returns>The file, or null if the mirror doesn't have it.</returns>
    /// <exception cref="HttpRequestException">The mirror failed.</exception>
    /// <exception cref="ArtifactFileTooLargeException">The file is larger than <paramref name="maxBytes"/>.</exception>
    public virtual async Task<ArtifactFileContent> DownloadFileOrNullAsync(
        Feed feed,
        MirrorOptions mirror,
        string filePath,
        long maxBytes,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(feed);
        ArgumentNullException.ThrowIfNull(mirror);

        using var client = _clients.CreateHttpClient(mirror, feed.Id, authenticate: true);
        using var response = await client.GetAsync(GetUrl(mirror, filePath), HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();

        await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
        return await ArtifactFileContent.ReadAsync(body, maxBytes, cancellationToken);
    }

    /// <summary>
    /// The URL of a path of the REST API v2 on a mirror.
    /// </summary>
    public static Uri GetUrl(MirrorOptions mirror, string path)
    {
        ArgumentNullException.ThrowIfNull(mirror);

        return new Uri($"{mirror.PackageSource.AbsoluteUri.TrimEnd('/')}/v2/conans/{path}");
    }

    private async Task<IReadOnlyList<ConanRevision>> ListRevisionsAsync(Feed feed, string path, CancellationToken cancellationToken)
    {
        var mirrors = _feedSettings.GetMirrorOptions(feed);
        if (mirrors.Count == 0)
        {
            return [];
        }

        return await GetCachedAsync<ConanRevision>(feed, ("conan-revisions", path), async token =>
        {
            foreach (var mirror in mirrors)
            {
                var revisions = ReadRevisions(await GetJsonOrNullAsync(mirror, feed.Id, path, token));
                if (revisions.Count > 0)
                {
                    return revisions;
                }
            }

            return [];
        }, cancellationToken);
    }

    private async Task<IReadOnlyList<T>> GetCachedAsync<T>(
        Feed feed,
        (string Kind, string Path) what,
        Func<CancellationToken, Task<IReadOnlyList<T>>> list,
        CancellationToken cancellationToken)
    {
        var duration = _feedSettings.GetUpstreamListingCacheDuration(feed);
        if (duration <= TimeSpan.Zero)
        {
            return await list(cancellationToken);
        }

        // Saving a feed (including its mirrors) updates UpdatedAtUtc, which invalidates its entries.
        var key = (what.Kind, feed.Id, feed.UpdatedAtUtc.Ticks, what.Path);

        return await _cache.GetOrListAsync(key, duration, list, cancellationToken);
    }

    private static List<ConanRevision> ReadRevisions(JsonNode json)
    {
        var revisions = new List<ConanRevision>();
        if (json?["revisions"] is not JsonArray array)
        {
            return revisions;
        }

        foreach (var item in array.OfType<JsonObject>())
        {
            var revision = item["revision"] is JsonValue r && r.TryGetValue<string>(out var id) ? id : null;
            var time = item["time"] is JsonValue t && t.TryGetValue<string>(out var text) ? ConanRevision.ParseTime(text) : null;
            if (ConanReference.IsValidId(revision) && time != null)
            {
                revisions.Add(new ConanRevision(revision, time.Value));
            }
        }

        return revisions.OrderByDescending(r => r.TimeUtc).ToList();
    }

    /// <returns>The JSON the mirror answers, or null if it doesn't have the path or failed.</returns>
    private async Task<JsonNode> GetJsonOrNullAsync(MirrorOptions mirror, Guid feedId, string path, CancellationToken cancellationToken)
    {
        var url = GetUrl(mirror, path);
        try
        {
            using var client = _clients.CreateHttpClient(mirror, feedId, authenticate: true);
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
            {
                return null;
            }

            if (!response.IsSuccessStatusCode)
            {
                UpstreamListingCache.ReportFailure(response);
                LogRequestFailed(url, (int)response.StatusCode);
                return null;
            }

            await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using var limited = new LimitedReadStream(
                body,
                MaxListingBytes,
                () => new InvalidDataException($"The answer is larger than {MaxListingBytes / 1024 / 1024} MiB."));

            return await JsonNode.ParseAsync(limited, cancellationToken: cancellationToken);
        }
        catch (Exception e) when (e is HttpRequestException or InvalidDataException or JsonException
            || (e is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            UpstreamListingCache.ReportFailure();
            // A mirror that is down is skipped, like a NuGet mirror.
            LogRequestException(e, url);
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Upstream answered {StatusCode} for the Conan request {UpstreamUrl}")]
    private partial void LogRequestFailed(Uri upstreamUrl, int statusCode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to read the Conan request {UpstreamUrl}")]
    private partial void LogRequestException(Exception exception, Uri upstreamUrl);
}
