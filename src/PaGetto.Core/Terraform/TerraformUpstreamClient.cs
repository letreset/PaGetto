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

namespace PaGetto.Core.Terraform;

/// <summary>
/// Reads modules and providers from the mirrors of a Terraform feed, which are registries such as
/// <c>https://registry.terraform.io</c>, <c>https://registry.opentofu.org</c> or another Terraform
/// feed. A mirror's services are found through its discovery document
/// (<c>{mirror}/.well-known/terraform.json</c>). The mirrors are tried in order: the first that has
/// a module or provider lists its versions, and a version is downloaded from the mirror that listed it.
/// </summary>
public partial class TerraformUpstreamClient
{
    public const string ModulesService = "modules.v1";
    public const string ProvidersService = "providers.v1";
    public const string DiscoveryPath = ".well-known/terraform.json";

    // The most read for one discovery document, version list or download answer.
    private const long MaxJsonBytes = 16L * 1024 * 1024;

    private readonly IFeedSettingsResolver _feedSettings;
    private readonly IUpstreamClientFactory _clients;
    private readonly UpstreamListingCache _cache;
    private readonly ILogger<TerraformUpstreamClient> _logger;

    public TerraformUpstreamClient(
        IFeedSettingsResolver feedSettings,
        IUpstreamClientFactory clients,
        UpstreamListingCache cache,
        ILogger<TerraformUpstreamClient> logger)
    {
        _feedSettings = feedSettings ?? throw new ArgumentNullException(nameof(feedSettings));
        _clients = clients ?? throw new ArgumentNullException(nameof(clients));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Lists the versions of a module on the feed's mirrors, cached for the feed's upstream listing
    /// cache duration.
    /// </summary>
    /// <returns>The versions, or an empty list if no mirror has the module.</returns>
    public virtual Task<IReadOnlyList<TerraformVersionInfo>> ListModuleVersionsAsync(
        Feed feed, string @namespace, string name, string system, CancellationToken cancellationToken)
    {
        var path = $"{Escape(@namespace)}/{Escape(name)}/{Escape(system)}/versions";

        return ListAsync(feed, ModulesService, path, ReadModuleVersions, cancellationToken);
    }

    /// <summary>
    /// Lists the versions of a provider on the feed's mirrors with their protocols and platforms,
    /// cached for the feed's upstream listing cache duration.
    /// </summary>
    /// <returns>The versions, or an empty list if no mirror has the provider.</returns>
    public virtual Task<IReadOnlyList<TerraformVersionInfo>> ListProviderVersionsAsync(
        Feed feed, string @namespace, string type, CancellationToken cancellationToken)
    {
        var path = $"{Escape(@namespace)}/{Escape(type)}/versions";

        return ListAsync(feed, ProvidersService, path, ReadProviderVersions, cancellationToken);
    }

    /// <summary>
    /// Asks a mirror where a module version is downloaded from: the <c>X-Terraform-Get</c> header
    /// of its download endpoint, or the <c>location</c> of a JSON answer.
    /// </summary>
    /// <returns>The location and the URL it is relative to, or nulls if the mirror doesn't answer.</returns>
    public virtual async Task<(string Location, Uri BaseUrl)> GetModuleLocationAsync(
        Feed feed, MirrorOptions mirror, string @namespace, string name, string system, string version, CancellationToken cancellationToken)
    {
        var service = await DiscoverAsync(feed, mirror, ModulesService, cancellationToken);
        if (service == null)
        {
            return (null, null);
        }

        var url = new Uri(service, $"{Escape(@namespace)}/{Escape(name)}/{Escape(system)}/{Escape(version)}/download");
        try
        {
            using var client = _clients.CreateHttpClient(mirror, feed.Id, authenticate: true);
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                UpstreamListingCache.ReportFailure(response);
                LogUpstreamFailed(url.AbsoluteUri, (int)response.StatusCode);
                return (null, null);
            }

            if (response.Headers.TryGetValues("X-Terraform-Get", out var values) && values.FirstOrDefault() is { Length: > 0 } location)
            {
                return (location, url);
            }

            await using var content = await response.Content.ReadAsStreamAsync(cancellationToken);
            var json = await ReadJsonAsync(content, cancellationToken);
            return (GetString(json as JsonObject, "location"), url);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or InvalidDataException
            || (e is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            UpstreamListingCache.ReportFailure();
            LogRequestFailed(e, url.AbsoluteUri);
            return (null, null);
        }
    }

    /// <summary>
    /// Reads a mirror's answer to the download endpoint of a provider version and platform: the
    /// package's file name, URLs and SHA-256, the URLs of the checksums file and its signature, and
    /// the signing keys. The URLs in it are made absolute.
    /// </summary>
    /// <returns>The answer, or null if the mirror doesn't have the version for the platform.</returns>
    public virtual async Task<JsonObject> GetProviderPackageOrNullAsync(
        Feed feed, MirrorOptions mirror, string @namespace, string type, string version, string os, string arch, CancellationToken cancellationToken)
    {
        var service = await DiscoverAsync(feed, mirror, ProvidersService, cancellationToken);
        if (service == null)
        {
            return null;
        }

        var url = new Uri(service, $"{Escape(@namespace)}/{Escape(type)}/{Escape(version)}/download/{Escape(os)}/{Escape(arch)}");
        if (await TryReadJsonAsync(feed, mirror, url, cancellationToken) is not JsonObject package)
        {
            return null;
        }

        foreach (var property in new[] { "download_url", "shasums_url", "shasums_signature_url" })
        {
            if (GetString(package, property) is { } relative && Uri.TryCreate(url, relative, out var absolute))
            {
                package[property] = absolute.AbsoluteUri;
            }
        }

        return package;
    }

    /// <summary>
    /// Downloads a file to a temporary file: a module archive or a provider's package, checksums or
    /// signature. The mirror's credentials are only sent to the mirror's own host.
    /// </summary>
    /// <returns>The file, or null if it can't be downloaded.</returns>
    public virtual async Task<ArtifactFileContent> DownloadAsync(Feed feed, MirrorOptions mirror, Uri url, long maxBytes, CancellationToken cancellationToken)
    {
        try
        {
            var sameHost = string.Equals(url.Authority, mirror.PackageSource.Authority, StringComparison.OrdinalIgnoreCase);
            using var client = _clients.CreateHttpClient(mirror, feed.Id, authenticate: sameHost);
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                UpstreamListingCache.ReportFailure(response);
                LogUpstreamFailed(url.AbsoluteUri, (int)response.StatusCode);
                return null;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            return await ArtifactFileContent.ReadAsync(stream, maxBytes, cancellationToken);
        }
        catch (Exception e) when (e is HttpRequestException or ArtifactFileTooLargeException
            || (e is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            UpstreamListingCache.ReportFailure();
            LogRequestFailed(e, url.AbsoluteUri);
            return null;
        }
    }

    private async Task<IReadOnlyList<TerraformVersionInfo>> ListAsync(
        Feed feed,
        string service,
        string path,
        Func<JsonObject, MirrorOptions, IReadOnlyList<TerraformVersionInfo>> read,
        CancellationToken cancellationToken)
    {
        var mirrors = _feedSettings.GetMirrorOptions(feed);
        if (mirrors.Count == 0)
        {
            return [];
        }

        async Task<IReadOnlyList<TerraformVersionInfo>> ListFromMirrorsAsync(CancellationToken token)
        {
            foreach (var mirror in mirrors)
            {
                var serviceUrl = await DiscoverAsync(feed, mirror, service, token);
                if (serviceUrl != null
                    && await TryReadJsonAsync(feed, mirror, new Uri(serviceUrl, path), token) is JsonObject answer
                    && read(answer, mirror) is { Count: > 0 } versions)
                {
                    return versions;
                }
            }

            return [];
        }

        var cacheDuration = _feedSettings.GetUpstreamListingCacheDuration(feed);
        if (cacheDuration <= TimeSpan.Zero)
        {
            return await ListFromMirrorsAsync(cancellationToken);
        }

        // Saving a feed (including its mirrors) updates UpdatedAtUtc, which invalidates its entries.
        var key = ("terraform-versions", feed.Id, feed.UpdatedAtUtc.Ticks, service, path.ToLowerInvariant());

        return await _cache.GetOrListAsync(key, cacheDuration, ListFromMirrorsAsync, cancellationToken);
    }

    /// <summary>
    /// The URL of a service of a mirror, from its discovery document, cached for the feed's upstream
    /// index cache duration.
    /// </summary>
    /// <returns>The URL, ending with a slash, or null if the mirror doesn't offer the service.</returns>
    private async Task<Uri> DiscoverAsync(Feed feed, MirrorOptions mirror, string service, CancellationToken cancellationToken)
    {
        var source = mirror.PackageSource.AbsoluteUri.TrimEnd('/') + "/";
        var discoveryUrl = new Uri(new Uri(source), DiscoveryPath);

        async Task<IReadOnlyList<KeyValuePair<string, Uri>>> ReadAsync(CancellationToken token)
        {
            if (await TryReadJsonAsync(feed, mirror, discoveryUrl, token) is not JsonObject document)
            {
                return [];
            }

            return document
                .Select(p => (p.Key, Url: GetString(document, p.Key)))
                .Where(p => p.Url != null && Uri.TryCreate(discoveryUrl, p.Url, out _))
                .Select(p => KeyValuePair.Create(p.Key, new Uri(discoveryUrl, p.Url.EndsWith('/') ? p.Url : p.Url + "/")))
                .ToList();
        }

        var cacheDuration = _feedSettings.GetUpstreamIndexCacheDuration(feed);
        var services = cacheDuration <= TimeSpan.Zero
            ? await ReadAsync(cancellationToken)
            : await _cache.GetOrListAsync(("terraform-discovery", feed.Id, feed.UpdatedAtUtc.Ticks, source), cacheDuration, ReadAsync, cancellationToken);

        return services.FirstOrDefault(s => s.Key == service).Value;
    }

    private static IReadOnlyList<TerraformVersionInfo> ReadModuleVersions(JsonObject answer, MirrorOptions mirror)
    {
        return (answer["modules"] as JsonArray)?
            .OfType<JsonObject>()
            .FirstOrDefault()?["versions"] is JsonArray versions
            ? versions
                .OfType<JsonObject>()
                .Select(v => GetString(v, "version"))
                .Where(TerraformNames.IsValidVersion)
                .Select(v => new TerraformVersionInfo { Version = v, Mirror = mirror })
                .ToList()
            : [];
    }

    private static IReadOnlyList<TerraformVersionInfo> ReadProviderVersions(JsonObject answer, MirrorOptions mirror)
    {
        if (answer["versions"] is not JsonArray versions)
        {
            return [];
        }

        return versions
            .OfType<JsonObject>()
            .Where(v => TerraformNames.IsValidVersion(GetString(v, "version")))
            .Select(v => new TerraformVersionInfo
            {
                Version = GetString(v, "version"),
                Protocols = (v["protocols"] as JsonArray)?.Select(p => GetString(p)).Where(p => p != null).ToList() ?? [],
                Platforms = (v["platforms"] as JsonArray)?
                    .OfType<JsonObject>()
                    .Select(p => new TerraformPlatform { Os = GetString(p, "os"), Arch = GetString(p, "arch") })
                    .Where(p => TerraformNames.IsValidPlatformPart(p.Os) && TerraformNames.IsValidPlatformPart(p.Arch))
                    .ToList() ?? [],
                Mirror = mirror,
            })
            .ToList();
    }

    /// <summary>
    /// Reads a JSON answer of a mirror.
    /// </summary>
    /// <returns>The JSON, or null if the mirror does not have it, is down, or answers with something else.</returns>
    private async Task<JsonNode> TryReadJsonAsync(Feed feed, MirrorOptions mirror, Uri url, CancellationToken cancellationToken)
    {
        try
        {
            var sameHost = string.Equals(url.Authority, mirror.PackageSource.Authority, StringComparison.OrdinalIgnoreCase);
            using var client = _clients.CreateHttpClient(mirror, feed.Id, authenticate: sameHost);
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
            {
                return null;
            }

            if (!response.IsSuccessStatusCode)
            {
                UpstreamListingCache.ReportFailure(response);
                LogUpstreamFailed(url.AbsoluteUri, (int)response.StatusCode);
                return null;
            }

            await using var content = await response.Content.ReadAsStreamAsync(cancellationToken);
            return await ReadJsonAsync(content, cancellationToken);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or InvalidDataException
            || (e is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            UpstreamListingCache.ReportFailure();
            // A mirror that is down or answers with something else is skipped, like a NuGet mirror.
            LogRequestFailed(e, url.AbsoluteUri);
            return null;
        }
    }

    private static async Task<JsonNode> ReadJsonAsync(Stream content, CancellationToken cancellationToken)
    {
        await using var limited = new LimitedReadStream(
            content,
            MaxJsonBytes,
            () => new InvalidDataException($"The answer is larger than {MaxJsonBytes / 1024 / 1024} MiB."));

        return await JsonNode.ParseAsync(limited, cancellationToken: cancellationToken);
    }

    private static string GetString(JsonObject item, string property)
    {
        return GetString(item?[property]);
    }

    private static string GetString(JsonNode node)
    {
        return node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
    }

    private static string Escape(string segment)
    {
        return Uri.EscapeDataString(segment);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Upstream answered {StatusCode} for {UpstreamUrl}")]
    private partial void LogUpstreamFailed(string upstreamUrl, int statusCode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to read {UpstreamUrl}")]
    private partial void LogRequestFailed(Exception exception, string upstreamUrl);
}
