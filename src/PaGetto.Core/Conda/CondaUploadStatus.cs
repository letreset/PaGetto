namespace PaGetto.Core.Conda;

/// <summary>
/// The outcome of uploading a conda package.
/// </summary>
public enum CondaUploadStatus
{
    /// <summary>
    /// The package was stored, or the feed already had the same file.
    /// </summary>
    Success,

    /// <summary>
    /// The feed has another file of that name, and its policy doesn't let it be replaced.
    /// </summary>
    AlreadyExists,

    /// <summary>
    /// The package is not valid, or doesn't match its path.
    /// </summary>
    Invalid,

    /// <summary>
    /// The package is larger than the feed's limit.
    /// </summary>
    TooLarge,
}
