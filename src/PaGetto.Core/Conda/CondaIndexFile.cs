namespace PaGetto.Core.Conda;

/// <summary>
/// A subdir's index in one of its forms: in memory when it only has the feed's packages, or a file
/// of <see cref="CondaIndexFiles"/> when it includes the indexes of mirrors.
/// </summary>
public sealed class CondaIndexFile
{
    /// <summary>
    /// The index, or null when it is in <see cref="Path"/>.
    /// </summary>
    public byte[] Content { get; init; }

    /// <summary>
    /// The file of the index, or null when it is in <see cref="Content"/>. Open it with
    /// <see cref="System.IO.FileShare.Delete"/>: a newer index may replace it while it is served.
    /// </summary>
    public string Path { get; init; }

    /// <summary>
    /// Identifies the content, for the <c>ETag</c> clients revalidate with.
    /// </summary>
    public string ETag { get; init; }
}
