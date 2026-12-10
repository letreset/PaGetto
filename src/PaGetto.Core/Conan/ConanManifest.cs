using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PaGetto.Core.Conan;

/// <summary>
/// The manifest of a Conan recipe version (<see cref="Entities.ArtifactVersion.MetadataJson"/>): the
/// reference as it was first stored, which keeps the case of its parts, and what the web UI shows of
/// the latest <c>conanfile.py</c> stored: its description, license, homepage, URL, author and topics.
/// The recipe is Python, so these are read from the class attributes that are plain string literals
/// or tuples of them, without running it.
/// </summary>
public sealed partial class ConanManifest
{
    public string Name { get; private init; }
    public string Version { get; private init; }
    public string User { get; private init; }
    public string Channel { get; private init; }
    public string Description { get; private init; }
    public string License { get; private init; }
    public string Homepage { get; private init; }
    public string Url { get; private init; }
    public string Author { get; private init; }
    public IReadOnlyList<string> Topics { get; private init; } = [];

    /// <summary>
    /// The reference the manifest is of, or null if it has none.
    /// </summary>
    public ConanReference Reference => ConanReference.TryCreate(
        Name,
        Version,
        User ?? ConanReference.Placeholder,
        Channel ?? ConanReference.Placeholder,
        out var reference) ? reference : null;

    /// <summary>
    /// The manifest of a reference whose <c>conanfile.py</c> is not stored yet.
    /// </summary>
    public static ConanManifest Create(ConanReference reference)
    {
        ArgumentNullException.ThrowIfNull(reference);

        return new ConanManifest
        {
            Name = reference.Name,
            Version = reference.Version,
            User = reference.User,
            Channel = reference.Channel,
        };
    }

    /// <summary>
    /// The manifest with what a <c>conanfile.py</c> says.
    /// </summary>
    public ConanManifest WithRecipe(string conanfile)
    {
        var attributes = ReadAttributes(conanfile ?? string.Empty);

        return new ConanManifest
        {
            Name = Name,
            Version = Version,
            User = User,
            Channel = Channel,
            Description = attributes.GetValueOrDefault("description") is { Count: > 0 } d ? string.Concat(d) : null,
            License = attributes.GetValueOrDefault("license") is { Count: > 0 } l ? string.Join(", ", l) : null,
            Homepage = attributes.GetValueOrDefault("homepage")?.FirstOrDefault(),
            Url = attributes.GetValueOrDefault("url")?.FirstOrDefault(),
            Author = attributes.GetValueOrDefault("author")?.FirstOrDefault(),
            Topics = attributes.GetValueOrDefault("topics") ?? [],
        };
    }

    /// <summary>
    /// Reads a manifest. Anything that can't be read is left out.
    /// </summary>
    public static ConanManifest Parse(string metadataJson)
    {
        JsonObject json = null;
        try
        {
            json = string.IsNullOrEmpty(metadataJson) ? null : JsonNode.Parse(metadataJson) as JsonObject;
        }
        catch (JsonException)
        {
        }

        if (json == null)
        {
            return new ConanManifest();
        }

        return new ConanManifest
        {
            Name = GetString(json, "name"),
            Version = GetString(json, "version"),
            User = GetString(json, "user"),
            Channel = GetString(json, "channel"),
            Description = GetString(json, "description"),
            License = GetString(json, "license"),
            Homepage = GetString(json, "homepage"),
            Url = GetString(json, "url"),
            Author = GetString(json, "author"),
            Topics = json["topics"] is JsonArray topics
                ? topics.OfType<JsonValue>().Select(t => t.TryGetValue<string>(out var s) ? s : null).Where(t => t != null).ToList()
                : [],
        };
    }

    public string ToJsonString()
    {
        var json = new JsonObject
        {
            ["name"] = Name,
            ["version"] = Version,
            ["user"] = User,
            ["channel"] = Channel,
        };

        AddIfSet(json, "description", Description);
        AddIfSet(json, "license", License);
        AddIfSet(json, "homepage", Homepage);
        AddIfSet(json, "url", Url);
        AddIfSet(json, "author", Author);
        if (Topics.Count > 0)
        {
            json["topics"] = new JsonArray(Topics.Select(t => (JsonNode)t).ToArray());
        }

        return json.ToJsonString();
    }

    /// <summary>
    /// The class attributes of a recipe that are a string literal, or a tuple or list of them, with
    /// the strings of each. Adjacent literals are joined, as Python does.
    /// </summary>
    private static Dictionary<string, List<string>> ReadAttributes(string conanfile)
    {
        var attributes = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (Match match in AttributeRegex().Matches(conanfile))
        {
            var name = match.Groups["name"].Value;
            if (attributes.ContainsKey(name))
            {
                continue;
            }

            var value = match.Groups["value"].Value.Trim();
            var isSequence = value.StartsWith('(') || value.StartsWith('[');
            var strings = StringLiteralRegex().Matches(value).Select(m => m.Groups["single"].Success ? m.Groups["single"].Value : m.Groups["double"].Value);

            attributes[name] = isSequence
                ? strings.ToList()
                : [string.Concat(strings)];
        }

        return attributes;
    }

    private static string GetString(JsonObject json, string key)
    {
        return json[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
    }

    private static void AddIfSet(JsonObject json, string key, string value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            json[key] = value;
        }
    }

    // An indented attribute of the recipe class: a string literal, or a parenthesized or bracketed
    // value that may span lines.
    [GeneratedRegex(
        @"^[ \t]+(?<name>description|license|homepage|url|author|topics)[ \t]*=[ \t]*(?<value>\((?:""[^""\r\n]*""|'[^'\r\n]*'|[^)""'])*\)|\[(?:""[^""\r\n]*""|'[^'\r\n]*'|[^\]""'])*\]|(?:""[^""\r\n]*""|'[^'\r\n]*')(?:[ \t]*(?:""[^""\r\n]*""|'[^'\r\n]*'))*)",
        RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex AttributeRegex();

    [GeneratedRegex(@"""(?<double>[^""\r\n]*)""|'(?<single>[^'\r\n]*)'", RegexOptions.CultureInvariant)]
    private static partial Regex StringLiteralRegex();
}
