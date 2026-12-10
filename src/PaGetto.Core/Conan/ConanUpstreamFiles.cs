using System.Collections.Generic;
using PaGetto.Core.Configuration;

namespace PaGetto.Core.Conan;

/// <summary>
/// The files of a recipe or package revision on a mirror, from
/// <see cref="ConanUpstreamClient.ListFilesOrNullAsync"/>.
/// </summary>
public sealed class ConanUpstreamFiles
{
    /// <summary>
    /// The mirror that has the revision, which its files are downloaded from.
    /// </summary>
    public MirrorOptions Mirror { get; init; }

    /// <summary>
    /// The paths of the files below the revision.
    /// </summary>
    public IReadOnlyList<string> Paths { get; init; }
}
