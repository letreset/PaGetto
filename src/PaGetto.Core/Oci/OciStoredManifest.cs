namespace PaGetto.Core.Oci;

/// <summary>
/// A stored manifest as the registry serves it.
/// </summary>
public class OciStoredManifest
{
    public string Digest { get; init; }

    public string MediaType { get; init; }

    /// <summary>
    /// The manifest's bytes, as they were pushed.
    /// </summary>
    public byte[] Content { get; init; }
}
