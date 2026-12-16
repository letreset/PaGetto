using System;
using System.Collections.Generic;
using PaGetto.Core.Configuration;

namespace PaGetto.Core.Entities;

public class Feed
{
    public const string DefaultSlug = "default";
    public static readonly Guid DefaultId = new("00000000-0000-0000-0000-000000000001");

    public Guid Id { get; set; }
    public string Slug { get; set; }
    public string Name { get; set; }
    public string Description { get; set; }
    public int SortOrder { get; set; }

    /// <summary>
    /// The package ecosystem the feed serves. Set when the feed is created and never changed.
    /// </summary>
    public FeedType Type { get; set; }

    /// <summary>
    /// Whether the feed is a group: it stores no packages of its own and serves those of its
    /// <see cref="GroupMembers"/> under one URL. Set when the feed is created and never changed.
    /// </summary>
    public bool IsGroup { get; set; }

    /// <summary>
    /// The member of a group feed that receives what is pushed to the group, and from which
    /// unlisting and deleting through the group remove; null when the group refuses them.
    /// </summary>
    public Guid? PushTargetFeedId { get; set; }

    // Per-feed overrides — null means "use global default"
    public PackageOverwriteAllowed? AllowPackageOverwrites { get; set; }
    public PackageDeletionBehavior? PackageDeletionBehavior { get; set; }
    public bool? IsReadOnlyMode { get; set; }
    public uint? MaxPackageSizeMiB { get; set; }

    /// <summary>
    /// How much storage, in MiB, the feed's packages may use in total; a push that would take the
    /// feed over it is refused. 0 means no quota; null uses
    /// <see cref="Configuration.PaGettoOptions.StorageQuotaMiB"/>.
    /// </summary>
    public uint? StorageQuotaMiB { get; set; }
    public int? RetentionMaxMajorVersions { get; set; }
    public int? RetentionMaxMinorVersions { get; set; }
    public int? RetentionMaxPatchVersions { get; set; }
    public int? RetentionMaxPrereleaseVersions { get; set; }
    public bool? RetentionDeletePrereleasesOfOlderMajors { get; set; }
    public int? UpstreamListingCacheSeconds { get; set; }

    /// <summary>
    /// How long, in seconds, a whole index read from a mirror (such as the RubyGems <c>/versions</c>
    /// or a CRAN <c>PACKAGES.gz</c>) and the feed's indexes built from it are kept. 0 turns their
    /// cache off; null uses <see cref="Configuration.PaGettoOptions.UpstreamIndexCacheSeconds"/>.
    /// </summary>
    public int? UpstreamIndexCacheSeconds { get; set; }

    /// <summary>
    /// After how many days without a download a version stored from a mirror is removed; it is
    /// mirrored again when it is next requested. 0 keeps them; null uses
    /// <see cref="Configuration.PaGettoOptions.MirrorCacheRetentionDays"/>.
    /// </summary>
    public int? MirrorCacheRetentionDays { get; set; }

    /// <summary>
    /// Whether versions that the malicious packages data lists are refused from the feed's mirrors;
    /// null uses <see cref="Configuration.MaliciousPackageOptions.Enabled"/>.
    /// </summary>
    public bool? BlockMaliciousPackages { get; set; }

    /// <summary>
    /// Versions with a known vulnerability of this severity or higher are quarantined, and new
    /// versions wait in quarantine for their first scan; null for no such policy.
    /// </summary>
    public VulnerabilitySeverity? QuarantineSeverity { get; set; }

    /// <summary>
    /// Whether versions that the malicious packages data lists are quarantined, including versions
    /// published to the feed.
    /// </summary>
    public bool QuarantineMaliciousPackages { get; set; }

    /// <summary>
    /// The URL that is sent a POST for every package published, unlisted, relisted or deleted in
    /// the feed, or null for none.
    /// </summary>
    public string WebhookUrl { get; set; }

    /// <summary>
    /// The secret the webhook's body is signed with (HMAC-SHA256, in <c>X-PaGetto-Signature</c>), or null.
    /// </summary>
    public string WebhookSecret { get; set; }

    /// <summary>
    /// Whether the feed follows a feed on another PaGetto server or sends its changes to one
    /// (see <see cref="Replication.FeedReplicator"/>); null for neither.
    /// </summary>
    public ReplicationMode? ReplicationMode { get; set; }

    /// <summary>
    /// The URL of the feed on the other server, e.g. <c>https://packages.example.com/feeds/internal</c>.
    /// </summary>
    public string ReplicationUrl { get; set; }

    /// <summary>
    /// The username sent to the other server with <see cref="ReplicationToken"/> as the password,
    /// or null to send the token as an API key.
    /// </summary>
    public string ReplicationUsername { get; set; }

    /// <summary>
    /// The token (or API key or password) sent to the other server.
    /// </summary>
    public string ReplicationToken { get; set; }

    /// <summary>
    /// How often the feed is compared with the other server's in full, or null for
    /// <see cref="Replication.FeedReplicator.DefaultIntervalMinutes"/>.
    /// </summary>
    public int? ReplicationIntervalMinutes { get; set; }

    /// <summary>
    /// The secret of the other feed's webhook, which starts a replication of a feed that follows it;
    /// null to refuse webhooks.
    /// </summary>
    public string ReplicationWebhookSecret { get; set; }

    /// <summary>
    /// When the feed was last replicated, whether that succeeded or not.
    /// </summary>
    public DateTime? ReplicationLastRunUtc { get; set; }

    /// <summary>
    /// What the last replication did, or why it failed.
    /// </summary>
    public string ReplicationLastResult { get; set; }

    public bool ReplicationLastFailed { get; set; }

    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }

    /// <summary>
    /// Goes up by one whenever a package of a feed that is not a NuGet feed changes. Indexes built
    /// from all of the feed's packages are cached under it (see
    /// <see cref="Artifacts.ArtifactIndexCache"/>), so a change makes the next request build them again.
    /// </summary>
    public long ArtifactRevision { get; set; }

    public List<Package> Packages { get; set; }
    public List<FeedPermission> Permissions { get; set; }
    public List<FeedMirror> Mirrors { get; set; } = [];

    /// <summary>
    /// The members of a group feed, in any order; <see cref="FeedGroupMember.SortOrder"/> is theirs.
    /// </summary>
    public List<FeedGroupMember> GroupMembers { get; set; } = [];
}