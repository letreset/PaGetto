using System.Text.Json;
using System.Text.Json.Nodes;

namespace PaGetto.Core.Generic;

/// <summary>
/// The manifest of a file of a generic feed, stored as its version's <c>MetadataJson</c>:
/// <c>{"path": "Tools/App.zip"}</c>, the path as it was first uploaded, since the stored name is lowercased.
/// </summary>
public static class GenericManifest
{
    /// <summary>
    /// The manifest of a file.
    /// </summary>
    public static string Create(GenericPath path)
    {
        return new JsonObject { ["path"] = path.FilePath }.ToJsonString();
    }

    /// <summary>
    /// The path of a file as it was first uploaded.
    /// </summary>
    /// <param name="metadataJson">The version's manifest.</param>
    /// <param name="storedName">The stored name, which is returned when the manifest has no path.</param>
    public static string GetPath(string metadataJson, string storedName)
    {
        try
        {
            return JsonNode.Parse(metadataJson ?? "null")?["path"]?.GetValue<string>() is { Length: > 0 } path ? path : storedName;
        }
        catch (JsonException)
        {
            return storedName;
        }
        catch (System.InvalidOperationException)
        {
            return storedName;
        }
    }
}
