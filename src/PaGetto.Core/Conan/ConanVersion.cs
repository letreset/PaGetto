using System;
using System.Collections.Generic;
using System.Linq;

namespace PaGetto.Core.Conan;

/// <summary>
/// The order of Conan versions, as Conan's <c>Version</c> class has it: the dot-separated items of
/// the main part, numbers as numbers and anything else as text, with trailing zeros ignored
/// (<c>1.2</c> is <c>1.2.0</c>); then a version with a prerelease (<c>1.0-pre</c>) before one
/// without; then the build metadata (<c>1.0+build</c>), a version without it first.
/// </summary>
public static class ConanVersion
{
    public static readonly IComparer<string> StringComparer = Comparer<string>.Create(Compare);

    /// <summary>
    /// Whether a version has a prerelease part: a <c>-</c> before any <c>+</c>.
    /// </summary>
    public static bool IsPrerelease(string version)
    {
        ArgumentNullException.ThrowIfNull(version);

        Split(version, out _, out var pre, out _);
        return pre != null;
    }

    public static int Compare(string x, string y)
    {
        if (ReferenceEquals(x, y))
        {
            return 0;
        }

        if (x == null)
        {
            return -1;
        }

        if (y == null)
        {
            return 1;
        }

        Split(x, out var xMain, out var xPre, out var xBuild);
        Split(y, out var yMain, out var yPre, out var yBuild);

        var result = CompareItems(xMain, yMain);
        if (result != 0)
        {
            return result;
        }

        // A prerelease comes before the release.
        if ((xPre == null) != (yPre == null))
        {
            return xPre == null ? 1 : -1;
        }

        if (xPre != null)
        {
            result = Compare(xPre, yPre);
            if (result != 0)
            {
                return result;
            }
        }

        if ((xBuild == null) != (yBuild == null))
        {
            return xBuild == null ? -1 : 1;
        }

        return xBuild == null ? 0 : Compare(xBuild, yBuild);
    }

    private static void Split(string version, out string main, out string pre, out string build)
    {
        build = null;
        pre = null;

        var plus = version.IndexOf('+', StringComparison.Ordinal);
        if (plus >= 0)
        {
            build = version[(plus + 1)..];
            version = version[..plus];
        }

        var dash = version.IndexOf('-', StringComparison.Ordinal);
        if (dash >= 0)
        {
            pre = version[(dash + 1)..];
            version = version[..dash];
        }

        main = version;
    }

    private static int CompareItems(string x, string y)
    {
        var xItems = NonZeroItems(x);
        var yItems = NonZeroItems(y);

        for (var i = 0; i < Math.Min(xItems.Count, yItems.Count); i++)
        {
            var result = CompareItem(xItems[i], yItems[i]);
            if (result != 0)
            {
                return result;
            }
        }

        return xItems.Count.CompareTo(yItems.Count);
    }

    // Conan ignores trailing zeros, so 1.2 and 1.2.0 are the same version.
    private static List<string> NonZeroItems(string main)
    {
        var items = main.Split('.').ToList();
        while (items.Count > 1 && IsZero(items[^1]))
        {
            items.RemoveAt(items.Count - 1);
        }

        return items;
    }

    private static bool IsZero(string item)
    {
        return item.Length > 0 && item.All(c => c == '0');
    }

    private static int CompareItem(string x, string y)
    {
        var xNumeric = IsNumber(x);
        var yNumeric = IsNumber(y);
        if (xNumeric && yNumeric)
        {
            var xNumber = x.TrimStart('0');
            var yNumber = y.TrimStart('0');
            return xNumber.Length != yNumber.Length
                ? xNumber.Length.CompareTo(yNumber.Length)
                : string.CompareOrdinal(xNumber, yNumber);
        }

        // Conan compares a number with text as text.
        return string.CompareOrdinal(x, y);
    }

    private static bool IsNumber(string item)
    {
        return item.Length > 0 && item.All(char.IsAsciiDigit);
    }
}
