using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace PaGetto.Core.Conda;

/// <summary>
/// One package file of a conda version (a build for one subdir), with its entry in the channel's
/// index (<c>repodata.json</c>).
/// </summary>
public sealed class CondaPackageRecord
{
    /// <summary>
    /// The subdir, e.g. <c>linux-64</c> or <c>noarch</c>.
    /// </summary>
    public string Subdir { get; init; }

    /// <summary>
    /// The package's file name, e.g. <c>numpy-2.0.0-py312h1_0.conda</c>.
    /// </summary>
    public string FileName { get; init; }

    /// <summary>
    /// The file's path in the channel, which names its <see cref="Entities.ArtifactFile"/>.
    /// </summary>
    public string Path => CondaFileName.GetPath(Subdir, FileName);

    /// <summary>
    /// The entry of the channel's index: the package's <c>info/index.json</c> with its <c>md5</c>,
    /// <c>sha256</c> and <c>size</c>, or a mirror's entry as the mirror serves it.
    /// </summary>
    public JsonObject Entry { get; init; }

    public string Build => GetString("build");

    public long? BuildNumber => GetNumber("build_number");

    public string Sha256 => GetString("sha256");

    public string Md5 => GetString("md5");

    public long? Size => GetNumber("size");

    public string License => GetString("license");

    /// <summary>
    /// The dependencies, as match specifications such as <c>python &gt;=3.12,&lt;3.13.0a0</c>.
    /// </summary>
    public IReadOnlyList<string> Depends => Entry["depends"] is JsonArray depends
        ? depends.OfType<JsonValue>().Select(d => d.TryGetValue<string>(out var spec) ? spec : null).Where(s => !string.IsNullOrEmpty(s)).ToList()
        : [];

    /// <summary>
    /// When the package was built, from the entry's <c>timestamp</c> (milliseconds, or seconds in old packages).
    /// </summary>
    public DateTime? Timestamp
    {
        get
        {
            if (GetNumber("timestamp") is not { } timestamp || timestamp <= 0)
            {
                return null;
            }

            // Old packages have seconds; conda reads values above 253402300799 (the year 9999) as milliseconds.
            var milliseconds = timestamp > 253402300799 ? timestamp : timestamp * 1000;
            return milliseconds > 253402300799999 ? null : DateTime.UnixEpoch.AddMilliseconds(milliseconds);
        }
    }

    private string GetString(string property)
    {
        return Entry[property] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
    }

    private long? GetNumber(string property)
    {
        return Entry[property] is JsonValue value && value.TryGetValue<long>(out var number) ? number : null;
    }
}
