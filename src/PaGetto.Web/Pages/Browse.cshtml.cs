using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PaGetto.Core.Authentication;
using PaGetto.Core.Configuration;
using PaGetto.Core.Entities;
using PaGetto.Core.Feeds;
using PaGetto.Core.Generic;
using PaGetto.Web.Audit;
using PaGetto.Web.Authentication;

namespace PaGetto.Web.Pages;

/// <summary>
/// The web UI of a generic feed: the folders and files of a folder, with an upload from the
/// browser, or the details and checksums of a file. It shows the files stored in the feed; files
/// that only a mirror has appear once they have been downloaded.
/// </summary>
[FeedType(FeedType.Generic)]
public class BrowseModel : PageModel
{
    private readonly IGenericRepositoryService _repository;
    private readonly IFeedContext _feedContext;
    private readonly IPermissionService _permissions;
    private readonly IFeedSettingsResolver _feedSettings;
    private readonly WebAuditLog _audit;
    private readonly IOptionsSnapshot<NugetAuthenticationOptions> _authOptions;

    public BrowseModel(
        IGenericRepositoryService repository,
        IFeedContext feedContext,
        IPermissionService permissions,
        IFeedSettingsResolver feedSettings,
        WebAuditLog audit,
        IOptionsSnapshot<NugetAuthenticationOptions> authOptions)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _feedContext = feedContext ?? throw new ArgumentNullException(nameof(feedContext));
        _permissions = permissions ?? throw new ArgumentNullException(nameof(permissions));
        _feedSettings = feedSettings ?? throw new ArgumentNullException(nameof(feedSettings));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _authOptions = authOptions ?? throw new ArgumentNullException(nameof(authOptions));
    }

    /// <summary>
    /// The folder or file the page shows, as written in the feed.
    /// </summary>
    public string FilePath { get; private set; } = string.Empty;

    /// <summary>
    /// The file the page shows, with its version; null when it shows a folder.
    /// </summary>
    public ArtifactFile StoredFile { get; private set; }

    /// <summary>
    /// The folders and files of the folder the page shows; null when it shows a file.
    /// </summary>
    public IReadOnlyList<GenericEntry> Entries { get; private set; }

    /// <summary>
    /// The folders from the root to the shown folder or file, each with its path.
    /// </summary>
    public IReadOnlyList<(string Name, string Path)> Breadcrumbs { get; private set; } = [];

    /// <summary>
    /// Whether the user may upload to the feed.
    /// </summary>
    public bool CanUpload { get; private set; }

    /// <summary>
    /// Whether the user may delete the shown file.
    /// </summary>
    public bool CanManage { get; private set; }

    /// <summary>
    /// Whether uploads need the API key, in the <c>Legacy</c> authentication mode.
    /// </summary>
    public bool UploadNeedsApiKey => _authOptions.Value.Mode == AuthenticationMode.Legacy;

    public async Task<IActionResult> OnGetAsync(string path, CancellationToken cancellationToken)
    {
        var authMode = _authOptions.Value.Mode;
        if (FeedAccessGuard.RequiresSignIn(HttpContext, authMode)) return Page();

        var denied = await FeedAccessGuard.CheckReadAccessAsync(HttpContext, _feedContext, _permissions, authMode, cancellationToken);
        if (denied != null) return denied;

        if (!GenericPath.TryParse(path, isDirectory: false, out var genericPath))
        {
            return NotFound();
        }

        var feed = _feedContext.CurrentFeed;
        if (!genericPath.IsDirectory)
        {
            StoredFile = await _repository.FindFileOrNullAsync(feed, genericPath, cancellationToken);
        }

        if (StoredFile == null)
        {
            GenericPath.TryParse(genericPath.FilePath, isDirectory: true, out var folder);
            Entries = await _repository.ListAsync(feed, folder, cancellationToken);
            if (Entries == null)
            {
                return NotFound();
            }
        }

        // The path as uploaded rather than as typed: the file's, or that of the folder's files.
        FilePath = StoredFile != null
            ? GenericManifest.GetPath(StoredFile.ArtifactVersion.MetadataJson, genericPath.FilePath)
            : genericPath.FilePath.Length > 0 && Entries.Count > 0 ? Entries[0].Path[..genericPath.FilePath.Length] : genericPath.FilePath;
        var segments = FilePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        Breadcrumbs = segments.Select((name, i) => (name, string.Join('/', segments.Take(i + 1)))).ToList();

        var readOnly = _feedSettings.GetIsReadOnlyMode(feed);
        CanUpload = StoredFile == null && !readOnly
            && await FeedAccessGuard.CanPushToCurrentFeedAsync(HttpContext, _feedContext, _permissions, authMode, cancellationToken);
        CanManage = StoredFile != null && !readOnly
            && await FeedAccessGuard.CanDeleteFromCurrentFeedAsync(HttpContext, _feedContext, _permissions, authMode, cancellationToken);

        return Page();
    }

    public async Task<IActionResult> OnPostDeleteAsync(string path, CancellationToken cancellationToken)
    {
        var feed = _feedContext.CurrentFeed;
        var authMode = _authOptions.Value.Mode;

        if (!GenericPath.TryParse(path, isDirectory: false, out var genericPath) || genericPath.IsDirectory || genericPath.Checksum != null)
        {
            return NotFound();
        }

        if (!await FeedAccessGuard.CanDeleteFromCurrentFeedAsync(HttpContext, _feedContext, _permissions, authMode, cancellationToken))
        {
            await AuditAsync(LogLevel.Warning, "package_delete_unauthorized", genericPath);
            return StatusCode(StatusCodes.Status403Forbidden);
        }

        if (_feedSettings.GetIsReadOnlyMode(feed))
        {
            await AuditAsync(LogLevel.Warning, "package_delete_read_only", genericPath);
            return StatusCode(StatusCodes.Status403Forbidden);
        }

        var found = await _repository.DeleteAsync(feed, genericPath, WebAuditLog.GetActor(HttpContext), cancellationToken);
        await AuditAsync(found ? LogLevel.Information : LogLevel.Warning, found ? "package_delete_succeeded" : "package_delete_not_found", genericPath);
        if (!found)
        {
            return NotFound();
        }

        // The folder of the file, or the root when that folder has no other files.
        var parent = genericPath.ParentFolders.LastOrDefault() ?? string.Empty;
        GenericPath.TryParse(parent, isDirectory: true, out var folder);
        if (await _repository.ListAsync(feed, folder, cancellationToken) == null)
        {
            parent = string.Empty;
        }

        return RedirectToPage(new { path = parent });
    }

    private async Task AuditAsync(LogLevel level, string eventName, GenericPath path)
    {
        await _audit.PackageAsync(HttpContext, level, eventName, _feedContext.CurrentFeed.Slug, path.FilePath, GenericPath.Version);
    }
}
