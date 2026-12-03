namespace PaGetto.Core.Oci;

/// <summary>
/// The result of <see cref="IOciRegistryService.PushManifestAsync"/>.
/// </summary>
public class OciManifestPushResult
{
    public OciManifestPushStatus Status { get; init; }

    /// <summary>
    /// The manifest's digest, when it was stored.
    /// </summary>
    public string Digest { get; init; }

    /// <summary>
    /// The digest of the manifest's subject, when it has one: clients learn from it that the
    /// registry keeps the referrers of a manifest.
    /// </summary>
    public string SubjectDigest { get; init; }

    /// <summary>
    /// Why the manifest was refused, for the client.
    /// </summary>
    public string Message { get; init; }
}

/// <summary>
/// Whether a manifest was stored, or why not.
/// </summary>
public enum OciManifestPushStatus
{
    Success,

    /// <summary>
    /// The manifest is not a manifest the registry accepts.
    /// </summary>
    Invalid,

    /// <summary>
    /// The manifest was pushed by a digest that is not its own.
    /// </summary>
    DigestMismatch,

    /// <summary>
    /// A blob the manifest references is not stored.
    /// </summary>
    BlobUnknown,

    /// <summary>
    /// A manifest the index references is not stored in the repository.
    /// </summary>
    ManifestUnknown,

    /// <summary>
    /// The manifest is larger than the registry accepts.
    /// </summary>
    TooLarge,
}
