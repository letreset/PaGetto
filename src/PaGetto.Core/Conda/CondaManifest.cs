using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PaGetto.Core.Conda;

/// <summary>
/// The manifest of a conda version (its <see cref="Entities.ArtifactVersion.MetadataJson"/>): the
/// name and version, what the first package's <c>info/about.json</c> says about it, and the index
/// entry of each of its package files by path, e.g.
/// <c>{"name": "numpy", "version": "2.0.0", "summary": "...", "files": {"linux-64/numpy-2.0.0-py312h1_0.conda": {...}}}</c>.
/// </summary>
public sealed class CondaManifest
{
    private const string FilesProperty = "files";

    // The fields of info/about.json kept for the package page.
    private static readonly string[] AboutFields = ["summary", "license", "home", "dev_url", "doc_url"];

    public string Name { get; private init; }

    public string Version { get; private init; }

    public string Summary { get; private init; }

    public string License { get; private init; }

    public string Home { get; private init; }

    public string DevUrl { get; private init; }

    public string DocUrl { get; private init; }

    /// <summary>
    /// The package files, ordered by subdir and file name.
    /// </summary>
    public IReadOnlyList<CondaPackageRecord> Files { get; private init; } = [];

    /// <summary>
    /// The manifest of a new version, without files.
    /// </summary>
    /// <param name="name">The package name.</param>
    /// <param name="version">The version as written.</param>
    /// <param name="about">The package's <c>info/about.json</c>, or null.</param>
    public static JsonObject Create(string name, string version, JsonObject about)
    {
        var manifest = new JsonObject { ["name"] = name, ["version"] = version };
        foreach (var field in AboutFields)
        {
            if (about?[field] is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text))
            {
                manifest[field] = text;
            }
        }

        manifest[FilesProperty] = new JsonObject();
        return manifest;
    }

    /// <summary>
    /// Adds a package file to a manifest, or replaces the entry of the file of the same path.
    /// </summary>
    /// <returns>The manifest as JSON.</returns>
    public static string AddFile(JsonObject manifest, string path, JsonObject entry)
    {
        ArgumentNullException.ThrowIfNull(manifest);

        if (manifest[FilesProperty] is not JsonObject files)
        {
            files = new JsonObject();
            manifest[FilesProperty] = files;
        }

        files[path] = entry.DeepClone();
        return manifest.ToJsonString();
    }

    /// <summary>
    /// Reads a stored manifest.
    /// </summary>
    /// <returns>The manifest, or null if <paramref name="json"/> is not a JSON object.</returns>
    public static JsonObject ParseObjectOrNull(string json)
    {
        try
        {
            return JsonNode.Parse(json ?? "null") as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Reads a stored manifest.
    /// </summary>
    /// <returns>The manifest; empty if <paramref name="json"/> is not one.</returns>
    public static CondaManifest Parse(string json)
    {
        var manifest = ParseObjectOrNull(json);
        if (manifest == null)
        {
            return new CondaManifest();
        }

        var files = new List<CondaPackageRecord>();
        if (manifest[FilesProperty] is JsonObject entries)
        {
            foreach (var (path, entry) in entries)
            {
                var slash = path.IndexOf('/');
                if (slash > 0 && entry is JsonObject entryObject)
                {
                    files.Add(new CondaPackageRecord { Subdir = path[..slash], FileName = path[(slash + 1)..], Entry = entryObject });
                }
            }
        }

        return new CondaManifest
        {
            Name = GetString(manifest, "name"),
            Version = GetString(manifest, "version"),
            Summary = GetString(manifest, "summary"),
            License = GetString(manifest, "license") ?? files.Select(f => f.License).FirstOrDefault(l => !string.IsNullOrEmpty(l)),
            Home = GetString(manifest, "home"),
            DevUrl = GetString(manifest, "dev_url"),
            DocUrl = GetString(manifest, "doc_url"),
            Files = files
                .OrderBy(f => f.Subdir, StringComparer.Ordinal)
                .ThenBy(f => f.FileName, StringComparer.Ordinal)
                .ToList(),
        };
    }

    private static string GetString(JsonObject manifest, string property)
    {
        return manifest[property] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
    }
}
