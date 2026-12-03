namespace PaGetto.Core.Oci;

/// <summary>
/// The pre-defined annotation keys of the OCI image specification that the web UI and the SBOM read.
/// </summary>
public static class OciAnnotations
{
    public const string Created = "org.opencontainers.image.created";
    public const string Description = "org.opencontainers.image.description";
    public const string Licenses = "org.opencontainers.image.licenses";
    public const string Source = "org.opencontainers.image.source";
    public const string Title = "org.opencontainers.image.title";
    public const string Version = "org.opencontainers.image.version";
}
