using PaGetto.Core.Configuration;

namespace PaGetto.Core.Oci;

/// <summary>
/// A manifest of an upstream registry, or only its digest when a tag was resolved.
/// </summary>
public class OciUpstreamManifest
{
    /// <summary>
    /// The mirror that has the manifest.
    /// </summary>
    public MirrorOptions Mirror { get; init; }

    public string Digest { get; init; }

    /// <summary>
    /// The media type the registry answered with, or null when only the digest was read.
    /// </summary>
    public string MediaType { get; init; }

    /// <summary>
    /// The manifest's bytes, or null when only the digest was read.
    /// </summary>
    public byte[] Content { get; init; }
}
