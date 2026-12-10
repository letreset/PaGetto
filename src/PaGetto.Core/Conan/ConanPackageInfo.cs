using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Nodes;

namespace PaGetto.Core.Conan;

/// <summary>
/// The <c>conaninfo.txt</c> of a binary: the settings, options and requirements its package id was
/// computed from, in sections such as <c>[settings]</c> with <c>key=value</c> lines.
/// </summary>
public sealed class ConanPackageInfo
{
    public IReadOnlyList<KeyValuePair<string, string>> Settings { get; private init; } = [];

    public IReadOnlyList<KeyValuePair<string, string>> Options { get; private init; } = [];

    public IReadOnlyList<string> Requires { get; private init; } = [];

    public static ConanPackageInfo Parse(string content)
    {
        var settings = new List<KeyValuePair<string, string>>();
        var options = new List<KeyValuePair<string, string>>();
        var requires = new List<string>();

        string section = null;
        using var reader = new StringReader(content ?? string.Empty);
        while (reader.ReadLine() is { } line)
        {
            line = line.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                section = line[1..^1].Trim();
                continue;
            }

            switch (section)
            {
                case "settings":
                    AddPair(settings, line);
                    break;
                case "options":
                    AddPair(options, line);
                    break;
                case "requires":
                    requires.Add(line);
                    break;
            }
        }

        return new ConanPackageInfo { Settings = settings, Options = options, Requires = requires };
    }

    /// <summary>
    /// The entry of a binary in a package search: its settings, options and requirements, and the
    /// whole <c>conaninfo.txt</c> as <c>content</c>, which Conan 2 reads.
    /// </summary>
    public static JsonObject ToSearchEntry(string content)
    {
        var info = Parse(content);
        var settings = new JsonObject();
        foreach (var (key, value) in info.Settings)
        {
            settings[key] = value;
        }

        var options = new JsonObject();
        foreach (var (key, value) in info.Options)
        {
            options[key] = value;
        }

        var requires = new JsonArray();
        foreach (var require in info.Requires)
        {
            requires.Add(require);
        }

        return new JsonObject
        {
            ["settings"] = settings,
            ["options"] = options,
            ["requires"] = requires,
            ["content"] = content,
        };
    }

    private static void AddPair(List<KeyValuePair<string, string>> pairs, string line)
    {
        var equals = line.IndexOf('=', StringComparison.Ordinal);
        if (equals > 0)
        {
            pairs.Add(KeyValuePair.Create(line[..equals].Trim(), line[(equals + 1)..].Trim()));
        }
    }
}
