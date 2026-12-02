using System;
using System.Collections.Concurrent;
using PaGetto.Core.Diagnostics;
using Microsoft.Extensions.Logging;

namespace PaGetto.Core.Upstream;

/// <summary>
/// Remembers which upstream hosts keep failing, so requests to them are skipped for a while instead
/// of each one waiting for its timeout. After <see cref="FailureThreshold"/> failures in a row a host
/// is skipped for <see cref="InitialBreak"/>. Then one request may try it again: a success makes the
/// host available, a failure skips it for twice as long, up to <see cref="MaxBreak"/>.
/// The state is per host (scheme, host and port), shared by every feed and mirror that uses it.
/// </summary>
public partial class UpstreamCircuitBreaker
{
    public const int FailureThreshold = 5;
    public static readonly TimeSpan InitialBreak = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan MaxBreak = TimeSpan.FromMinutes(5);

    private readonly ConcurrentDictionary<string, Circuit> _circuits = new(StringComparer.OrdinalIgnoreCase);
    private readonly TimeProvider _time;
    private readonly ILogger<UpstreamCircuitBreaker> _logger;

    public UpstreamCircuitBreaker(ILogger<UpstreamCircuitBreaker> logger)
        : this(TimeProvider.System, logger)
    {
    }

    internal UpstreamCircuitBreaker(TimeProvider time, ILogger<UpstreamCircuitBreaker> logger)
    {
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Whether a request to <paramref name="uri"/> may be sent. While a host is skipped, the first
    /// request after its break is let through to try it again, and the others are still skipped.
    /// </summary>
    public bool TryAcquire(Uri uri)
    {
        if (!_circuits.TryGetValue(GetKey(uri), out var circuit))
            return true;

        lock (circuit)
        {
            if (circuit.OpenUntil is not { } openUntil)
                return true;

            var now = _time.GetUtcNow();
            if (now < openUntil)
                return false;

            circuit.OpenUntil = now + circuit.BreakDuration;
            circuit.TrialInProgress = true;
            return true;
        }
    }

    public void RecordSuccess(Uri uri)
    {
        if (!_circuits.TryGetValue(GetKey(uri), out var circuit))
            return;

        bool wasOpen;
        lock (circuit)
        {
            wasOpen = circuit.OpenUntil != null;
            circuit.ConsecutiveFailures = 0;
            circuit.OpenUntil = null;
            circuit.TrialInProgress = false;
            circuit.BreakDuration = InitialBreak;
        }

        if (wasOpen)
        {
            PaGettoMetrics.RecordUpstreamUnavailable(uri.Host, unavailable: false);
            LogAvailableAgain(uri.Host);
        }
    }

    public void RecordFailure(Uri uri)
    {
        var circuit = _circuits.GetOrAdd(GetKey(uri), _ => new Circuit());

        TimeSpan? opened = null;
        var reopened = false;
        int failures;
        lock (circuit)
        {
            circuit.ConsecutiveFailures++;
            failures = circuit.ConsecutiveFailures;

            if (circuit.TrialInProgress)
            {
                // The request that tried the host again failed: skip it for longer.
                circuit.TrialInProgress = false;
                circuit.BreakDuration = TimeSpan.FromTicks(Math.Min(circuit.BreakDuration.Ticks * 2, MaxBreak.Ticks));
                circuit.OpenUntil = _time.GetUtcNow() + circuit.BreakDuration;
                opened = circuit.BreakDuration;
                reopened = true;
            }
            else if (circuit.OpenUntil == null && failures >= FailureThreshold)
            {
                circuit.BreakDuration = InitialBreak;
                circuit.OpenUntil = _time.GetUtcNow() + InitialBreak;
                opened = InitialBreak;
            }
        }

        if (opened is not { } duration)
            return;

        if (reopened)
        {
            LogStillUnavailable(uri.Host, duration.TotalSeconds);
        }
        else
        {
            PaGettoMetrics.RecordUpstreamUnavailable(uri.Host, unavailable: true);
            LogUnavailable(uri.Host, failures, duration.TotalSeconds);
        }
    }

    private static string GetKey(Uri uri)
    {
        return uri.GetLeftPart(UriPartial.Authority);
    }

    private sealed class Circuit
    {
        public int ConsecutiveFailures { get; set; }

        /// <summary>Until when requests are skipped, or null while the host is available.</summary>
        public DateTimeOffset? OpenUntil { get; set; }

        public TimeSpan BreakDuration { get; set; } = InitialBreak;

        /// <summary>Whether a request is trying the host again after a break.</summary>
        public bool TrialInProgress { get; set; }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Upstream {Host} failed {Failures} times in a row; requests to it are skipped for {BreakSeconds} seconds.")]
    private partial void LogUnavailable(string host, int failures, double breakSeconds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Upstream {Host} still fails; requests to it are skipped for {BreakSeconds} seconds.")]
    private partial void LogStillUnavailable(string host, double breakSeconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "Upstream {Host} answers again.")]
    private partial void LogAvailableAgain(string host);
}
