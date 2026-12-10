using System;

namespace PaGetto.Core.Conan;

/// <summary>
/// A binary of a recipe revision with its latest revision (see <see cref="ConanRevisionSummary"/>).
/// </summary>
public sealed class ConanBinarySummary
{
    public string PackageId { get; init; }

    public string PackageRevision { get; init; }

    public DateTime TimeUtc { get; init; }

    /// <summary>
    /// The total size of the package revision's files.
    /// </summary>
    public long Size { get; init; }

    /// <summary>
    /// The name of the stored <c>conaninfo.txt</c> of the package revision.
    /// </summary>
    public string InfoFileName { get; init; }

    /// <summary>
    /// What the <c>conaninfo.txt</c> says, once it was read; null before.
    /// </summary>
    public ConanPackageInfo Info { get; set; }
}
