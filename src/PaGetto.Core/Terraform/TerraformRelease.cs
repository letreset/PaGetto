using PaGetto.Core.Entities;

namespace PaGetto.Core.Terraform;

/// <summary>
/// A stored module or provider version with its manifest.
/// </summary>
public sealed class TerraformRelease
{
    /// <summary>
    /// The version, with its <see cref="ArtifactVersion.Artifact"/>, whose feed is the one that
    /// stores it (a member of a group feed).
    /// </summary>
    public ArtifactVersion Version { get; init; }

    public TerraformManifest Manifest { get; init; }
}
