namespace PaGetto.Core.Oci;

/// <summary>
/// The result of a step of a blob upload.
/// </summary>
public class OciUploadResult
{
    public OciUploadStatus Status { get; init; }

    /// <summary>
    /// The number of bytes the upload has, after the step.
    /// </summary>
    public long Length { get; init; }

    public static OciUploadResult Of(OciUploadStatus status, long length = 0)
    {
        return new OciUploadResult { Status = status, Length = length };
    }
}

/// <summary>
/// Whether a step of a blob upload succeeded, or why not.
/// </summary>
public enum OciUploadStatus
{
    Success,

    /// <summary>
    /// There is no upload of that id.
    /// </summary>
    UploadUnknown,

    /// <summary>
    /// A chunk does not start where the upload ends.
    /// </summary>
    RangeInvalid,

    /// <summary>
    /// The content does not have the digest the client named.
    /// </summary>
    DigestInvalid,

    /// <summary>
    /// The blob is larger than the feed allows.
    /// </summary>
    TooLarge,
}
