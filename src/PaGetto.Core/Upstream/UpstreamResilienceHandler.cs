using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using PaGetto.Core.Diagnostics;
using Microsoft.Extensions.Logging;

namespace PaGetto.Core.Upstream;

/// <summary>
/// Sends the requests of a mirror's <see cref="HttpClient"/>: it retries GET and HEAD requests that
/// fail for a passing reason (a connection error, 408, 429 or a 5xx answer) with a growing delay or
/// the one <c>Retry-After</c> asks for, applies the mirror's timeout to all attempts together, and
/// skips hosts the <see cref="UpstreamCircuitBreaker"/> reports unavailable.
/// </summary>
public partial class UpstreamResilienceHandler : DelegatingHandler
{
    /// <summary>The delay before the first retry; it doubles for every further one.</summary>
    public static readonly TimeSpan DefaultBaseDelay = TimeSpan.FromMilliseconds(500);

    /// <summary>The longest <c>Retry-After</c> a request waits for. A longer one is not retried.</summary>
    public static readonly TimeSpan MaxRetryAfter = TimeSpan.FromSeconds(10);

    private readonly UpstreamCircuitBreaker _circuitBreaker;
    private readonly int _maxRetries;
    private readonly TimeSpan _timeout;
    private readonly TimeSpan _baseDelay;
    private readonly ILogger<UpstreamResilienceHandler> _logger;

    public UpstreamResilienceHandler(
        HttpMessageHandler innerHandler,
        UpstreamCircuitBreaker circuitBreaker,
        int maxRetries,
        TimeSpan timeout,
        ILogger<UpstreamResilienceHandler> logger)
        : this(innerHandler, circuitBreaker, maxRetries, timeout, DefaultBaseDelay, logger)
    {
    }

    internal UpstreamResilienceHandler(
        HttpMessageHandler innerHandler,
        UpstreamCircuitBreaker circuitBreaker,
        int maxRetries,
        TimeSpan timeout,
        TimeSpan baseDelay,
        ILogger<UpstreamResilienceHandler> logger)
        : base(innerHandler)
    {
        _circuitBreaker = circuitBreaker ?? throw new ArgumentNullException(nameof(circuitBreaker));
        _maxRetries = Math.Max(0, maxRetries);
        _timeout = timeout;
        _baseDelay = baseDelay;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri;
        if (!_circuitBreaker.TryAcquire(uri))
        {
            PaGettoMetrics.RecordUpstreamSkipped(uri.Host);
            throw new HttpRequestException($"Upstream {uri.Host} failed repeatedly and is skipped for a while.");
        }

        // The timeout is applied here rather than only by HttpClient, so a timeout can be told apart
        // from the caller's cancellation and counted as a failure of the host.
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(_timeout);

        var canRetry = (request.Method == HttpMethod.Get || request.Method == HttpMethod.Head) && request.Content == null;
        var sending = false;

        try
        {
            for (var attempt = 0; ; attempt++)
            {
                TimeSpan delay;
                sending = true;
                try
                {
                    var response = await base.SendAsync(request, timeoutSource.Token);
                    sending = false;

                    if (!IsTransient(response.StatusCode))
                    {
                        _circuitBreaker.RecordSuccess(uri);
                        return response;
                    }

                    _circuitBreaker.RecordFailure(uri);
                    if (!canRetry || attempt >= _maxRetries || !TryGetRetryDelay(response, attempt, out delay))
                        return response;

                    LogRetryingStatus(uri.Host, (int)response.StatusCode, attempt + 1, _maxRetries, delay.TotalMilliseconds);
                    response.Dispose();
                }
                catch (HttpRequestException e) when (!cancellationToken.IsCancellationRequested)
                {
                    sending = false;
                    _circuitBreaker.RecordFailure(uri);
                    if (!canRetry || attempt >= _maxRetries)
                        throw;

                    delay = GetBackoff(attempt);
                    LogRetryingError(e, uri.Host, attempt + 1, _maxRetries, delay.TotalMilliseconds);
                }

                PaGettoMetrics.RecordUpstreamRetry(uri.Host);
                await Task.Delay(delay, timeoutSource.Token);
            }
        }
        catch (OperationCanceledException) when (timeoutSource.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            // Only a request that was waiting for the host counts; a timeout during a retry delay
            // follows a failure that was counted already.
            if (sending)
                _circuitBreaker.RecordFailure(uri);

            throw new TaskCanceledException(
                $"The request to {uri.Host} timed out after {_timeout.TotalSeconds} seconds.",
                new TimeoutException());
        }
    }

    private static bool IsTransient(HttpStatusCode status)
    {
        return status is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests || (int)status >= 500;
    }

    private bool TryGetRetryDelay(HttpResponseMessage response, int attempt, out TimeSpan delay)
    {
        var retryAfter = response.Headers.RetryAfter;
        TimeSpan? requested = retryAfter?.Delta
            ?? (retryAfter?.Date is { } date ? date - DateTimeOffset.UtcNow : null);

        if (requested is not { } wait)
        {
            delay = GetBackoff(attempt);
            return true;
        }

        delay = wait < TimeSpan.Zero ? TimeSpan.Zero : wait;
        return delay <= MaxRetryAfter;
    }

    private TimeSpan GetBackoff(int attempt)
    {
        // 0.8 to 1.2 times the doubled delay, so clients that failed together don't retry together.
        var jitter = 0.8 + (Random.Shared.NextDouble() * 0.4);
        return _baseDelay * Math.Pow(2, attempt) * jitter;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Upstream {Host} answered {StatusCode}; retry {Attempt} of {MaxRetries} in {DelayMilliseconds} ms.")]
    private partial void LogRetryingStatus(string host, int statusCode, int attempt, int maxRetries, double delayMilliseconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "Request to upstream {Host} failed; retry {Attempt} of {MaxRetries} in {DelayMilliseconds} ms.")]
    private partial void LogRetryingError(Exception exception, string host, int attempt, int maxRetries, double delayMilliseconds);
}
