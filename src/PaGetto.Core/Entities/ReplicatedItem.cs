using System;

namespace PaGetto.Core.Entities;

/// <summary>
/// A version or tag of a replicated feed as the last replication saw it at the source. The next
/// one compares with it, so only what changed at the source since then is copied, and only what
/// was at the source before is deleted.
/// </summary>
public class ReplicatedItem
{
    public int Key { get; set; }

    public Guid FeedId { get; set; }

    public ReplicatedItemKind Kind { get; set; }

    /// <summary>
    /// The package's stored name.
    /// </summary>
    public string Name { get; set; }

    /// <summary>
    /// The lowercased version, or the tag's name.
    /// </summary>
    public string Item { get; set; }

    /// <summary>
    /// The version's fingerprint, or the version a tag points to.
    /// </summary>
    public string Value { get; set; }

    public bool Listed { get; set; }
}
