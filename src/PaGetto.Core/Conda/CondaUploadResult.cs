namespace PaGetto.Core.Conda;

/// <summary>
/// The result of <see cref="ICondaChannelService.UploadAsync"/>.
/// </summary>
public sealed class CondaUploadResult
{
    public CondaUploadStatus Status { get; init; }

    /// <summary>
    /// The package name, when it is known.
    /// </summary>
    public string Name { get; init; }

    /// <summary>
    /// The version, when it is known.
    /// </summary>
    public string Version { get; init; }

    /// <summary>
    /// What went wrong, for the person uploading.
    /// </summary>
    public string Message { get; init; }
}
