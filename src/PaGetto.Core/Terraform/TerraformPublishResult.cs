namespace PaGetto.Core.Terraform;

/// <summary>
/// The result of publishing a module or provider version.
/// </summary>
public sealed class TerraformPublishResult
{
    public TerraformPublishStatus Status { get; init; }

    /// <summary>
    /// Why the version was rejected, for the person publishing it. Null on success.
    /// </summary>
    public string Message { get; init; }
}
