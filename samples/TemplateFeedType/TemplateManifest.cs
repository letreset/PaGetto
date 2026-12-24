using System;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TemplateFeedType;

/// <summary>
/// The <c>template.json</c> of a template, which is stored as the version's metadata.
/// </summary>
public sealed partial record TemplateManifest(string Name, string Version, string Description, string Author, string License, string Homepage)
{
    private const long MaxManifestBytes = 1024 * 1024;

    /// <summary>
    /// Reads the manifest of a template's archive.
    /// </summary>
    /// <exception cref="InvalidDataException">The archive is not a valid template.</exception>
    public static TemplateManifest Read(Stream archive)
    {
        using var zip = new ZipArchive(archive, ZipArchiveMode.Read, leaveOpen: true);
        var entry = zip.GetEntry("template.json") ?? throw new InvalidDataException("The archive has no template.json.");
        if (entry.Length > MaxManifestBytes)
        {
            throw new InvalidDataException("The template.json is too large.");
        }

        using var reader = new StreamReader(entry.Open());
        var manifest = ParseOrNull(reader.ReadToEnd());
        if (manifest?.Name == null || !NameRegex().IsMatch(manifest.Name))
        {
            throw new InvalidDataException("The name in template.json must have only letters, digits, '-' and '_'.");
        }

        if (manifest.Version == null || !VersionRegex().IsMatch(manifest.Version))
        {
            throw new InvalidDataException("The version in template.json must be numbers separated by dots, e.g. 1.0.0.");
        }

        return manifest;
    }

    public static TemplateManifest ParseOrNull(string json)
    {
        try
        {
            return string.IsNullOrEmpty(json) ? null : JsonSerializer.Deserialize<TemplateManifest>(json, JsonSerializerOptions.Web);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // The database has room for names of 128 and versions of 64 characters.
    [GeneratedRegex("^[A-Za-z0-9_-]{1,128}\\z")]
    private static partial Regex NameRegex();

    [GeneratedRegex("^[0-9]{1,9}(\\.[0-9]{1,9}){1,3}\\z")]
    private static partial Regex VersionRegex();
}
