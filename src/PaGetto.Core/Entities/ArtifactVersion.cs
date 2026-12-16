using System;
using System.Collections.Generic;

namespace PaGetto.Core.Entities;

/// <summary>
/// One version of an <see cref="Artifact"/>.
/// </summary>
public class ArtifactVersion
{
    public int Key { get; set; }

    public int ArtifactKey { get; set; }
    public Artifact Artifact { get; set; }

    /// <summary>
    /// The version as it was published.
    /// </summary>
    public string Version { get; set; }

    /// <summary>
    /// The lowercased version. Unique within the artifact, and used in storage paths.
    /// </summary>
    public string NormalizedVersion { get; set; }

    public bool IsPrerelease { get; set; }

    /// <summary>
    /// False for a version that was withdrawn but is still downloadable (a retracted pub version).
    /// </summary>
    public bool Listed { get; set; }

    public string Description { get; set; }

    /// <summary>
    /// The version's manifest as JSON, in the shape its ecosystem's API returns it (the pubspec for pub).
    /// </summary>
    public string MetadataJson { get; set; }

    /// <summary>
    /// The lowercase hex SHA-256 of the archive. Null for a version made of several <see cref="Files"/>.
    /// </summary>
    public string ContentHash { get; set; }

    /// <summary>
    /// The length of the archive in bytes, or the total length of the <see cref="Files"/>.
    /// </summary>
    public long Size { get; set; }

    public long Downloads { get; set; }

    /// <summary>
    /// When the version was last downloaded, or null if it hasn't been since this was recorded.
    /// A version stored from a mirror that isn't downloaded for the feed's
    /// <see cref="Feed.MirrorCacheRetentionDays"/> is removed.
    /// </summary>
    public DateTime? LastDownloadedAtUtc { get; set; }
    public bool HasReadme { get; set; }

    /// <summary>
    /// The upstream source the version was mirrored from, or null for a published version.
    /// </summary>
    public string CachedFrom { get; set; }

    public DateTime Published { get; set; }

    /// <summary>
    /// When the version was stored or last changed (listed, unlisted, its metadata, files or tags),
    /// for exporting the changes since a date (see <see cref="Transfer.BundleService"/>).
    /// </summary>
    public DateTime ChangedAtUtc { get; set; }

    /// <summary>
    /// When the version was last matched against the vulnerability database, or null if it hasn't
    /// been yet. Versions that were never scanned, or not for a while, are scanned in the background.
    /// </summary>
    public DateTime? VulnerabilitiesScannedAtUtc { get; set; }

    /// <summary>
    /// When the version was quarantined, or null if it is not. A quarantined version is stored but
    /// neither served nor listed (see <see cref="Quarantine.QuarantineService"/>).
    /// </summary>
    public DateTime? QuarantinedAtUtc { get; set; }

    /// <summary>
    /// Why the version is quarantined, e.g. the advisory of the policy it fails.
    /// </summary>
    public string QuarantineReason { get; set; }

    /// <summary>
    /// When an administrator released the version from quarantine. The feed's policies are no
    /// longer applied to a released version.
    /// </summary>
    public DateTime? QuarantineReleasedAtUtc { get; set; }

    /// <summary>
    /// When the version was moved to the recycle bin, or null if it was not. A deleted version
    /// keeps its row and content until it is restored or purged, but it is neither served nor
    /// listed (see <see cref="RecycleBin.RecycleBinService"/>).
    /// </summary>
    public DateTime? DeletedAtUtc { get; set; }

    /// <summary>
    /// Who moved the version to the recycle bin: a username, or the job that removed it.
    /// </summary>
    public string DeletedBy { get; set; }

    /// <summary>
    /// The files of the version, for ecosystems whose versions have several (Maven). Empty otherwise.
    /// </summary>
    public List<ArtifactFile> Files { get; set; }
}
