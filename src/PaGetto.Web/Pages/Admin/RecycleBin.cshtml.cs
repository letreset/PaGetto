using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using PaGetto.Core.Authentication;
using PaGetto.Core.Feeds;
using PaGetto.Core.RecycleBin;
using PaGetto.Web.Audit;
using PaGetto.Web.Localization;

namespace PaGetto.Web.Pages.Admin;

/// <summary>
/// The deleted versions of every feed, which an administrator restores or purges.
/// </summary>
[Authorize(AuthenticationSchemes = AuthenticationConstants.CookieScheme)]
public class RecycleBinModel : PageModel
{
    /// <summary>
    /// The audit and webhook event of a version restored from the recycle bin.
    /// </summary>
    public const string RestoredEvent = "package_restore_succeeded";

    /// <summary>
    /// The audit and webhook event of a version an administrator purged from the recycle bin.
    /// </summary>
    public const string PurgedEvent = "package_purge_succeeded";

    private readonly RecycleBinService _recycleBin;
    private readonly IFeedSettingsResolver _feedSettings;
    private readonly IUserService _userService;
    private readonly WebAuditLog _audit;
    private readonly IStringLocalizer<UiText> _text;

    public RecycleBinModel(RecycleBinService recycleBin, IFeedSettingsResolver feedSettings, IUserService userService, WebAuditLog audit, IStringLocalizer<UiText> text)
    {
        _recycleBin = recycleBin ?? throw new ArgumentNullException(nameof(recycleBin));
        _feedSettings = feedSettings ?? throw new ArgumentNullException(nameof(feedSettings));
        _userService = userService ?? throw new ArgumentNullException(nameof(userService));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _text = text ?? throw new ArgumentNullException(nameof(text));
    }

    public IReadOnlyList<DeletedVersion> Versions { get; private set; } = [];

    /// <summary>
    /// For how many days deleted versions are kept; 0 when the recycle bin is off.
    /// </summary>
    public int RetentionDays { get; private set; }

    public string SuccessMessage { get; set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (!await IsCurrentUserAdminAsync(cancellationToken))
            return RedirectToPage("/Index");

        await LoadAsync(cancellationToken);
        return Page();
    }

    public async Task<IActionResult> OnPostRestoreAsync(bool isNuGet, int key, CancellationToken cancellationToken)
    {
        if (!await IsCurrentUserAdminAsync(cancellationToken))
            return RedirectToPage("/Index");

        var restored = await _recycleBin.RestoreAsync(isNuGet, key, cancellationToken);
        if (restored != null)
        {
            await _audit.PackageAsync(HttpContext, LogLevel.Information, RestoredEvent, restored.Feed.Slug, restored.Name, restored.Version);
            SuccessMessage = _text["{0} {1} is restored to feed {2}.", restored.Name, restored.Version, restored.Feed.Name];
        }

        await LoadAsync(cancellationToken);
        return Page();
    }

    public async Task<IActionResult> OnPostPurgeAsync(bool isNuGet, int key, CancellationToken cancellationToken)
    {
        if (!await IsCurrentUserAdminAsync(cancellationToken))
            return RedirectToPage("/Index");

        var purged = await _recycleBin.PurgeAsync(isNuGet, key, cancellationToken);
        if (purged != null)
        {
            await _audit.PackageAsync(HttpContext, LogLevel.Information, PurgedEvent, purged.Feed.Slug, purged.Name, purged.Version);
            SuccessMessage = _text["{0} {1} is purged from feed {2}.", purged.Name, purged.Version, purged.Feed.Name];
        }

        await LoadAsync(cancellationToken);
        return Page();
    }

    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        RetentionDays = _feedSettings.GetRecycleBinRetentionDays();
        Versions = await _recycleBin.ListAsync(cancellationToken);
    }

    private async Task<bool> IsCurrentUserAdminAsync(CancellationToken cancellationToken)
    {
        var claim = User.FindFirst(ClaimTypes.NameIdentifier);
        if (claim == null || !Guid.TryParse(claim.Value, out var userId)) return false;
        return await _userService.IsAdminAsync(userId, cancellationToken);
    }
}
