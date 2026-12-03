using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using PaGetto.Core.Artifacts;
using PaGetto.Core.Configuration;
using PaGetto.Core.Entities;
using PaGetto.Core.Feeds;
using PaGetto.Core.Upstream;

namespace PaGetto.Core.Oci;

/// <summary>
/// Reads manifests and blobs from the mirrors of an OCI feed, which are registries such as Docker
/// Hub or <c>ghcr.io</c>. The mirrors are tried in order. A mirror's URL may have a path, which is
/// put before the repository name (<c>https://ghcr.io/my-org</c>); Docker Hub's official images are
/// below <c>library/</c>, which is added to a name without a slash. Registries answer 401 with a
/// Bearer challenge that names their token service; the client gets a token there, with the
/// mirror's Basic credentials if it has any, and keeps it in the <see cref="OciUpstreamTokenCache"/>.
/// </summary>
public partial class OciUpstreamClient
{
    private static readonly HashSet<string> DockerHubHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "docker.io",
        "index.docker.io",
        "registry-1.docker.io",
        "registry.hub.docker.com",
    };

    private readonly IFeedSettingsResolver _feedSettings;
    private readonly IUpstreamClientFactory _clients;
    private readonly UpstreamListingCache _cache;
    private readonly OciUpstreamTokenCache _tokens;
    private readonly ILogger<OciUpstreamClient> _logger;

    public OciUpstreamClient(
        IFeedSettingsResolver feedSettings,
        IUpstreamClientFactory clients,
        UpstreamListingCache cache,
        OciUpstreamTokenCache tokens,
        ILogger<OciUpstreamClient> logger)
    {
        _feedSettings = feedSettings ?? throw new ArgumentNullException(nameof(feedSettings));
        _clients = clients ?? throw new ArgumentNullException(nameof(clients));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _tokens = tokens ?? throw new ArgumentNullException(nameof(tokens));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Whether the feed has mirrors to read from.
    /// </summary>
    public virtual bool HasMirrors(Feed feed)
    {
        return _feedSettings.GetMirrorOptions(feed).Count > 0;
    }

    /// <summary>
    /// The digest a tag points at on the first mirror that has the tag. The answer is cached for
    /// the feed's upstream listing cache duration, so a tag is checked upstream at most that often.
    /// </summary>
    /// <returns>The mirror and the digest, or null if no mirror has the tag.</returns>
    public virtual async Task<OciUpstreamManifest> ResolveTagOrNullAsync(Feed feed, string repository, string tag, CancellationToken cancellationToken)
    {
        var mirrors = _feedSettings.GetMirrorOptions(feed);
        if (mirrors.Count == 0)
        {
            return null;
        }

        var cacheDuration = _feedSettings.GetUpstreamListingCacheDuration(feed);
        if (cacheDuration <= TimeSpan.Zero)
        {
            return (await ResolveTagAsync(mirrors, feed.Id, repository, tag, cancellationToken)).FirstOrDefault();
        }

        // Saving a feed (including its mirrors) updates UpdatedAtUtc, which invalidates its entries.
        var key = ("oci-tag", feed.Id, feed.UpdatedAtUtc.Ticks, repository, tag);
        var resolved = await _cache.GetOrListAsync(
            key,
            cacheDuration,
            token => ResolveTagAsync(mirrors, feed.Id, repository, tag, token),
            cancellationToken);

        return resolved.FirstOrDefault();
    }

    /// <summary>
    /// Downloads a manifest by its digest, from <paramref name="preferred"/> first and then from
    /// the other mirrors, and checks the digest.
    /// </summary>
    /// <returns>The manifest, or null if no mirror has it.</returns>
    public virtual async Task<OciUpstreamManifest> GetManifestOrNullAsync(Feed feed, MirrorOptions preferred, string repository, string digest, CancellationToken cancellationToken)
    {
        foreach (var mirror in GetMirrors(feed, preferred))
        {
            var (baseUrl, name) = GetLocation(mirror.PackageSource, repository);
            var url = $"{baseUrl}/v2/{name}/manifests/{digest}";

            var manifest = await TrySendAsync(mirror, feed.Id, HttpMethod.Get, url, name, async response =>
            {
                if (!response.IsSuccessStatusCode)
                {
                    UpstreamListingCache.ReportFailure(response);
                    LogUpstreamFailed(url, (int)response.StatusCode);
                    return null;
                }

                var content = await ReadLimitedAsync(response, OciRegistryService.MaxManifestBytes, cancellationToken);
                if (content == null || OciDigest.Compute(content) != digest)
                {
                    LogDigestMismatch(url);
                    return null;
                }

                return new OciUpstreamManifest
                {
                    Mirror = mirror,
                    Digest = digest,
                    MediaType = response.Content.Headers.ContentType?.MediaType,
                    Content = content,
                };
            }, cancellationToken);

            if (manifest != null)
            {
                return manifest;
            }
        }

        return null;
    }

    /// <summary>
    /// Downloads a blob to a temporary file from the first mirror that has it, and checks its digest.
    /// </summary>
    /// <returns>The blob, or null if no mirror has it or it is larger than <paramref name="maxBytes"/>.</returns>
    internal virtual async Task<OciTempFile> DownloadBlobOrNullAsync(Feed feed, string repository, string digest, long maxBytes, CancellationToken cancellationToken)
    {
        foreach (var mirror in GetMirrors(feed, preferred: null))
        {
            var (baseUrl, name) = GetLocation(mirror.PackageSource, repository);
            var url = $"{baseUrl}/v2/{name}/blobs/{digest}";

            var blob = await TrySendAsync(mirror, feed.Id, HttpMethod.Get, url, name, async response =>
            {
                if (!response.IsSuccessStatusCode)
                {
                    UpstreamListingCache.ReportFailure(response);
                    LogUpstreamFailed(url, (int)response.StatusCode);
                    return null;
                }

                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                var file = await OciTempFile.ReadAsync(stream, maxBytes, maxBytes, cancellationToken);
                if (file.Digest != digest)
                {
                    file.Dispose();
                    LogDigestMismatch(url);
                    return null;
                }

                return file;
            }, cancellationToken);

            if (blob != null)
            {
                return blob;
            }
        }

        return null;
    }

    /// <summary>
    /// The registry URL and the repository name of a mirror for a repository of the feed.
    /// </summary>
    public static (string BaseUrl, string Name) GetLocation(Uri source, string repository)
    {
        ArgumentNullException.ThrowIfNull(source);

        var isDockerHub = DockerHubHosts.Contains(source.Host);
        var authority = isDockerHub ? "registry-1.docker.io" : source.Authority;

        var prefix = source.AbsolutePath.Trim('/');
        if (prefix == "v2" || prefix.StartsWith("v2/", StringComparison.Ordinal))
        {
            prefix = prefix.Length > 2 ? prefix[3..] : string.Empty;
        }

        var name = prefix.Length > 0 ? $"{prefix}/{repository}" : repository;
        if (isDockerHub && !name.Contains('/', StringComparison.Ordinal))
        {
            name = "library/" + name;
        }

        return ($"{source.Scheme}://{authority}", name);
    }

    private async Task<IReadOnlyList<OciUpstreamManifest>> ResolveTagAsync(
        IReadOnlyList<MirrorOptions> mirrors,
        Guid feedId,
        string repository,
        string tag,
        CancellationToken cancellationToken)
    {
        foreach (var mirror in mirrors)
        {
            var (baseUrl, name) = GetLocation(mirror.PackageSource, repository);
            var url = $"{baseUrl}/v2/{name}/manifests/{tag}";

            // A HEAD doesn't count against the pull limits of Docker Hub, and tells the digest.
            var digest = await TrySendAsync(mirror, feedId, HttpMethod.Head, url, name, response =>
            {
                if (!response.IsSuccessStatusCode)
                {
                    UpstreamListingCache.ReportFailure(response);
                    return Task.FromResult<string>(null);
                }

                return Task.FromResult(response.Headers.TryGetValues("Docker-Content-Digest", out var values) ? values.FirstOrDefault() : null);
            }, cancellationToken);

            // A registry that doesn't name the digest of a HEAD answers it for a GET.
            if (digest == null)
            {
                digest = await TrySendAsync(mirror, feedId, HttpMethod.Get, url, name, async response =>
                {
                    if (!response.IsSuccessStatusCode)
                    {
                        return null;
                    }

                    var content = await ReadLimitedAsync(response, OciRegistryService.MaxManifestBytes, cancellationToken);
                    return content == null ? null : OciDigest.Compute(content);
                }, cancellationToken);
            }

            if (OciDigest.IsValid(digest))
            {
                return [new OciUpstreamManifest { Mirror = mirror, Digest = digest }];
            }
        }

        return [];
    }

    private IEnumerable<MirrorOptions> GetMirrors(Feed feed, MirrorOptions preferred)
    {
        var mirrors = _feedSettings.GetMirrorOptions(feed);
        if (preferred == null)
        {
            return mirrors;
        }

        return mirrors.Where(m => m.PackageSource == preferred.PackageSource)
            .Concat(mirrors.Where(m => m.PackageSource != preferred.PackageSource));
    }

    /// <summary>
    /// Sends a request to a mirror, answering a Bearer challenge with a token of the registry's
    /// token service, or a Basic challenge with the mirror's credentials, and passes the answer to
    /// <paramref name="read"/>, while the client that received it is still open.
    /// </summary>
    /// <returns>What <paramref name="read"/> returned, or default if the request failed.</returns>
    private async Task<T> TrySendAsync<T>(
        MirrorOptions mirror,
        Guid feedId,
        HttpMethod method,
        string url,
        string name,
        Func<HttpResponseMessage, Task<T>> read,
        CancellationToken cancellationToken)
    {
        var auth = mirror.Authentication;
        var basic = auth?.Type == MirrorAuthenticationType.Basic ? BasicHeader(auth) : null;

        try
        {
            // Basic credentials go to the token service, or answer a Basic challenge; the other
            // kinds of credentials are sent with every request.
            using var client = _clients.CreateHttpClient(mirror, feedId, authenticate: basic == null);
            var tokenKey = $"{mirror.PackageSource}|{auth?.Username}|repository:{name}:pull";
            var token = _tokens.GetOrNull(tokenKey);
            var sendBasic = false;

            for (var attempt = 0; ; attempt++)
            {
                using var request = new HttpRequestMessage(method, url);
                foreach (var mediaType in OciManifest.MediaTypes)
                {
                    request.Headers.Accept.ParseAdd(mediaType);
                }

                if (token != null)
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                }
                else if (sendBasic)
                {
                    request.Headers.Authorization = basic;
                }

                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                if (response.StatusCode == HttpStatusCode.Unauthorized && attempt == 0
                    && response.Headers.WwwAuthenticate.FirstOrDefault() is { } challenge)
                {
                    if (string.Equals(challenge.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase))
                    {
                        token = await GetTokenOrNullAsync(mirror, feedId, challenge.Parameter, name, basic, tokenKey, cancellationToken);
                        if (token != null)
                        {
                            continue;
                        }
                    }
                    else if (string.Equals(challenge.Scheme, "Basic", StringComparison.OrdinalIgnoreCase) && basic != null)
                    {
                        sendBasic = true;
                        continue;
                    }
                }

                return await read(response);
            }
        }
        catch (Exception e) when (e is HttpRequestException or ArtifactFileTooLargeException or IOException
            || (e is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            UpstreamListingCache.ReportFailure();
            LogRequestFailed(e, url);
            return default;
        }
    }

    /// <summary>
    /// Asks a registry's token service for a token to pull a repository.
    /// </summary>
    private async Task<string> GetTokenOrNullAsync(
        MirrorOptions mirror,
        Guid feedId,
        string challenge,
        string name,
        AuthenticationHeaderValue basic,
        string tokenKey,
        CancellationToken cancellationToken)
    {
        var parameters = ChallengeParameterRegex().Matches(challenge ?? string.Empty)
            .ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value, StringComparer.OrdinalIgnoreCase);
        if (!parameters.TryGetValue("realm", out var realm) || !Uri.TryCreate(realm, UriKind.Absolute, out var realmUri)
            || realmUri.Scheme is not ("https" or "http"))
        {
            return null;
        }

        var query = new List<string>();
        if (parameters.TryGetValue("service", out var service))
        {
            query.Add("service=" + Uri.EscapeDataString(service));
        }

        query.Add("scope=" + Uri.EscapeDataString(parameters.TryGetValue("scope", out var scope) ? scope : $"repository:{name}:pull"));
        var url = realm + (realm.Contains('?', StringComparison.Ordinal) ? "&" : "?") + string.Join('&', query);

        using var client = _clients.CreateHttpClient(mirror, feedId, authenticate: false);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = basic;

        using var response = await client.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            UpstreamListingCache.ReportFailure(response);
            LogUpstreamFailed(realm, (int)response.StatusCode);
            return null;
        }

        try
        {
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            var root = json.RootElement;
            var token = root.TryGetProperty("token", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()
                : root.TryGetProperty("access_token", out value) && value.ValueKind == JsonValueKind.String ? value.GetString()
                : null;
            if (string.IsNullOrEmpty(token))
            {
                return null;
            }

            var lifetime = root.TryGetProperty("expires_in", out var expires) && expires.TryGetInt32(out var seconds) ? seconds : 60;
            _tokens.Set(tokenKey, token, TimeSpan.FromSeconds(lifetime));
            return token;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static AuthenticationHeaderValue BasicHeader(MirrorAuthenticationOptions auth)
    {
        return new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{auth.Username}:{auth.Password}")));
    }

    private static async Task<byte[]> ReadLimitedAsync(HttpResponseMessage response, int maxBytes, CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentLength > maxBytes)
        {
            return null;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > maxBytes)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    [GeneratedRegex(@"(\w+)=""([^""]*)""", RegexOptions.CultureInvariant)]
    private static partial Regex ChallengeParameterRegex();

    [LoggerMessage(Level = LogLevel.Warning, Message = "The OCI mirror answered {StatusCode} for {Url}")]
    private partial void LogUpstreamFailed(string url, int statusCode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The content of {Url} from an OCI mirror does not match its digest")]
    private partial void LogDigestMismatch(string url);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The request to the OCI mirror {Url} failed")]
    private partial void LogRequestFailed(Exception exception, string url);
}
