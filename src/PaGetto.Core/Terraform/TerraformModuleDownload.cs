namespace PaGetto.Core.Terraform;

/// <summary>
/// Where a module version is downloaded from: the feed's stored archive, or a mirror's location that
/// the feed can't store (see <see cref="TerraformModuleSource"/>), which the client is sent to.
/// </summary>
public sealed class TerraformModuleDownload
{
    public TerraformRelease Release { get; init; }
    public string Location { get; init; }
}
