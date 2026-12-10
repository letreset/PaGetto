namespace PaGetto.Core.Terraform;

public enum TerraformPublishStatus
{
    /// <summary>
    /// The address or the version is not valid.
    /// </summary>
    InvalidRequest,

    /// <summary>
    /// The archive, the packages, the checksums or the signing key are not valid.
    /// </summary>
    InvalidPackage,

    /// <summary>
    /// A file is larger than the feed allows.
    /// </summary>
    TooLarge,

    /// <summary>
    /// The feed already has this version and does not allow overwriting it.
    /// </summary>
    AlreadyExists,

    /// <summary>
    /// The version was published.
    /// </summary>
    Success,
}
