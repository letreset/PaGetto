using System.Collections.Generic;
using System.Text.Json.Serialization;
using PaGetto.Core.Entities;
using PaGetto.Core.FeedTypes;

namespace PaGetto.Core.Transfer;

/// <summary>
/// The packages of one feed in a bundle.
/// </summary>
public class BundleFeed
{
    public string Slug { get; set; }

    public string Name { get; set; }

    public string Description { get; set; }

    [JsonConverter(typeof(FeedTypeJsonConverter))]
    public FeedType Type { get; set; }

    public List<BundlePackage> Packages { get; set; } = [];

    /// <summary>
    /// The configs and layers the images of an OCI feed need. Their name is their digest.
    /// </summary>
    public List<BundleContent> Blobs { get; set; } = [];
}
