using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using PaGetto.Core.Entities;
using PaGetto.Core.FeedTypes;

namespace PaGetto.Core.Replication;

/// <summary>
/// Every version and tag of a feed, as <c>GET {feed}/api/v1/replication/inventory</c> answers it.
/// </summary>
public class FeedInventory
{
    /// <summary>
    /// The version of the format and of how fingerprints are made; servers with different ones
    /// can't replicate.
    /// </summary>
    public const int CurrentFormatVersion = 1;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public int FormatVersion { get; set; }

    [JsonConverter(typeof(FeedTypeJsonConverter))]
    public FeedType Type { get; set; }

    public List<InventoryPackage> Packages { get; set; } = [];
}
