using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace PaGetto.Core.Conda;

/// <summary>
/// A version of a conda package, in conda's <c>VersionOrder</c>: an optional epoch before <c>!</c>,
/// the version, and an optional local version after <c>+</c>, each split at <c>.</c> and <c>_</c>
/// into components, and each component into runs of digits and of other characters. Numbers are
/// compared as numbers, other runs as text, and text sorts before numbers, so <c>1.0rc1</c> is older
/// than <c>1.0</c>. <c>dev</c> sorts before any other text and <c>post</c> after any number. Missing
/// components count as zero, so <c>1.1</c> and <c>1.1.0</c> are equal. Case is ignored.
/// See: https://github.com/conda/conda/blob/main/conda/models/version.py
/// </summary>
public sealed partial class CondaVersion : IComparable<CondaVersion>
{
    /// <summary>
    /// The longest version accepted. It matches the database column.
    /// </summary>
    public const int MaxLength = 128;

    // The text runs that make a version a prerelease. Conda has no prereleases of its own; these
    // are the usual markers of Python and other upstream versions.
    private static readonly HashSet<string> PrereleaseMarkers = ["dev", "a", "alpha", "b", "beta", "c", "rc", "pre", "preview"];

    private readonly Part[][] _version;
    private readonly Part[][] _local;

    private CondaVersion(string text, Part[][] version, Part[][] local, bool isPrerelease)
    {
        Text = text;
        _version = version;
        _local = local;
        IsPrerelease = isPrerelease;
    }

    /// <summary>
    /// The version as written, which names the package's files.
    /// </summary>
    public string Text { get; }

    /// <summary>
    /// Whether the version has a prerelease marker such as <c>rc</c>, <c>a</c> or <c>dev</c>.
    /// </summary>
    public bool IsPrerelease { get; }

    /// <summary>
    /// Compares version strings in conda's order. Strings that are not versions come first, in ordinal order.
    /// </summary>
    public static IComparer<string> StringComparer { get; } = Comparer<string>.Create(CompareStrings);

    public static CondaVersion Parse(string text)
    {
        return TryParse(text, out var version) ? version : throw new FormatException($"'{text}' is not a conda version.");
    }

    public static bool TryParse(string text, out CondaVersion version)
    {
        version = null;
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxLength)
        {
            return false;
        }

        var normalized = text.Trim().ToLowerInvariant();
        if (!VersionRegex().IsMatch(normalized))
        {
            // Dashes are allowed when there are no underscores, which they then stand for.
            if (!normalized.Contains('-') || normalized.Contains('_'))
            {
                return false;
            }

            normalized = normalized.Replace('-', '_');
            if (!VersionRegex().IsMatch(normalized))
            {
                return false;
            }
        }

        var epochParts = normalized.Split('!');
        if (epochParts.Length > 2 || (epochParts.Length == 2 && !epochParts[0].All(char.IsAsciiDigit)) || epochParts[0].Length == 0)
        {
            return false;
        }

        var epoch = epochParts.Length == 2 ? epochParts[0] : "0";
        var localParts = epochParts[^1].Split('+');
        if (localParts.Length > 2 || localParts[0].Length == 0)
        {
            return false;
        }

        var main = localParts[0];
        List<string> components;
        if (main[^1] == '_')
        {
            // A trailing underscore stays with the last component (openssl-like versions such as 1.0.1_).
            components = main[..^1].Replace('_', '.').Split('.').ToList();
            components[^1] += "_";
        }
        else
        {
            components = main.Replace('_', '.').Split('.').ToList();
        }

        components.Insert(0, epoch);
        var localComponents = localParts.Length == 2 ? localParts[1].Replace('_', '.').Split('.') : [];

        if (!TrySplit(components, out var versionParts) || !TrySplit(localComponents, out var localPartsSplit))
        {
            return false;
        }

        var isPrerelease = versionParts.Skip(1).SelectMany(c => c).Any(p => p.Kind == PartKind.Text && PrereleaseMarkers.Contains(p.Text.ToLowerInvariant()));

        version = new CondaVersion(text.Trim(), versionParts, localPartsSplit, isPrerelease);
        return true;
    }

    public int CompareTo(CondaVersion other)
    {
        if (other == null)
        {
            return 1;
        }

        var result = Compare(_version, other._version);
        return result != 0 ? result : Compare(_local, other._local);
    }

    public override string ToString()
    {
        return Text;
    }

    private static bool TrySplit(IReadOnlyList<string> components, out Part[][] parts)
    {
        parts = new Part[components.Count][];
        for (var i = 0; i < components.Count; i++)
        {
            var runs = RunRegex().Matches(components[i]);
            if (runs.Count == 0)
            {
                return false;
            }

            var component = new List<Part>();

            // A component starts with a number, so numbers and text stay in phase.
            if (!char.IsAsciiDigit(components[i][0]))
            {
                component.Add(Part.Zero);
            }

            foreach (Match run in runs)
            {
                component.Add(Part.FromRun(run.Value));
            }

            parts[i] = component.ToArray();
        }

        return true;
    }

    private static int Compare(Part[][] x, Part[][] y)
    {
        for (var i = 0; i < Math.Max(x.Length, y.Length); i++)
        {
            var a = i < x.Length ? x[i] : [];
            var b = i < y.Length ? y[i] : [];
            for (var j = 0; j < Math.Max(a.Length, b.Length); j++)
            {
                var result = (j < a.Length ? a[j] : Part.Zero).CompareTo(j < b.Length ? b[j] : Part.Zero);
                if (result != 0)
                {
                    return result;
                }
            }
        }

        return 0;
    }

    private static int CompareStrings(string x, string y)
    {
        var xValid = TryParse(x, out var xVersion);
        var yValid = TryParse(y, out var yVersion);

        if (xValid && yValid)
        {
            var result = xVersion.CompareTo(yVersion);
            return result != 0 ? result : string.CompareOrdinal(x, y);
        }

        if (xValid != yValid)
        {
            return xValid ? 1 : -1;
        }

        return string.CompareOrdinal(x, y);
    }

    [GeneratedRegex(@"^[*.+!_0-9a-z]+$", RegexOptions.CultureInvariant)]
    private static partial Regex VersionRegex();

    [GeneratedRegex(@"[0-9]+|\*+|[^0-9*]+", RegexOptions.CultureInvariant)]
    private static partial Regex RunRegex();

    private enum PartKind
    {
        // Text sorts before numbers, and numbers before post.
        Text,
        Number,
        Post,
    }

    private readonly record struct Part(PartKind Kind, string Text) : IComparable<Part>
    {
        public static Part Zero { get; } = new(PartKind.Number, "0");

        public static Part FromRun(string run)
        {
            if (char.IsAsciiDigit(run[0]))
            {
                var trimmed = run.TrimStart('0');
                return new Part(PartKind.Number, trimmed.Length == 0 ? "0" : trimmed);
            }

            return run switch
            {
                "post" => new Part(PartKind.Post, run),

                // Upper case sorts dev before every other text, which is lower case, except '*'.
                "dev" => new Part(PartKind.Text, "DEV"),
                _ => new Part(PartKind.Text, run),
            };
        }

        public int CompareTo(Part other)
        {
            if (Kind != other.Kind)
            {
                return Kind.CompareTo(other.Kind);
            }

            if (Kind == PartKind.Number && Text.Length != other.Text.Length)
            {
                // Without leading zeros, a longer number is a larger one.
                return Text.Length.CompareTo(other.Text.Length);
            }

            return string.CompareOrdinal(Text, other.Text);
        }
    }
}
