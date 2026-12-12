using System.IO;
using PaGetto.Core.Entities;

namespace PaGetto.Core.Conda;

/// <summary>
/// A package file of a conda feed, opened for download.
/// </summary>
public sealed class CondaDownload
{
    public Stream Stream { get; init; }

    public ArtifactFile File { get; init; }
}
