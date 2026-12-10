using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PaGetto.Core.Terraform;

/// <summary>
/// The manifest of a module or provider version, stored as its version's <c>MetadataJson</c>: the
/// address as published (the stored name is lowercased), and for a module the file name of its
/// archive, for a provider its protocols, platforms and signing keys.
/// </summary>
public sealed class TerraformManifest
{
    public const string ModuleKind = "module";
    public const string ProviderKind = "provider";

    /// <summary>
    /// The protocols of a provider that names none: plugin protocol 5, which Terraform 0.12 and
    /// later speak.
    /// </summary>
    public static readonly IReadOnlyList<string> DefaultProtocols = ["5.0"];

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public string Kind { get; set; }
    public string Namespace { get; set; }

    /// <summary>
    /// The name of a module.
    /// </summary>
    public string Name { get; set; }

    /// <summary>
    /// The target system of a module, such as <c>aws</c>.
    /// </summary>
    public string System { get; set; }

    /// <summary>
    /// The type of a provider, such as <c>aws</c>.
    /// </summary>
    public string Type { get; set; }

    public string Version { get; set; }

    /// <summary>
    /// The file name of a module's archive, a <c>.tar.gz</c> or <c>.zip</c>.
    /// </summary>
    public string File { get; set; }

    /// <summary>
    /// The plugin protocols of a provider, such as <c>5.0</c> and <c>6.0</c>.
    /// </summary>
    public List<string> Protocols { get; set; }

    public List<TerraformPlatform> Platforms { get; set; }
    public List<TerraformSigningKey> SigningKeys { get; set; }

    [JsonIgnore]
    public bool IsModule => Kind == ModuleKind;

    /// <summary>
    /// The address as published, e.g. <c>acme/network/aws</c> or <c>hashicorp/aws</c>.
    /// </summary>
    [JsonIgnore]
    public string Address => IsModule ? $"{Namespace}/{Name}/{System}" : $"{Namespace}/{Type}";

    /// <summary>
    /// The platform of a provider, compared regardless of case, or null.
    /// </summary>
    public TerraformPlatform FindPlatform(string os, string arch)
    {
        return Platforms?.FirstOrDefault(p =>
            string.Equals(p.Os, os, StringComparison.OrdinalIgnoreCase)
            && string.Equals(p.Arch, arch, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Reads a stored manifest. Text that is not a manifest gives an empty one.
    /// </summary>
    public static TerraformManifest Parse(string metadataJson)
    {
        try
        {
            return JsonSerializer.Deserialize<TerraformManifest>(metadataJson ?? "null", JsonOptions) ?? new TerraformManifest();
        }
        catch (JsonException)
        {
            return new TerraformManifest();
        }
    }

    public string ToJson()
    {
        return JsonSerializer.Serialize(this, JsonOptions);
    }
}
