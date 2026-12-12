using System.Text.Json.Nodes;

namespace PaGetto.Core.Conda;

/// <summary>
/// What <see cref="CondaArchiveReader"/> reads from a package.
/// </summary>
public sealed class CondaArchive
{
    /// <summary>
    /// The package's <c>info/index.json</c>: its name, version, build, subdir, dependencies and
    /// the other fields of its entry in the channel's index.
    /// </summary>
    public JsonObject Index { get; init; }

    /// <summary>
    /// The package's <c>info/about.json</c> (summary, description, license, home), or null if it has none.
    /// </summary>
    public JsonObject About { get; init; }
}
