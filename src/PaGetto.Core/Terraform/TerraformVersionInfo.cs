using System.Collections.Generic;
using PaGetto.Core.Configuration;

namespace PaGetto.Core.Terraform;

/// <summary>
/// A module or provider version in a version list. A provider version has its protocols and
/// platforms; a version a mirror lists has the mirror.
/// </summary>
public sealed class TerraformVersionInfo
{
    public string Version { get; init; }
    public IReadOnlyList<string> Protocols { get; init; } = [];
    public IReadOnlyList<TerraformPlatform> Platforms { get; init; } = [];
    public MirrorOptions Mirror { get; init; }
}
