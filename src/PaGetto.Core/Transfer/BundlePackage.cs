using System.Collections.Generic;

namespace PaGetto.Core.Transfer;

/// <summary>
/// The versions of one package in a bundle.
/// </summary>
public class BundlePackage
{
    /// <summary>
    /// The package as the feed stores it (the id of a NuGet package).
    /// </summary>
    public string Name { get; set; }

    /// <summary>
    /// The package's tags (npm dist-tags, OCI tags) with the version each points to.
    /// </summary>
    public Dictionary<string, string> Tags { get; set; } = [];

    public List<BundleVersion> Versions { get; set; } = [];
}
