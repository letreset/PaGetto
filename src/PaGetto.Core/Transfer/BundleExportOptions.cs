using System;
using System.Collections.Generic;

namespace PaGetto.Core.Transfer;

/// <summary>
/// Which versions an export puts into a bundle. Every condition that is set must match.
/// </summary>
public class BundleExportOptions
{
    /// <summary>
    /// The slugs of the feeds; empty for every feed that is not a group.
    /// </summary>
    public IReadOnlyCollection<string> Feeds { get; init; } = [];

    /// <summary>
    /// The packages, regardless of case; empty for every package.
    /// </summary>
    public IReadOnlyCollection<string> Packages { get; init; } = [];

    /// <summary>
    /// Only versions stored or changed at or after this time; null for every version.
    /// </summary>
    public DateTime? ChangedSinceUtc { get; init; }
}
