namespace PaGetto.Core.Terraform;

/// <summary>
/// A platform a provider version has a package for, with the package's file name and SHA-256 once
/// they are known (a mirrored version's packages are stored on their first download).
/// </summary>
public sealed class TerraformPlatform
{
    public string Os { get; set; }
    public string Arch { get; set; }
    public string FileName { get; set; }
    public string Shasum { get; set; }
}
