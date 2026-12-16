using System;
using System.Collections.Generic;

namespace PaGetto.Core.Transfer;

/// <summary>
/// A version in a bundle, as it is stored. A NuGet version has only its archive, the
/// <c>.nupkg</c>, from which the rest is read again.
/// </summary>
public class BundleVersion
{
    public string Version { get; set; }

    public bool Listed { get; set; }

    public DateTime Published { get; set; }

    public bool IsPrerelease { get; set; }

    public string Description { get; set; }

    public string MetadataJson { get; set; }

    public string ContentHash { get; set; }

    public long Size { get; set; }

    public BundleContent Archive { get; set; }

    public BundleContent Readme { get; set; }

    /// <summary>
    /// The files of a version that has several. Their name is the file's name in the version.
    /// </summary>
    public List<BundleContent> Files { get; set; } = [];
}
