using System;
using System.Buffers;
using System.Text.RegularExpressions;

namespace PaGetto.Core.Conan;

/// <summary>
/// A Conan recipe reference without a revision: <c>name/version</c>, or
/// <c>name/version@user/channel</c>. In the paths of the REST API a reference is always four
/// segments, with <c>_</c> for a missing user and channel.
/// </summary>
public sealed partial class ConanReference
{
    /// <summary>
    /// What stands for a missing user or channel in paths and in search results.
    /// </summary>
    public const string Placeholder = "_";

    private ConanReference(string name, string version, string user, string channel)
    {
        Name = name;
        Version = version;
        User = user;
        Channel = channel;
    }

    public string Name { get; }

    public string Version { get; }

    /// <summary>
    /// The user, or null for a reference without one (the usual case in Conan 2).
    /// </summary>
    public string User { get; }

    /// <summary>
    /// The channel, or null when the reference has no user.
    /// </summary>
    public string Channel { get; }

    /// <summary>
    /// The name the recipe is stored under (see <see cref="GetPackageName"/>).
    /// </summary>
    public string PackageName => GetPackageName(Name, User, Channel);

    /// <summary>
    /// Creates a reference from the four segments of a path; <c>_</c> is a missing user or channel.
    /// </summary>
    /// <returns>False if a part breaks Conan's rules, or only one of user and channel is given.</returns>
    public static bool TryCreate(string name, string version, string user, string channel, out ConanReference reference)
    {
        reference = null;
        user = user == Placeholder ? null : user;
        channel = channel == Placeholder ? null : channel;

        if (!IsValidPart(name) || !IsValidVersion(version) || (user == null) != (channel == null))
        {
            return false;
        }

        if (user != null && (!IsValidPart(user) || !IsValidPart(channel)))
        {
            return false;
        }

        if (GetPackageName(name, user, channel).Length > MaxPackageNameLength)
        {
            return false;
        }

        reference = new ConanReference(name, version, user, channel);
        return true;
    }

    /// <summary>
    /// Parses <c>name/version</c> or <c>name/version@user/channel</c>, as search results have them.
    /// </summary>
    public static bool TryParse(string text, out ConanReference reference)
    {
        reference = null;
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        var at = text.IndexOf('@', StringComparison.Ordinal);
        var nameVersion = at < 0 ? text : text[..at];
        string user = null;
        string channel = null;
        if (at >= 0)
        {
            var userChannel = text[(at + 1)..].Split('/');
            if (userChannel.Length != 2)
            {
                return false;
            }

            user = userChannel[0];
            channel = userChannel[1];
        }

        var parts = nameVersion.Split('/');
        if (parts.Length != 2)
        {
            return false;
        }

        return TryCreate(parts[0], parts[1], user ?? Placeholder, channel ?? Placeholder, out reference);
    }

    /// <summary>
    /// The name a recipe is stored under: the name, with <c>@user:channel</c> after it when the
    /// reference has a user, lowercased. A <c>:</c> is a folder in storage.
    /// </summary>
    public static string GetPackageName(string name, string user, string channel)
    {
        ArgumentNullException.ThrowIfNull(name);

        return (user == null ? name : $"{name}@{user}:{channel}").ToLowerInvariant();
    }

    /// <summary>
    /// The reference of a stored recipe version as Conan shows it, from the name it is stored under:
    /// <c>zlib@user:channel</c> and <c>1.0</c> are <c>zlib/1.0@user/channel</c>.
    /// </summary>
    public static string FormatStored(string packageName, string version)
    {
        ArgumentNullException.ThrowIfNull(packageName);

        var at = packageName.IndexOf('@', StringComparison.Ordinal);
        return at < 0
            ? $"{packageName}/{version}"
            : $"{packageName[..at]}/{version}@{packageName[(at + 1)..].Replace(':', '/')}";
    }

    /// <summary>
    /// The reference in the four segments of the REST API's paths, e.g. <c>zlib/1.3.1/_/_</c>.
    /// </summary>
    public string ToPath()
    {
        return $"{Name}/{Version}/{User ?? Placeholder}/{Channel ?? Placeholder}";
    }

    /// <summary>
    /// The reference as search results have it, with <c>@_/_</c> for a missing user and channel.
    /// </summary>
    public string ToSearchResult()
    {
        return $"{Name}/{Version}@{User ?? Placeholder}/{Channel ?? Placeholder}";
    }

    /// <summary>
    /// The reference as Conan shows it: <c>name/version</c> or <c>name/version@user/channel</c>.
    /// </summary>
    public override string ToString()
    {
        return User == null ? $"{Name}/{Version}" : $"{Name}/{Version}@{User}/{Channel}";
    }

    /// <summary>
    /// Whether a recipe revision, package id or package revision is one this server stores: lowercase
    /// hex as Conan computes them (an MD5 or SHA-1, or a Git commit for <c>revision_mode = "scm"</c>).
    /// </summary>
    public static bool IsValidId(string id)
    {
        return id != null && IdRegex().IsMatch(id);
    }

    /// <summary>
    /// Whether a file path below a revision is one this server stores: <c>conanfile.py</c>,
    /// <c>conan_package.tgz</c>, or a metadata file such as <c>metadata/logs/build.log</c>.
    /// </summary>
    public static bool IsValidFilePath(string path)
    {
        if (string.IsNullOrEmpty(path) || path.Length > MaxFilePathLength)
        {
            return false;
        }

        foreach (var segment in path.Split('/'))
        {
            if (segment.Length == 0 || segment == "." || segment == ".." || segment.AsSpan().ContainsAny(InvalidPathChars))
            {
                return false;
            }
        }

        return true;
    }

    // The artifact name and version columns.
    private const int MaxPackageNameLength = 128;
    private const int MaxVersionLength = 128;

    // Room for "{rrev}/package/{package id}/{prev}/" before the path in the 256 characters of the
    // file name column.
    private const int MaxFilePathLength = 256 - 64 - 64 - 64 - 11;

    private static readonly SearchValues<char> InvalidPathChars = SearchValues.Create("\\:*?\"<>|%#");

    private static bool IsValidPart(string part)
    {
        return part != null && PartRegex().IsMatch(part);
    }

    private static bool IsValidVersion(string version)
    {
        return version != null && version.Length <= MaxVersionLength && VersionRegex().IsMatch(version);
    }

    // Conan's rule for names, users and channels (RecipeReference.validate_ref).
    [GeneratedRegex(@"^[a-zA-Z0-9_][a-zA-Z0-9_+.-]{1,100}$", RegexOptions.CultureInvariant)]
    private static partial Regex PartRegex();

    // The same, but a version may be a single character, such as "1".
    [GeneratedRegex(@"^[a-zA-Z0-9_][a-zA-Z0-9_+.-]{0,100}$", RegexOptions.CultureInvariant)]
    private static partial Regex VersionRegex();

    [GeneratedRegex(@"^[0-9a-f]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex IdRegex();
}
