namespace PaGetto.Core.Transfer;

public class BundleImportOptions
{
    /// <summary>
    /// Whether a version the feed already has with other content is replaced. Otherwise it is kept
    /// and reported as a conflict.
    /// </summary>
    public bool Overwrite { get; init; }

    /// <summary>
    /// Whether feeds of the bundle this server doesn't have are created.
    /// </summary>
    public bool CreateFeeds { get; init; }

    /// <summary>
    /// Who imports the bundle, for the audit log.
    /// </summary>
    public string Actor { get; init; }
}
