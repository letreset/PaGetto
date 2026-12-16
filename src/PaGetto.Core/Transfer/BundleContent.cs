using System;

namespace PaGetto.Core.Transfer;

/// <summary>
/// One file in a bundle.
/// </summary>
public class BundleContent
{
    public string Name { get; set; }

    /// <summary>
    /// The entry in the zip archive.
    /// </summary>
    public string Path { get; set; }

    public long Size { get; set; }

    /// <summary>
    /// The checksum of the content in lowercase hex, checked when the bundle is imported.
    /// </summary>
    public string Sha256 { get; set; }

    /// <summary>
    /// When the file was added to its version; null for an archive, readme or blob.
    /// </summary>
    public DateTime? CreatedAtUtc { get; set; }
}
