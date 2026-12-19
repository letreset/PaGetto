using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using PaGetto.Core.Authentication;
using PaGetto.Core.Configuration;
using PaGetto.Core.Entities;
using PaGetto.Core.Feeds;
using PaGetto.Core.Replication;
using PaGetto.Core.Retention;
using PaGetto.Web.Audit;
using PaGetto.Web.Localization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;

namespace PaGetto.Web.Pages.Admin;

[Authorize(AuthenticationSchemes = Core.Authentication.AuthenticationConstants.CookieScheme)]
public class FeedSettingsModel : PageModel
{
    private readonly IFeedService _feedService;
    private readonly IUserService _userService;
    private readonly WebAuditLog _audit;
    private readonly IFeedStorageUsageService _storageUsage;
    private readonly RetentionCleaner _retention;
    private readonly FeedReplicator _replicator;
    private readonly ReplicationTrigger _replicationTrigger;
    private readonly IStringLocalizer<UiText> _text;

    public FeedSettingsModel(
        IFeedService feedService,
        IUserService userService,
        IOptions<PaGettoOptions> options,
        WebAuditLog audit,
        IFeedStorageUsageService storageUsage,
        RetentionCleaner retention,
        FeedReplicator replicator,
        ReplicationTrigger replicationTrigger,
        IStringLocalizer<UiText> text)
    {
        _feedService = feedService ?? throw new ArgumentNullException(nameof(feedService));
        _userService = userService ?? throw new ArgumentNullException(nameof(userService));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _storageUsage = storageUsage ?? throw new ArgumentNullException(nameof(storageUsage));
        _retention = retention ?? throw new ArgumentNullException(nameof(retention));
        _replicator = replicator ?? throw new ArgumentNullException(nameof(replicator));
        _replicationTrigger = replicationTrigger ?? throw new ArgumentNullException(nameof(replicationTrigger));
        _text = text ?? throw new ArgumentNullException(nameof(text));
        GlobalOptions = options?.Value ?? throw new ArgumentNullException(nameof(options));
    }

    public PaGettoOptions GlobalOptions { get; }

    public Feed Feed { get; set; }

    // General
    [BindProperty]
    public string Name { get; set; }

    [BindProperty]
    public string Description { get; set; }

    [BindProperty]
    public bool? IsReadOnlyMode { get; set; }

    [BindProperty]
    public bool UseGlobalReadOnly { get; set; }

    // Package behavior
    [BindProperty]
    public PackageOverwriteAllowed? AllowPackageOverwrites { get; set; }

    [BindProperty]
    public bool UseGlobalOverwrite { get; set; }

    [BindProperty]
    public PackageDeletionBehavior? PackageDeletionBehavior { get; set; }

    [BindProperty]
    public bool UseGlobalDeletion { get; set; }

    // Signed so that a negative value gets the range message instead of a binding error.
    [BindProperty]
    public int? MaxPackageSizeMiB { get; set; }

    [BindProperty]
    public bool UseGlobalMaxSize { get; set; }

    // Signed so that a negative value gets the range message instead of a binding error.
    [BindProperty]
    public int? StorageQuotaMiB { get; set; }

    [BindProperty]
    public bool UseGlobalStorageQuota { get; set; }

    /// <summary>
    /// The bytes the feed's packages use, shown next to the storage quota.
    /// </summary>
    public long UsedBytes { get; set; }

    /// <summary>
    /// The versions the next retention cleanup would remove with the posted settings, or null
    /// when no preview was asked for.
    /// </summary>
    public IReadOnlyList<RetentionCandidate> RetentionPreview { get; set; }

    // Retention
    [BindProperty]
    public int? RetentionMaxMajorVersions { get; set; }

    [BindProperty]
    public bool UseGlobalRetentionMajor { get; set; }

    [BindProperty]
    public int? RetentionMaxMinorVersions { get; set; }

    [BindProperty]
    public bool UseGlobalRetentionMinor { get; set; }

    [BindProperty]
    public int? RetentionMaxPatchVersions { get; set; }

    [BindProperty]
    public bool UseGlobalRetentionPatch { get; set; }

    [BindProperty]
    public int? RetentionMaxPrereleaseVersions { get; set; }

    [BindProperty]
    public bool UseGlobalRetentionPrerelease { get; set; }

    [BindProperty]
    public bool? RetentionDeletePrereleasesOfOlderMajors { get; set; }

    [BindProperty]
    public bool UseGlobalRetentionOlderMajorPrereleases { get; set; }

    // Mirrors, in priority order (the posted list order is the saved order)
    [BindProperty]
    public List<MirrorInput> Mirrors { get; set; } = [];

    [BindProperty]
    public int? UpstreamListingCacheSeconds { get; set; }

    [BindProperty]
    public bool UseGlobalListingCache { get; set; }

    [BindProperty]
    public int? UpstreamIndexCacheSeconds { get; set; }

    [BindProperty]
    public bool UseGlobalIndexCache { get; set; }

    [BindProperty]
    public int? MirrorCacheRetentionDays { get; set; }

    [BindProperty]
    public string WebhookUrl { get; set; }

    /// <summary>
    /// A new webhook secret; empty keeps the existing one, which is never shown.
    /// </summary>
    [BindProperty]
    [System.ComponentModel.DataAnnotations.MaxLength(256)]
    public string WebhookSecretNew { get; set; }

    [BindProperty]
    public bool RemoveWebhookSecret { get; set; }

    public bool HasWebhookSecret { get; set; }

    [BindProperty]
    public bool UseGlobalMirrorCacheRetention { get; set; }

    [BindProperty]
    public bool? BlockMaliciousPackages { get; set; }

    [BindProperty]
    public bool UseGlobalBlockMaliciousPackages { get; set; }

    /// <summary>
    /// Versions with a vulnerability of this severity or higher are quarantined; null for none.
    /// </summary>
    [BindProperty]
    public VulnerabilitySeverity? QuarantineSeverity { get; set; }

    [BindProperty]
    public bool QuarantineMaliciousPackages { get; set; }

    /// <summary>
    /// Whether the feed follows a feed on another server or is pushed to one; null for neither.
    /// </summary>
    [BindProperty]
    public ReplicationMode? ReplicationMode { get; set; }

    [BindProperty]
    public string ReplicationUrl { get; set; }

    [BindProperty]
    public string ReplicationUsername { get; set; }

    /// <summary>
    /// A new token; empty keeps the existing one, which is never shown.
    /// </summary>
    [BindProperty]
    public string ReplicationTokenNew { get; set; }

    [BindProperty]
    public int? ReplicationIntervalMinutes { get; set; }

    /// <summary>
    /// A new webhook secret; empty keeps the existing one, which is never shown.
    /// </summary>
    [BindProperty]
    public string ReplicationWebhookSecretNew { get; set; }

    /// <summary>
    /// Whether the next replication copies versions deleted from the target again.
    /// </summary>
    [BindProperty]
    public bool ReplicateEverything { get; set; }

    public bool HasReplicationToken { get; set; }
    public bool HasReplicationWebhookSecret { get; set; }

    /// <summary>
    /// The members of a group feed, in the order they are read.
    /// </summary>
    [BindProperty]
    public List<Guid> GroupMemberIds { get; set; } = [];

    /// <summary>
    /// The member a push to a group feed goes to; null makes the group read-only.
    /// </summary>
    [BindProperty]
    public Guid? PushTargetFeedId { get; set; }

    /// <summary>
    /// The feeds a group feed can contain: the other feeds of its type that are not groups.
    /// </summary>
    public List<Feed> GroupCandidates { get; set; } = [];

    public string SuccessMessage { get; set; }
    public string ErrorMessage { get; set; }

    private Guid GetUserId()
    {
        var claim = User.FindFirst(ClaimTypes.NameIdentifier);
        return claim != null && Guid.TryParse(claim.Value, out var id) ? id : Guid.Empty;
    }

    private async Task<bool> IsCurrentUserAdminAsync(CancellationToken cancellationToken)
    {
        var userId = GetUserId();
        if (userId == Guid.Empty) return false;
        return await _userService.IsAdminAsync(userId, cancellationToken);
    }

    private void PopulateFromFeed(Feed feed)
    {
        Name = feed.Name;
        Description = feed.Description;

        UseGlobalReadOnly = !feed.IsReadOnlyMode.HasValue;
        IsReadOnlyMode = feed.IsReadOnlyMode;

        UseGlobalOverwrite = !feed.AllowPackageOverwrites.HasValue;
        AllowPackageOverwrites = feed.AllowPackageOverwrites;

        UseGlobalDeletion = !feed.PackageDeletionBehavior.HasValue;
        PackageDeletionBehavior = feed.PackageDeletionBehavior;

        UseGlobalMaxSize = !feed.MaxPackageSizeMiB.HasValue;
        MaxPackageSizeMiB = (int?)feed.MaxPackageSizeMiB;

        UseGlobalStorageQuota = !feed.StorageQuotaMiB.HasValue;
        StorageQuotaMiB = (int?)feed.StorageQuotaMiB;

        UseGlobalRetentionMajor = !feed.RetentionMaxMajorVersions.HasValue;
        RetentionMaxMajorVersions = feed.RetentionMaxMajorVersions;

        UseGlobalRetentionMinor = !feed.RetentionMaxMinorVersions.HasValue;
        RetentionMaxMinorVersions = feed.RetentionMaxMinorVersions;

        UseGlobalRetentionPatch = !feed.RetentionMaxPatchVersions.HasValue;
        RetentionMaxPatchVersions = feed.RetentionMaxPatchVersions;

        UseGlobalRetentionPrerelease = !feed.RetentionMaxPrereleaseVersions.HasValue;
        RetentionMaxPrereleaseVersions = feed.RetentionMaxPrereleaseVersions;

        UseGlobalRetentionOlderMajorPrereleases = !feed.RetentionDeletePrereleasesOfOlderMajors.HasValue;
        RetentionDeletePrereleasesOfOlderMajors = feed.RetentionDeletePrereleasesOfOlderMajors;

        UseGlobalListingCache = !feed.UpstreamListingCacheSeconds.HasValue;
        UpstreamListingCacheSeconds = feed.UpstreamListingCacheSeconds;

        UseGlobalIndexCache = !feed.UpstreamIndexCacheSeconds.HasValue;
        UpstreamIndexCacheSeconds = feed.UpstreamIndexCacheSeconds;

        UseGlobalMirrorCacheRetention = !feed.MirrorCacheRetentionDays.HasValue;
        MirrorCacheRetentionDays = feed.MirrorCacheRetentionDays;

        UseGlobalBlockMaliciousPackages = !feed.BlockMaliciousPackages.HasValue;
        BlockMaliciousPackages = feed.BlockMaliciousPackages;
        QuarantineSeverity = feed.QuarantineSeverity;
        QuarantineMaliciousPackages = feed.QuarantineMaliciousPackages;

        WebhookUrl = feed.WebhookUrl;
        WebhookSecretNew = null;
        RemoveWebhookSecret = false;

        ReplicationMode = feed.ReplicationMode;
        ReplicationUrl = feed.ReplicationUrl;
        ReplicationUsername = feed.ReplicationUsername;
        ReplicationTokenNew = null;
        ReplicationIntervalMinutes = feed.ReplicationIntervalMinutes;
        ReplicationWebhookSecretNew = null;
        ReplicateEverything = false;

        // Secrets (Password/Token) are NOT populated; use the "leave blank to keep" pattern
        Mirrors = feed.Mirrors
            .OrderBy(m => m.SortOrder)
            .Select(m => new MirrorInput
            {
                Id = m.Id,
                Enabled = m.Enabled,
                PackageSource = m.PackageSource,
                Legacy = m.Legacy,
                DownloadTimeoutSeconds = m.DownloadTimeoutSeconds,
                MaxRetries = m.MaxRetries,
                AuthType = m.AuthType,
                AuthUsername = m.AuthUsername,
                AuthCustomHeaders = m.AuthCustomHeaders,
            })
            .ToList();

        SetSecretIndicators(feed);
    }

    // The "a password/token is set" hints come from the stored mirrors, never from the form.
    private void SetSecretIndicators(Feed feed)
    {
        HasWebhookSecret = !string.IsNullOrEmpty(feed.WebhookSecret);
        HasReplicationToken = !string.IsNullOrEmpty(feed.ReplicationToken);
        HasReplicationWebhookSecret = !string.IsNullOrEmpty(feed.ReplicationWebhookSecret);

        foreach (var input in Mirrors)
        {
            var existing = feed.Mirrors.FirstOrDefault(m => m.Id == input.Id);
            input.HasAuthPassword = !string.IsNullOrEmpty(existing?.AuthPassword);
            input.HasAuthToken = !string.IsNullOrEmpty(existing?.AuthToken);
        }
    }

    private bool TryValidateMirror(MirrorInput input, int position, out string error)
    {
        if (!Uri.TryCreate(input.PackageSource?.Trim(), UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            error = _text["Mirror {0}: the package source must be an absolute http(s) URL.", position];
            return false;
        }

        if (!string.IsNullOrWhiteSpace(input.AuthCustomHeaders)
            && !TryValidateCustomHeaders(input.AuthCustomHeaders.Trim(), out var headersError))
        {
            error = _text["Mirror {0}: {1}", position, headersError];
            return false;
        }

        error = null;
        return true;
    }

    /// <summary>
    /// Applies the posted mirror list to the feed: posted rows are updated or added in list order,
    /// and stored mirrors missing from the list are removed.
    /// </summary>
    private async Task ApplyMirrorsAsync()
    {
        var existing = Feed.Mirrors.ToDictionary(m => m.Id);
        var mirrors = new List<FeedMirror>();

        for (var i = 0; i < Mirrors.Count; i++)
        {
            var input = Mirrors[i];

            // An id that doesn't belong to this feed is treated as a new mirror, so secrets
            // can never be carried over from another feed's mirror.
            var mirror = input.Id is int id && existing.Remove(id, out var stored)
                ? stored
                : new FeedMirror();

            mirror.SortOrder = i;
            mirror.Enabled = input.Enabled;
            mirror.PackageSource = input.PackageSource.Trim();
            mirror.Legacy = input.Legacy;
            mirror.DownloadTimeoutSeconds = input.DownloadTimeoutSeconds;
            mirror.MaxRetries = input.MaxRetries;
            mirror.AuthType = input.AuthType;
            mirror.AuthUsername = string.IsNullOrWhiteSpace(input.AuthUsername) ? null : input.AuthUsername.Trim();
            mirror.AuthCustomHeaders = string.IsNullOrWhiteSpace(input.AuthCustomHeaders) ? null : input.AuthCustomHeaders.Trim();

            // Only overwrite secrets if a new value was provided; leave blank to keep existing
            if (!string.IsNullOrEmpty(input.AuthPasswordNew))
            {
                mirror.AuthPassword = input.AuthPasswordNew;
                await _audit.AdminAsync(HttpContext, "feed_mirror_credentials_changed", Feed.Slug, $"source={mirror.PackageSource} secret=password");
            }

            if (!string.IsNullOrEmpty(input.AuthTokenNew))
            {
                mirror.AuthToken = input.AuthTokenNew;
                await _audit.AdminAsync(HttpContext, "feed_mirror_credentials_changed", Feed.Slug, $"source={mirror.PackageSource} secret=token");
            }

            mirrors.Add(mirror);
        }

        foreach (var removed in existing.Values)
            Feed.Mirrors.Remove(removed);

        foreach (var mirror in mirrors.Where(m => !Feed.Mirrors.Contains(m)))
            Feed.Mirrors.Add(mirror);
    }

    /// <summary>
    /// Applies the posted replication settings to the feed.
    /// </summary>
    /// <returns>True if the feed is replicated with another feed, or in another direction, than before.</returns>
    private bool ApplyReplication()
    {
        var (mode, url) = (Feed.ReplicationMode, Feed.ReplicationUrl);

        Feed.ReplicationMode = ReplicationMode;
        if (ReplicationMode == null)
        {
            Feed.ReplicationUrl = null;
            Feed.ReplicationUsername = null;
            Feed.ReplicationToken = null;
            Feed.ReplicationIntervalMinutes = null;
            Feed.ReplicationWebhookSecret = null;
            Feed.ReplicationLastRunUtc = null;
            Feed.ReplicationLastResult = null;
            Feed.ReplicationLastFailed = false;
            return mode != null;
        }

        Feed.ReplicationUrl = ReplicationUrl.Trim();
        Feed.ReplicationUsername = string.IsNullOrWhiteSpace(ReplicationUsername) ? null : ReplicationUsername.Trim();
        Feed.ReplicationIntervalMinutes = ReplicationIntervalMinutes;

        // The stored token is for the server it was entered for, and isn't sent to another one.
        if (!string.IsNullOrEmpty(ReplicationTokenNew))
        {
            Feed.ReplicationToken = ReplicationTokenNew.Trim();
        }
        else if (url != Feed.ReplicationUrl)
        {
            Feed.ReplicationToken = null;
        }

        if (ReplicationMode != Core.Entities.ReplicationMode.Pull)
        {
            Feed.ReplicationWebhookSecret = null;
        }
        else if (!string.IsNullOrEmpty(ReplicationWebhookSecretNew))
        {
            Feed.ReplicationWebhookSecret = ReplicationWebhookSecretNew;
        }

        return mode != Feed.ReplicationMode || url != Feed.ReplicationUrl;
    }

    private static readonly HashSet<string> _blockedHeaderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Authorization", "Cookie", "Host", "Content-Length", "Transfer-Encoding",
        "Connection", "Upgrade", "Proxy-Authorization", "Set-Cookie"
    };

    private bool TryValidateCustomHeaders(string json, out string error)
    {
        Dictionary<string, string> headers;
        try
        {
            headers = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
        }
        catch (JsonException)
        {
            error = _text["Custom headers must be valid JSON (e.g. {0}).", "{\"X-My-Header\": \"value\"}"];
            return false;
        }

        if (headers == null)
        {
            error = _text["Custom headers must be a JSON object."];
            return false;
        }

        foreach (var name in headers.Keys)
        {
            if (_blockedHeaderNames.Contains(name))
            {
                error = _text["Custom headers may not include the security-sensitive header '{0}'.", name];
                return false;
            }
        }

        error = null;
        return true;
    }

    public async Task<IActionResult> OnGetAsync(string slug, CancellationToken cancellationToken)
    {
        if (!await IsCurrentUserAdminAsync(cancellationToken))
            return RedirectToPage("/Index");

        Feed = await _feedService.GetFeedBySlugAsync(slug, cancellationToken);
        if (Feed == null) return NotFound();

        UsedBytes = await _storageUsage.GetUsedBytesAsync(Feed.Id, cancellationToken);

        PopulateFromFeed(Feed);
        if (Feed.IsGroup)
        {
            GroupMemberIds = (await _feedService.GetGroupMembersAsync(Feed, cancellationToken)).Select(f => f.Id).ToList();
            PushTargetFeedId = Feed.PushTargetFeedId;
            await LoadGroupCandidatesAsync(cancellationToken);
        }

        return Page();
    }

    private async Task LoadGroupCandidatesAsync(CancellationToken cancellationToken)
    {
        GroupCandidates = (await _feedService.GetAllFeedsAsync(cancellationToken))
            .Where(f => !f.IsGroup && f.Id != Feed.Id && f.Type == Feed.Type)
            .ToList();
    }

    /// <summary>
    /// Saves a group feed: its name, description, members and push target. A group has none of
    /// the other settings, since it stores nothing itself.
    /// </summary>
    private async Task<IActionResult> SaveGroupAsync(CancellationToken cancellationToken)
    {
        ModelState.Clear();
        await LoadGroupCandidatesAsync(cancellationToken);

        if (string.IsNullOrWhiteSpace(Name) || Name.Length > 256)
        {
            ErrorMessage = _text["Name is required and must be at most 256 characters."];
            return Page();
        }

        Feed.Name = Name.Trim();
        Feed.Description = string.IsNullOrWhiteSpace(Description) ? null : Description.Trim();

        try
        {
            // Saves the name and description too, or nothing when the members are refused.
            await _feedService.SetGroupMembersAsync(Feed, GroupMemberIds, PushTargetFeedId, cancellationToken);
        }
        catch (ArgumentException ex)
        {
            ErrorMessage = ex.Message;
            return Page();
        }

        var target = GroupCandidates.FirstOrDefault(f => f.Id == Feed.PushTargetFeedId)?.Slug ?? "none";
        await _audit.AdminAsync(HttpContext, "feed_settings_updated", Feed.Slug, $"members={GroupMemberIds.Distinct().Count()} push_target={target}");

        SuccessMessage = _text["Settings saved."];
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(string slug, CancellationToken cancellationToken)
    {
        if (!await IsCurrentUserAdminAsync(cancellationToken))
            return RedirectToPage("/Index");

        Feed = await _feedService.GetFeedBySlugAsync(slug, cancellationToken);
        if (Feed == null) return NotFound();

        UsedBytes = await _storageUsage.GetUsedBytesAsync(Feed.Id, cancellationToken);

        if (Feed.IsGroup)
            return await SaveGroupAsync(cancellationToken);

        if (string.IsNullOrWhiteSpace(Name) || Name.Length > 256)
        {
            ErrorMessage = _text["Name is required and must be at most 256 characters."];
            PopulateFromFeed(Feed);
            return Page();
        }

        ValidateNumbers();
        if (!ModelState.IsValid)
        {
            ErrorMessage = _text["Some settings are invalid, nothing was saved. See the messages next to the fields."];
            SetSecretIndicators(Feed);
            return Page();
        }

        // Validate every mirror before touching the feed. On failure the posted form is shown
        // again as-is, so the admin doesn't lose edits to the mirror list.
        for (var i = 0; i < Mirrors.Count; i++)
        {
            if (!TryValidateMirror(Mirrors[i], i + 1, out var mirrorError))
            {
                ErrorMessage = mirrorError;
                SetSecretIndicators(Feed);
                return Page();
            }
        }

        Feed.Name = Name.Trim();
        Feed.Description = string.IsNullOrWhiteSpace(Description) ? null : Description.Trim();

        Feed.IsReadOnlyMode = UseGlobalReadOnly ? null : IsReadOnlyMode;
        Feed.AllowPackageOverwrites = UseGlobalOverwrite ? null : AllowPackageOverwrites;
        Feed.PackageDeletionBehavior = UseGlobalDeletion ? null : PackageDeletionBehavior;
        Feed.MaxPackageSizeMiB = UseGlobalMaxSize ? null : (uint?)MaxPackageSizeMiB;
        Feed.StorageQuotaMiB = UseGlobalStorageQuota ? null : (uint?)StorageQuotaMiB;

        Feed.RetentionMaxMajorVersions = UseGlobalRetentionMajor ? null : RetentionMaxMajorVersions;
        Feed.RetentionMaxMinorVersions = UseGlobalRetentionMinor ? null : RetentionMaxMinorVersions;
        Feed.RetentionMaxPatchVersions = UseGlobalRetentionPatch ? null : RetentionMaxPatchVersions;
        Feed.RetentionMaxPrereleaseVersions = UseGlobalRetentionPrerelease ? null : RetentionMaxPrereleaseVersions;
        Feed.RetentionDeletePrereleasesOfOlderMajors = UseGlobalRetentionOlderMajorPrereleases ? null : RetentionDeletePrereleasesOfOlderMajors;

        Feed.UpstreamListingCacheSeconds = UseGlobalListingCache ? null : UpstreamListingCacheSeconds;
        Feed.UpstreamIndexCacheSeconds = UseGlobalIndexCache ? null : UpstreamIndexCacheSeconds;
        Feed.MirrorCacheRetentionDays = UseGlobalMirrorCacheRetention ? null : MirrorCacheRetentionDays;
        Feed.BlockMaliciousPackages = UseGlobalBlockMaliciousPackages ? null : BlockMaliciousPackages;
        Feed.QuarantineSeverity = QuarantineSeverity is VulnerabilitySeverity.Unknown ? null : QuarantineSeverity;
        Feed.QuarantineMaliciousPackages = QuarantineMaliciousPackages;

        Feed.WebhookUrl = string.IsNullOrWhiteSpace(WebhookUrl) ? null : WebhookUrl.Trim();
        if (Feed.WebhookUrl == null || RemoveWebhookSecret)
        {
            Feed.WebhookSecret = null;
        }
        else if (!string.IsNullOrEmpty(WebhookSecretNew))
        {
            Feed.WebhookSecret = WebhookSecretNew;
        }

        await ApplyMirrorsAsync();
        var replicatesAnother = ApplyReplication();

        await _feedService.UpdateFeedAsync(Feed, cancellationToken);
        if (replicatesAnother || ReplicateEverything)
        {
            await _replicator.ForgetAsync(Feed.Id, cancellationToken);
        }

        if (Feed.ReplicationMode is { } replicationMode)
        {
            _replicationTrigger.Request(Feed.Slug, replicationMode);
        }

        await _audit.AdminAsync(HttpContext, "feed_settings_updated", Feed.Slug, $"mirrors={Feed.Mirrors.Count} replication={Feed.ReplicationMode?.ToString() ?? "none"}");

        SuccessMessage = _text["Settings saved."];
        PopulateFromFeed(Feed);
        return Page();
    }

    /// <summary>
    /// Lists what the next retention cleanup would remove with the retention settings of the
    /// posted form, without saving them or removing anything. The form comes back as posted.
    /// </summary>
    public async Task<IActionResult> OnPostPreviewRetentionAsync(string slug, CancellationToken cancellationToken)
    {
        if (!await IsCurrentUserAdminAsync(cancellationToken))
            return RedirectToPage("/Index");

        Feed = await _feedService.GetFeedBySlugAsync(slug, cancellationToken);
        if (Feed == null || Feed.IsGroup) return NotFound();

        UsedBytes = await _storageUsage.GetUsedBytesAsync(Feed.Id, cancellationToken);
        SetSecretIndicators(Feed);

        ValidateNumbers();
        if (!ModelState.IsValid)
        {
            ErrorMessage = _text["Some settings are invalid, nothing was previewed. See the messages next to the fields."];
            return Page();
        }

        // An unsaved copy, so the stored feed can't change.
        var edited = new Feed
        {
            Id = Feed.Id,
            Slug = Feed.Slug,
            Type = Feed.Type,
            RetentionMaxMajorVersions = UseGlobalRetentionMajor ? null : RetentionMaxMajorVersions,
            RetentionMaxMinorVersions = UseGlobalRetentionMinor ? null : RetentionMaxMinorVersions,
            RetentionMaxPatchVersions = UseGlobalRetentionPatch ? null : RetentionMaxPatchVersions,
            RetentionMaxPrereleaseVersions = UseGlobalRetentionPrerelease ? null : RetentionMaxPrereleaseVersions,
            RetentionDeletePrereleasesOfOlderMajors = UseGlobalRetentionOlderMajorPrereleases ? null : RetentionDeletePrereleasesOfOlderMajors,
            MirrorCacheRetentionDays = UseGlobalMirrorCacheRetention ? null : MirrorCacheRetentionDays,
        };

        RetentionPreview = await _retention.PreviewAsync(edited, cancellationToken);
        return Page();
    }

    /// <summary>
    /// Checks the numeric settings that override a global default. Values that failed to bind
    /// (for example text in a number field) are already in <see cref="PageModel.ModelState"/>;
    /// errors of fields that use the global default are dropped, since those values are ignored.
    /// </summary>
    private void ValidateNumbers()
    {
        ValidateOverride(UseGlobalMaxSize, nameof(MaxPackageSizeMiB), MaxPackageSizeMiB, 1,
            _text["The max package size must be at least 1 MiB."]);
        ValidateOverride(UseGlobalStorageQuota, nameof(StorageQuotaMiB), StorageQuotaMiB, 0,
            _text["The storage quota must be 0 (no quota) or more MiB."]);
        ValidateOverride(UseGlobalRetentionMajor, nameof(RetentionMaxMajorVersions), RetentionMaxMajorVersions, 0,
            _text["The number of major versions to keep must be 0 or more."]);
        ValidateOverride(UseGlobalRetentionMinor, nameof(RetentionMaxMinorVersions), RetentionMaxMinorVersions, 0,
            _text["The number of minor versions to keep must be 0 or more."]);
        ValidateOverride(UseGlobalRetentionPatch, nameof(RetentionMaxPatchVersions), RetentionMaxPatchVersions, 0,
            _text["The number of patch versions to keep must be 0 or more."]);
        ValidateOverride(UseGlobalRetentionPrerelease, nameof(RetentionMaxPrereleaseVersions), RetentionMaxPrereleaseVersions, 0,
            _text["The number of prerelease versions to keep must be 0 or more."]);
        ValidateOverride(UseGlobalListingCache, nameof(UpstreamListingCacheSeconds), UpstreamListingCacheSeconds, 0,
            _text["The upstream listing cache duration must be 0 or more seconds."]);
        ValidateOverride(UseGlobalIndexCache, nameof(UpstreamIndexCacheSeconds), UpstreamIndexCacheSeconds, 0,
            _text["The upstream index cache duration must be 0 or more seconds."]);
        ValidateOverride(UseGlobalMirrorCacheRetention, nameof(MirrorCacheRetentionDays), MirrorCacheRetentionDays, 0,
            _text["The days to keep unused mirrored versions must be 0 or more."]);

        if (!string.IsNullOrWhiteSpace(WebhookUrl)
            && (!Uri.TryCreate(WebhookUrl.Trim(), UriKind.Absolute, out var webhookUri)
                || (webhookUri.Scheme != Uri.UriSchemeHttps && webhookUri.Scheme != Uri.UriSchemeHttp)))
        {
            ModelState.AddModelError(nameof(WebhookUrl), _text["The webhook URL must be an absolute http or https URL."]);
        }

        ValidateOverride(ReplicationMode == null, nameof(ReplicationIntervalMinutes), ReplicationIntervalMinutes, 1,
            _text["The interval must be at least 1 minute, or empty for the default."]);
        if (ReplicationMode != null
            && (!Uri.TryCreate(ReplicationUrl?.Trim(), UriKind.Absolute, out var replicationUri)
                || (replicationUri.Scheme != Uri.UriSchemeHttps && replicationUri.Scheme != Uri.UriSchemeHttp)
                || replicationUri.Query.Length + replicationUri.Fragment.Length > 0))
        {
            ModelState.AddModelError(nameof(ReplicationUrl), _text["The other feed's URL must be an absolute http or https URL."]);
        }

        for (var i = 0; i < Mirrors.Count; i++)
        {
            ValidateOverride(false, $"{nameof(Mirrors)}[{i}].{nameof(MirrorInput.DownloadTimeoutSeconds)}", Mirrors[i].DownloadTimeoutSeconds, 1,
                _text["Mirror {0}: the download timeout must be at least 1 second, or empty for the default.", i + 1]);

            if (Mirrors[i].MaxRetries is < 0 or > MirrorOptions.MaxRetriesLimit)
            {
                ModelState.AddModelError(
                    $"{nameof(Mirrors)}[{i}].{nameof(MirrorInput.MaxRetries)}",
                    _text["Mirror {0}: the retries must be 0 to {1}, or empty for the default.", i + 1, MirrorOptions.MaxRetriesLimit]);
            }
        }
    }

    private void ValidateOverride(bool useGlobal, string key, int? value, int min, string message)
    {
        if (useGlobal)
        {
            ModelState.Remove(key);
            return;
        }

        if (value < min)
        {
            ModelState.AddModelError(key, message);
        }
    }

    public class MirrorInput
    {
        /// <summary>The stored mirror's id, or null for a mirror added in this form.</summary>
        public int? Id { get; set; }
        public bool Enabled { get; set; }
        public string PackageSource { get; set; }
        public bool Legacy { get; set; }
        public int? DownloadTimeoutSeconds { get; set; }
        public int? MaxRetries { get; set; }
        public MirrorAuthenticationType? AuthType { get; set; }
        public string AuthUsername { get; set; }
        public string AuthPasswordNew { get; set; }
        public string AuthTokenNew { get; set; }
        public string AuthCustomHeaders { get; set; }

        // Display only, set from the stored mirror
        public bool HasAuthPassword { get; set; }
        public bool HasAuthToken { get; set; }
    }
}
