using System;

namespace PaGetto.Core.Configuration;

public class PaGettoOptions
{
    /// <summary>
    /// The removed top-level API key. Only bound so that startup validation can reject it:
    /// use <c>Authentication:ApiKeys</c> instead.
    /// </summary>
    [Obsolete("Use Authentication:ApiKeys.")]
    public string ApiKey { get; set; }

    /// <summary>
    /// The application root URL for usage in reverse proxy scenarios.
    /// </summary>
    public string PathBase { get; set; }

    /// <summary>
    /// The public base URL of the site (e.g. <c>https://packages.example.com</c>), for links in
    /// emails, which are sent outside a request and can't infer it. Not set: emails name pages
    /// without linking to them.
    /// </summary>
    public string PublicBaseUrl { get; set; }

    /// <summary>
    /// If enabled, the database will be updated at app startup by running
    /// Entity Framework migrations. This is not recommended in production.
    /// </summary>
    public bool RunMigrationsAtStartup { get; set; } = true;

    /// <summary>
    /// How PaGetto should interpret package deletion requests.
    /// </summary>
    public PackageDeletionBehavior PackageDeletionBehavior { get; set; } = PackageDeletionBehavior.Unlist;

    /// <summary>
    /// If enabled, pushing a package that already exists will replace the
    /// existing package.
    /// </summary>
    public PackageOverwriteAllowed AllowPackageOverwrites { get; set; } = PackageOverwriteAllowed.False;

    /// <summary>
    /// If true, disables package pushing, deleting, and re-listing.
    /// </summary>
    public bool IsReadOnlyMode { get; set; } = false;

    public const uint DefaultMaxPackageSizeMiB = 8192;

    /// <summary>
    /// The maximum package size in MiB, the default for feeds without their own limit.
    /// It also sets the server's request body limit. Leave it unset for the default of 8192 MiB (8 GiB).
    /// </summary>
    public uint? MaxPackageSizeMiB { get; set; }

    /// <summary>
    /// The old maximum package size setting in GiB. Only read when <see cref="MaxPackageSizeMiB"/> is not set.
    /// </summary>
    [Obsolete("Use MaxPackageSizeMiB.")]
    public uint? MaxPackageSizeGiB { get; set; }

    /// <summary>
    /// The configured maximum package size in MiB: <see cref="MaxPackageSizeMiB"/>, else the legacy
    /// <c>MaxPackageSizeGiB</c> converted to MiB, else <see cref="DefaultMaxPackageSizeMiB"/>.
    /// </summary>
#pragma warning disable CS0618 // The legacy GiB setting is still honored.
    public uint EffectiveMaxPackageSizeMiB => MaxPackageSizeMiB ?? MaxPackageSizeGiB * 1024 ?? DefaultMaxPackageSizeMiB;
#pragma warning restore CS0618

    /// <summary>
    /// The maximum number of package versions in a single registration page.
    /// Packages with more versions than this return a paged registration index,
    /// and clients fetch each page separately.
    /// </summary>
    public int RegistrationPageSize { get; set; } = 64;

    /// <summary>
    /// How long, in seconds, a mirrored feed keeps an upstream package listing (versions and
    /// metadata) in memory before asking the upstream again. 0 disables the cache.
    /// This is the default for feeds that don't override it in their settings.
    /// </summary>
    public int UpstreamListingCacheSeconds { get; set; } = 300;

    /// <summary>
    /// How long, in seconds, a mirrored feed keeps a mirror's whole index (such as the RubyGems
    /// <c>/versions</c>, a CRAN <c>PACKAGES.gz</c>, a VSIX gallery feed or a CocoaPods index shard)
    /// and the indexes it builds from them. 0 disables the cache. Null (the default) uses the
    /// feed's upstream listing cache duration. This is the default for feeds that don't override
    /// it in their settings.
    /// </summary>
    public int? UpstreamIndexCacheSeconds { get; set; }

    /// <summary>
    /// After how many days without a download a package version stored from a mirror is removed;
    /// it is mirrored again when it is next requested. 0 (the default) keeps them forever. This is
    /// the default for feeds that don't override it in their settings.
    /// </summary>
    public int MirrorCacheRetentionDays { get; set; }

    /// <summary>
    /// How much storage, in MiB, a feed's packages may use in total, counting published and
    /// mirrored versions; a push that would take a feed over it is refused. 0 (the default) means
    /// no quota. This is the default for feeds that don't override it in their settings.
    /// </summary>
    public uint StorageQuotaMiB { get; set; }

    /// <summary>
    /// For how many days a deleted package version stays in the recycle bin, from where an
    /// administrator can restore it, before it is purged. 0 (the default) removes deleted versions
    /// at once.
    /// </summary>
    public int RecycleBinRetentionDays { get; set; }

    /// <summary>
    /// The slug of the Terraform feed that the service discovery document at the host's root
    /// (<c>/.well-known/terraform.json</c>) points at, so module and provider addresses with this
    /// server's host name use it. Not set: the only Terraform feed, if there is exactly one. Other
    /// feeds are reached through a <c>host</c> block in the client's CLI configuration.
    /// </summary>
    public string TerraformRegistryFeed { get; set; }

    /// <summary>
    /// The folder of the extensions that add feed types, one subfolder each; a relative path is
    /// below the application's folder. Not set: <c>extensions</c>, if it exists. Extensions run with
    /// all of PaGetto's rights, so only administrators may be able to write to it.
    /// </summary>
    public string ExtensionsPath { get; set; }

    public RetentionOptions Retention { get; set; }

    public DatabaseOptions Database { get; set; }

    public StorageOptions Storage { get; set; }

    public SearchOptions Search { get; set; }

    public HealthCheckOptions HealthCheck { get; set; } = new();

    public PrometheusOptions Prometheus { get; set; } = new();

    public StatisticsOptions Statistics { get; set; } = new();

    public CorsPolicyOptions Cors { get; set; } = new();

    public SecurityHeadersOptions SecurityHeaders { get; set; } = new();

    public RequestRateLimitOptions RequestRateLimit { get; set; } = new();

    public ProxyTrustOptions ForwardedHeaders { get; set; } = new();

    public KeyProtectionOptions DataProtection { get; set; } = new();

    public NugetAuthenticationOptions Authentication { get; set; }

    public EmailOptions Email { get; set; }

    public PatExpiryNotificationOptions PatExpiryNotification { get; set; }

    public AuditOptions Audit { get; set; } = new();

    public VulnerabilityScanningOptions VulnerabilityScanning { get; set; } = new();

    public MaliciousPackageOptions MaliciousPackages { get; set; } = new();

    public UpdateCheckOptions UpdateCheck { get; set; } = new();
}
