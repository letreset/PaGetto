using System;
using System.Text.RegularExpressions;
using PaGetto.Core.Cargo;

namespace PaGetto.Core.Terraform;

/// <summary>
/// The addresses of Terraform modules and providers and the names they are stored under. A module
/// is <c>namespace/name/system</c> and a provider <c>namespace/type</c>; both are case-insensitive,
/// so they are stored lowercased, and the number of segments tells a module from a provider.
/// See: https://developer.hashicorp.com/terraform/internals/module-registry-protocol and
/// https://developer.hashicorp.com/terraform/internals/provider-registry-protocol
/// </summary>
public static partial class TerraformNames
{
    /// <summary>
    /// Whether a text is a module namespace or name: letters, digits, <c>-</c> and <c>_</c>, starting
    /// and ending with a letter or digit, at most 64 characters.
    /// </summary>
    public static bool IsValidModulePart(string part)
    {
        return part != null && ModulePartRegex().IsMatch(part);
    }

    /// <summary>
    /// Whether a text is the target system of a module, such as <c>aws</c>: letters and digits, at
    /// most 64 characters.
    /// </summary>
    public static bool IsValidSystem(string system)
    {
        return system != null && SystemRegex().IsMatch(system);
    }

    /// <summary>
    /// Whether a text is a provider namespace or type, such as <c>hashicorp</c> or <c>aws</c>:
    /// letters, digits and single hyphens between them, at most 64 characters.
    /// </summary>
    public static bool IsValidProviderPart(string part)
    {
        return part != null && ProviderPartRegex().IsMatch(part);
    }

    public static string GetModuleName(string @namespace, string name, string system)
    {
        return $"{@namespace}/{name}/{system}".ToLowerInvariant();
    }

    public static string GetProviderName(string @namespace, string type)
    {
        return $"{@namespace}/{type}".ToLowerInvariant();
    }

    /// <summary>
    /// Whether a stored name is that of a module (three segments) rather than a provider (two).
    /// </summary>
    public static bool IsModule(string storedName)
    {
        return storedName?.Split('/').Length == 3;
    }

    /// <summary>
    /// A version as the registry protocols list it: semantic versioning without a leading <c>v</c>.
    /// </summary>
    public static bool IsValidVersion(string version)
    {
        return version != null
            && !version.StartsWith('v')
            && CargoVersion.TryParse(version, out _);
    }

    /// <summary>
    /// The file name of a provider's package for a platform, e.g.
    /// <c>terraform-provider-aws_5.0.0_linux_amd64.zip</c>.
    /// </summary>
    public static string GetProviderZipName(string type, string version, string os, string arch)
    {
        return $"terraform-provider-{type}_{version}_{os}_{arch}.zip";
    }

    /// <summary>
    /// The file name a provider version's checksums file is stored under.
    /// </summary>
    public static string GetShaSumsName(string type, string version)
    {
        return $"terraform-provider-{type}_{version}_SHA256SUMS";
    }

    /// <summary>
    /// The file name the detached OpenPGP signature of a provider version's checksums file is stored under.
    /// </summary>
    public static string GetShaSumsSignatureName(string type, string version)
    {
        return GetShaSumsName(type, version) + ".sig";
    }

    /// <summary>
    /// Reads the platform of a provider package's file name.
    /// </summary>
    public static bool TryParseProviderZipName(string fileName, string type, string version, out string os, out string arch)
    {
        os = arch = null;
        var prefix = $"terraform-provider-{type}_{version}_";
        if (fileName == null
            || !fileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            || !fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var platform = fileName[prefix.Length..^".zip".Length].Split('_');
        if (platform.Length != 2 || !IsValidPlatformPart(platform[0]) || !IsValidPlatformPart(platform[1]))
        {
            return false;
        }

        (os, arch) = (platform[0], platform[1]);
        return true;
    }

    /// <summary>
    /// Whether a text is an operating system or architecture, such as <c>linux</c> or <c>amd64</c>.
    /// </summary>
    public static bool IsValidPlatformPart(string part)
    {
        return part != null && PlatformPartRegex().IsMatch(part);
    }

    [GeneratedRegex(@"\A[0-9A-Za-z](?:[0-9A-Za-z_-]{0,62}[0-9A-Za-z])?\z", RegexOptions.CultureInvariant)]
    private static partial Regex ModulePartRegex();

    [GeneratedRegex(@"\A[0-9A-Za-z]{1,64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex SystemRegex();

    [GeneratedRegex(@"\A[0-9A-Za-z](?:-?[0-9A-Za-z]){0,63}\z", RegexOptions.CultureInvariant)]
    private static partial Regex ProviderPartRegex();

    [GeneratedRegex(@"\A[0-9a-z]{1,32}\z", RegexOptions.CultureInvariant)]
    private static partial Regex PlatformPartRegex();
}
