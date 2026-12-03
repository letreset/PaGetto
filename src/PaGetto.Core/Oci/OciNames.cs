using System.Text.RegularExpressions;

namespace PaGetto.Core.Oci;

/// <summary>
/// The rules of the OCI Distribution Specification for repository names and tags. A repository
/// name is the part after the feed's slug: <c>team/app</c> in <c>/v2/internal/team/app/…</c>.
/// </summary>
public static partial class OciNames
{
    // The length of the database column of package names.
    private const int MaxRepositoryLength = 128;

    /// <summary>
    /// Whether a repository name is valid: lowercase path components of letters and digits joined
    /// by <c>.</c>, <c>_</c>, <c>__</c> or dashes, separated by <c>/</c>, short enough to be stored.
    /// </summary>
    public static bool IsValidRepository(string name)
    {
        return name != null
            && name.Length <= MaxRepositoryLength
            && RepositoryRegex().IsMatch(name);
    }

    /// <summary>
    /// Whether a tag is valid: up to 128 letters, digits, <c>_</c>, <c>.</c> and <c>-</c>, not
    /// starting with <c>.</c> or <c>-</c>.
    /// </summary>
    public static bool IsValidTag(string tag)
    {
        return tag != null && TagRegex().IsMatch(tag);
    }

    [GeneratedRegex(@"\A[a-z0-9]+(?:(?:\.|_|__|-+)[a-z0-9]+)*(?:/[a-z0-9]+(?:(?:\.|_|__|-+)[a-z0-9]+)*)*\z", RegexOptions.CultureInvariant)]
    private static partial Regex RepositoryRegex();

    [GeneratedRegex(@"\A[a-zA-Z0-9_][a-zA-Z0-9._-]{0,127}\z", RegexOptions.CultureInvariant)]
    private static partial Regex TagRegex();
}
