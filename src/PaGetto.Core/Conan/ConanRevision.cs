using System;
using System.Globalization;

namespace PaGetto.Core.Conan;

/// <summary>
/// A recipe or package revision with the time it was created, as the REST API lists them.
/// </summary>
public sealed class ConanRevision
{
    // The format of ConanCenter (Artifactory), which Conan reads with dateutil's isoparse.
    private const string TimeFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'+0000'";

    public ConanRevision(string revision, DateTime timeUtc)
    {
        Revision = revision ?? throw new ArgumentNullException(nameof(revision));
        TimeUtc = DateTime.SpecifyKind(timeUtc, DateTimeKind.Utc);
    }

    public string Revision { get; }

    public DateTime TimeUtc { get; }

    /// <summary>
    /// The time as the REST API writes it, e.g. <c>2025-12-09T12:51:39.337+0000</c>.
    /// </summary>
    public string FormattedTime => TimeUtc.ToString(TimeFormat, CultureInfo.InvariantCulture);

    /// <summary>
    /// Reads a time of the REST API, such as <c>2025-12-09T12:51:39.337+0000</c> or
    /// <c>2025-12-09T12:51:39Z</c>.
    /// </summary>
    /// <returns>The time in UTC, or null if it can't be read.</returns>
    public static DateTime? ParseTime(string time)
    {
        if (string.IsNullOrEmpty(time))
        {
            return null;
        }

        // "+0000" is not an offset .NET reads; "+00:00" is.
        if (time.Length > 5 && (time[^5] == '+' || time[^5] == '-') && char.IsAsciiDigit(time[^1]) && time[^3] != ':')
        {
            time = time[..^2] + ":" + time[^2..];
        }

        return DateTimeOffset.TryParse(time, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
            ? parsed.UtcDateTime
            : null;
    }
}
