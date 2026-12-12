using System.Collections.Generic;

namespace PaGetto.Core.Conda;

/// <summary>
/// What a conda feed's indexes are built from, read from all of its stored versions at once and
/// cached in <see cref="Artifacts.ArtifactIndexCache"/>.
/// </summary>
public sealed class CondaFeedIndex
{
    /// <summary>
    /// The index of each subdir the feed has listed packages of (see <see cref="CondaRepodata.Write"/>).
    /// </summary>
    public IReadOnlyDictionary<string, byte[]> Subdirs { get; init; }

    /// <summary>
    /// The names with a version published to the feed rather than stored from a mirror: the
    /// mirrors' packages of these names are not served.
    /// </summary>
    public IReadOnlySet<string> PublishedNames { get; init; }

    /// <summary>
    /// The unlisted versions, as <c>name/version</c> in lower case: the mirrors' packages of these
    /// versions are not served either.
    /// </summary>
    public IReadOnlySet<string> UnlistedVersions { get; init; }

    /// <summary>
    /// A hash of all of the above, which identifies the indexes merged from it.
    /// </summary>
    public string Hash { get; init; }

    /// <summary>
    /// The size of the indexes, roughly, for the cache's limit.
    /// </summary>
    public long Size { get; init; }
}
