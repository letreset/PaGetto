using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using PaGetto.Core.Configuration;
using PaGetto.Core.Entities;
using PaGetto.Core.Feeds;
using PaGetto.Core.Upstream.Clients;
using PaGetto.Protocol;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace PaGetto.Core.Upstream;

public partial class UpstreamClientFactory : IUpstreamClientFactory
{
    private readonly IFeedSettingsResolver _feedSettings;
    private readonly DisabledUpstreamClient _disabled;
    private readonly UpstreamListingCache _listingCache;
    private readonly UpstreamCircuitBreaker _circuitBreaker;
    private readonly ILoggerFactory _loggerFactory;
    // Allows tests to route upstream requests to an in-memory server. This is deliberately a handler
    // rather than an HttpClient: the app registers a shared HttpClient singleton, and injecting that
    // one would skip the per-feed authentication headers and timeout applied in CreateHttpClient.
    private readonly HttpMessageHandler _handlerOverride;

    public UpstreamClientFactory(
        IFeedSettingsResolver feedSettings,
        DisabledUpstreamClient disabled,
        UpstreamListingCache listingCache,
        UpstreamCircuitBreaker circuitBreaker,
        ILoggerFactory loggerFactory,
        HttpMessageHandler handlerOverride = null)
    {
        _feedSettings = feedSettings ?? throw new ArgumentNullException(nameof(feedSettings));
        _disabled = disabled ?? throw new ArgumentNullException(nameof(disabled));
        _listingCache = listingCache ?? throw new ArgumentNullException(nameof(listingCache));
        _circuitBreaker = circuitBreaker ?? throw new ArgumentNullException(nameof(circuitBreaker));
        _loggerFactory = loggerFactory ?? throw new ArgumentNullException(nameof(loggerFactory));
        _handlerOverride = handlerOverride;
    }

    public IUpstreamClient CreateForFeed(Feed feed)
    {
        var mirrors = _feedSettings.GetMirrorOptions(feed);

        if (mirrors.Count == 0)
            return _disabled;

        var upstream = CreateForMirrors(mirrors, feed.Id, _feedSettings.GetMaxPackageSizeBytes(feed));

        // The combined listing of all mirrors is cached, so one lookup serves a whole request.
        var cacheDuration = _feedSettings.GetUpstreamListingCacheDuration(feed);
        if (cacheDuration <= TimeSpan.Zero)
            return upstream;

        return new CachingUpstreamClient(upstream, _listingCache, feed, cacheDuration);
    }

    public HttpClient CreateHttpClient(MirrorOptions mirror, Guid feedId, bool authenticate)
    {
        return CreateHttpClient(mirror, feedId, _loggerFactory.CreateLogger<UpstreamClientFactory>(), authenticate);
    }

    private IUpstreamClient CreateForMirrors(IReadOnlyList<MirrorOptions> mirrors, Guid feedId, long maxPackageBytes)
    {
        // A single upstream is used directly, exactly as before multiple mirrors existed.
        if (mirrors.Count == 1)
            return CreateForMirror(mirrors[0], feedId, maxPackageBytes);

        var upstreams = mirrors.Select(m => CreateForMirror(m, feedId, maxPackageBytes)).ToList();
        return new FallbackUpstreamClient(upstreams, _loggerFactory.CreateLogger<FallbackUpstreamClient>());
    }

    private IUpstreamClient CreateForMirror(MirrorOptions mirrorOptions, Guid feedId, long maxPackageBytes)
    {
        if (mirrorOptions.Legacy)
        {
            var snapshot = new StaticOptionsSnapshot<MirrorOptions>(mirrorOptions);
            return new V2UpstreamClient(snapshot, _loggerFactory.CreateLogger<V2UpstreamClient>(), maxPackageBytes);
        }

        var logger = _loggerFactory.CreateLogger<UpstreamClientFactory>();
        var httpClient = CreateHttpClient(mirrorOptions, feedId, logger);
        var clientFactory = new NuGetClientFactory(httpClient, mirrorOptions.PackageSource.ToString());
        var nugetClient = new NuGetClient(clientFactory);
        return new V3UpstreamClient(nugetClient, _loggerFactory.CreateLogger<V3UpstreamClient>(), maxPackageBytes);
    }

    // Headers that must never be forwarded to upstream feeds regardless of what is stored in the DB.
    // Mirrors the blocklist enforced on the write path in FeedSettings.cshtml.cs.
    private static readonly HashSet<string> _blockedHeaderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Authorization", "Cookie", "Host", "Content-Length", "Transfer-Encoding",
        "Connection", "Upgrade", "Proxy-Authorization", "Set-Cookie"
    };

    // One connection pool for every upstream request. Callers create and dispose an HttpClient per
    // request, with that mirror's timeout and headers; the clients share this handler, so its
    // connections are reused instead of being opened, and left in TIME_WAIT, for every request.
    // Connections are renewed now and then so DNS changes of an upstream are picked up. Cookies are
    // off: a shared cookie container would carry one feed's upstream session to another feed.
    private static readonly SocketsHttpHandler _sharedHandler = new()
    {
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        UseCookies = false,
    };

    private HttpClient CreateHttpClient(MirrorOptions options, Guid feedId, ILogger logger, bool authenticate = true)
    {
        // Without a timeout of its own a mirror keeps HttpClient's default one.
        var timeout = options.PackageDownloadTimeoutSeconds > 0
            ? TimeSpan.FromSeconds(options.PackageDownloadTimeoutSeconds)
            : TimeSpan.FromSeconds(100);

        // The handler retries, skips unavailable hosts and applies the timeout. It is not disposed
        // with the client, since disposing it would dispose the shared handler.
        var handler = new UpstreamResilienceHandler(
            _handlerOverride ?? _sharedHandler,
            _circuitBreaker,
            options.MaxRetries,
            timeout,
            _loggerFactory.CreateLogger<UpstreamResilienceHandler>());
        var client = new HttpClient(handler, disposeHandler: false)
        {
            // A little longer than the handler's timeout, which fires first; this one still bounds
            // reading a response body that HttpClient buffers after the handler has returned.
            Timeout = timeout + TimeSpan.FromSeconds(1),
        };

        if (authenticate && options.Authentication is { } auth)
        {
            switch (auth.Type)
            {
                case MirrorAuthenticationType.Basic:
                    var credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{auth.Username}:{auth.Password}"));
                    client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", credentials);
                    break;

                case MirrorAuthenticationType.Bearer:
                    client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.Token);
                    break;

                case MirrorAuthenticationType.Custom:
                    if (auth.CustomHeaders != null)
                    {
                        foreach (var (header, value) in auth.CustomHeaders)
                        {
                            if (_blockedHeaderNames.Contains(header))
                            {
                                LogBlockedHeaderSkipped(logger, header, feedId, options.PackageSource);
                                continue;
                            }
                            client.DefaultRequestHeaders.Add(header, value);
                        }
                    }
                    break;
            }
        }

        return client;
    }

    private sealed class StaticOptionsSnapshot<T> : IOptionsSnapshot<T> where T : class
    {
        public StaticOptionsSnapshot(T value)
        {
            Value = value;
        }

        public T Value { get; }

        public T Get(string name) => Value;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Skipping blocked header '{HeaderName}' from the custom headers of feed {FeedId} mirror {PackageSource}.")]
    private static partial void LogBlockedHeaderSkipped(ILogger logger, string headerName, Guid feedId, Uri packageSource);
}
