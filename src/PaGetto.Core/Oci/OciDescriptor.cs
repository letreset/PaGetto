using System.Collections.Generic;

namespace PaGetto.Core.Oci;

/// <summary>
/// A reference from a manifest to content: its config, a layer, a manifest of an index or its subject.
/// </summary>
public class OciDescriptor
{
    public string MediaType { get; init; }

    public string Digest { get; init; }

    public long Size { get; init; }

    /// <summary>
    /// The type of the artifact the referenced manifest describes, if it says so.
    /// </summary>
    public string ArtifactType { get; init; }

    /// <summary>
    /// The platform of a manifest of an index, e.g. <c>linux/arm64/v8</c>, or null.
    /// </summary>
    public string Platform { get; init; }

    public IReadOnlyDictionary<string, string> Annotations { get; init; } = new Dictionary<string, string>();
}
