using System;
using System.Collections.Generic;

namespace PaGetto.Core.Transfer;

/// <summary>
/// The <c>manifest.json</c> of a bundle: what it holds, with the checksum of every file in it.
/// </summary>
public class BundleManifest
{
    /// <summary>
    /// The format this version of PaGetto writes; it reads this one and earlier ones.
    /// </summary>
    public const int CurrentFormatVersion = 1;

    public int FormatVersion { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    /// <summary>
    /// The date the bundle holds the changes since, or null when it holds every selected version.
    /// </summary>
    public DateTime? ChangedSinceUtc { get; set; }

    public List<BundleFeed> Feeds { get; set; } = [];

    /// <summary>
    /// The selected versions left out because some of their content is not in the storage, as
    /// <c>feed: package version</c>.
    /// </summary>
    public List<string> Skipped { get; set; } = [];
}
