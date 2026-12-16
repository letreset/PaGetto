using System.Collections.Generic;

namespace PaGetto.Core.Replication;

public class InventoryPackage
{
    /// <summary>
    /// The package as the feed stores it (the id of a NuGet package).
    /// </summary>
    public string Name { get; set; }

    /// <summary>
    /// The package's tags with the version each points to.
    /// </summary>
    public Dictionary<string, string> Tags { get; set; } = [];

    /// <summary>
    /// The versions, oldest first.
    /// </summary>
    public List<InventoryVersion> Versions { get; set; } = [];
}
