using PaGetto.Core.Artifacts;

namespace PaGetto.Core.Terraform;

/// <summary>
/// A file of a provider version being published, with the name it was uploaded with.
/// </summary>
public sealed class TerraformUploadedFile
{
    public string FileName { get; init; }
    public ArtifactFileContent Content { get; init; }
}
