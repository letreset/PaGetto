using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace PaGetto.Core.Conda;

/// <summary>
/// The names of conda packages and of the subdirectories (platforms) of a channel.
/// </summary>
public static partial class CondaNames
{
    /// <summary>
    /// The longest package name accepted.
    /// </summary>
    public const int MaxNameLength = 128;

    /// <summary>
    /// The subdirectory of packages that run on every platform.
    /// </summary>
    public const string NoArch = "noarch";

    /// <summary>
    /// The subdirectories conda knows (its <c>KNOWN_SUBDIRS</c>). A channel serves an index for each,
    /// empty when it has no packages for that platform; conda needs one for <c>noarch</c>.
    /// </summary>
    public static IReadOnlySet<string> KnownSubdirs { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        NoArch,
        "emscripten-wasm32",
        "wasi-wasm32",
        "freebsd-64",
        "linux-32",
        "linux-64",
        "linux-aarch64",
        "linux-armv6l",
        "linux-armv7l",
        "linux-ppc64",
        "linux-ppc64le",
        "linux-riscv64",
        "linux-s390x",
        "osx-64",
        "osx-arm64",
        "win-32",
        "win-64",
        "win-arm64",
        "zos-z",
    };

    /// <summary>
    /// Whether a name is a valid package name: lowercase letters, digits, <c>_</c>, <c>.</c> and
    /// <c>-</c>, starting with a letter, digit or <c>_</c>. Conda-build lowercases names.
    /// </summary>
    public static bool IsValidName(string name)
    {
        return !string.IsNullOrEmpty(name) && name.Length <= MaxNameLength && NameRegex().IsMatch(name);
    }

    /// <summary>
    /// Whether a build string is valid: letters, digits, <c>_</c>, <c>.</c> and <c>+</c>.
    /// </summary>
    public static bool IsValidBuild(string build)
    {
        return !string.IsNullOrEmpty(build) && BuildRegex().IsMatch(build);
    }

    [GeneratedRegex(@"^[a-z0-9_][a-z0-9_.\-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex NameRegex();

    [GeneratedRegex(@"^[A-Za-z0-9_.+]+$", RegexOptions.CultureInvariant)]
    private static partial Regex BuildRegex();
}
