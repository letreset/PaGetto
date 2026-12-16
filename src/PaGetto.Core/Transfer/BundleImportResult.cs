using System.Collections.Generic;

namespace PaGetto.Core.Transfer;

/// <summary>
/// What an import of a bundle did.
/// </summary>
public class BundleImportResult
{
    public List<string> CreatedFeeds { get; } = [];

    public int Added { get; set; }

    /// <summary>
    /// The versions that were there and got other content, metadata or another listing.
    /// </summary>
    public int Updated { get; set; }

    public int Unchanged { get; set; }

    /// <summary>
    /// The versions kept because the feed has them with other content.
    /// </summary>
    public List<string> Conflicts { get; } = [];

    /// <summary>
    /// The versions that could not be imported, with the reason.
    /// </summary>
    public List<string> Failures { get; } = [];
}
