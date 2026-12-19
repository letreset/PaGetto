using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Localization;
using PaGetto.Core.Authentication;
using PaGetto.Core.Entities;
using PaGetto.Core.Extensions;
using PaGetto.Core.Feeds;
using PaGetto.Core.Transfer;
using PaGetto.Web.Audit;
using PaGetto.Web.Localization;

namespace PaGetto.Web.Pages.Admin;

/// <summary>
/// Exports package versions into a bundle and imports one, for servers without a network
/// connection between them.
/// </summary>
[Authorize(AuthenticationSchemes = AuthenticationConstants.CookieScheme)]
[DisableRequestSizeLimit]
public class TransferModel : PageModel
{
    private static readonly char[] _separators = ['\r', '\n', ','];

    private readonly BundleService _bundles;
    private readonly IFeedService _feeds;
    private readonly IUserService _users;
    private readonly WebAuditLog _audit;
    private readonly SystemTime _time;
    private readonly IStringLocalizer<UiText> _text;

    public TransferModel(BundleService bundles, IFeedService feeds, IUserService users, WebAuditLog audit, SystemTime time, IStringLocalizer<UiText> text)
    {
        _bundles = bundles ?? throw new ArgumentNullException(nameof(bundles));
        _feeds = feeds ?? throw new ArgumentNullException(nameof(feeds));
        _users = users ?? throw new ArgumentNullException(nameof(users));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _text = text ?? throw new ArgumentNullException(nameof(text));
    }

    /// <summary>
    /// The feeds that can be exported: those that are not groups.
    /// </summary>
    public List<Feed> Feeds { get; private set; } = [];

    /// <summary>
    /// The slugs of the feeds to export; empty for all.
    /// </summary>
    [BindProperty]
    public List<string> ExportFeeds { get; set; } = [];

    /// <summary>
    /// The packages to export, one per line or separated by commas; empty for all.
    /// </summary>
    [BindProperty]
    public string ExportPackages { get; set; }

    /// <summary>
    /// Export only versions stored or changed on or after this day, in UTC.
    /// </summary>
    [BindProperty]
    public DateOnly? ChangedSince { get; set; }

    [BindProperty]
    public IFormFile Bundle { get; set; }

    [BindProperty]
    public bool Overwrite { get; set; }

    [BindProperty]
    public bool CreateFeeds { get; set; }

    /// <summary>
    /// What the import did, after one.
    /// </summary>
    public BundleImportResult Result { get; private set; }

    public string ErrorMessage { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        return await LoadAsync(cancellationToken) ? Page() : RedirectToPage("/Index");
    }

    public async Task<IActionResult> OnPostExportAsync(CancellationToken cancellationToken)
    {
        if (!await LoadAsync(cancellationToken))
        {
            return RedirectToPage("/Index");
        }

        if (ModelState.GetFieldValidationState(nameof(ChangedSince)) == Microsoft.AspNetCore.Mvc.ModelBinding.ModelValidationState.Invalid)
        {
            ErrorMessage = _text["The date is not valid."];
            return Page();
        }

        var options = new BundleExportOptions
        {
            Feeds = ExportFeeds,
            Packages = (ExportPackages ?? string.Empty).Split(_separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            ChangedSinceUtc = ChangedSince?.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
        };

        // Through a temporary file, so a failure is an error page and not a broken download.
        var file = BundleService.CreateTempFile();
        try
        {
            var manifest = await _bundles.ExportAsync(options, file, cancellationToken);
            var versions = manifest.Feeds.Sum(f => f.Packages.Sum(p => p.Versions.Count));
            if (versions == 0)
            {
                await file.DisposeAsync();
                ErrorMessage = _text["No version matches, so there is nothing to export."];
                return Page();
            }

            await _audit.AdminAsync(
                HttpContext,
                "bundle_exported",
                ExportFeeds.Count == 1 ? ExportFeeds[0] : null,
                FormattableString.Invariant($"versions={versions} skipped={manifest.Skipped.Count}"));
        }
        catch (ArgumentException e)
        {
            await file.DisposeAsync();
            ErrorMessage = e.Message;
            return Page();
        }
        catch
        {
            await file.DisposeAsync();
            throw;
        }

        file.Position = 0;
        return File(file, "application/zip", $"pagetto-bundle-{_time.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}.zip");
    }

    public async Task<IActionResult> OnPostImportAsync(CancellationToken cancellationToken)
    {
        if (!await LoadAsync(cancellationToken))
        {
            return RedirectToPage("/Index");
        }

        if (Bundle == null)
        {
            ErrorMessage = _text["Choose a bundle to import."];
            return Page();
        }

        try
        {
            await using var input = Bundle.OpenReadStream();
            var options = new BundleImportOptions { Overwrite = Overwrite, CreateFeeds = CreateFeeds, Actor = WebAuditLog.GetActor(HttpContext) };
            Result = await _bundles.ImportAsync(input, options, cancellationToken);
        }
        catch (InvalidDataException e)
        {
            ErrorMessage = e.Message;
            return Page();
        }

        foreach (var feed in Result.CreatedFeeds)
        {
            await _audit.AdminAsync(HttpContext, "feed_created", feed, "by a bundle import");
        }

        return Page();
    }

    /// <returns>False if the user is not an administrator.</returns>
    private async Task<bool> LoadAsync(CancellationToken cancellationToken)
    {
        var claim = User.FindFirst(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(claim?.Value, out var userId) || !await _users.IsAdminAsync(userId, cancellationToken))
        {
            return false;
        }

        Feeds = (await _feeds.GetAllFeedsAsync(cancellationToken)).Where(f => !f.IsGroup).ToList();
        return true;
    }
}
