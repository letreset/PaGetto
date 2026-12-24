using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using PaGetto.Core.Authentication;
using PaGetto.Core.Entities;
using PaGetto.Core.FeedTypes;
using PaGetto.Core.Feeds;
using PaGetto.Web.Audit;
using PaGetto.Web.Localization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;

namespace PaGetto.Web.Pages.Admin;

[Authorize(AuthenticationSchemes = Core.Authentication.AuthenticationConstants.CookieScheme)]
public partial class FeedsModel : PageModel
{
    private static readonly Regex _slugRegex = new(@"^[a-z0-9](?:[a-z0-9-]{0,126}[a-z0-9])?$", RegexOptions.Compiled);

    private readonly IFeedService _feedService;
    private readonly IUserService _userService;
    private readonly ILogger<FeedsModel> _logger;
    private readonly WebAuditLog _audit;
    private readonly IFeedStorageUsageService _storageUsage;
    private readonly IFeedSettingsResolver _feedSettings;
    private readonly IStringLocalizer<UiText> _text;

    public FeedsModel(
        IFeedService feedService,
        IUserService userService,
        ILogger<FeedsModel> logger,
        WebAuditLog audit,
        IFeedStorageUsageService storageUsage,
        IFeedSettingsResolver feedSettings,
        IStringLocalizer<UiText> text)
    {
        _feedService = feedService ?? throw new ArgumentNullException(nameof(feedService));
        _userService = userService ?? throw new ArgumentNullException(nameof(userService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _storageUsage = storageUsage ?? throw new ArgumentNullException(nameof(storageUsage));
        _feedSettings = feedSettings ?? throw new ArgumentNullException(nameof(feedSettings));
        _text = text ?? throw new ArgumentNullException(nameof(text));
    }

    public List<Feed> Feeds { get; set; } = new();

    /// <summary>
    /// The bytes each feed's packages use, by feed id; a feed without packages is missing.
    /// </summary>
    public IReadOnlyDictionary<Guid, long> UsedBytes { get; set; } = new Dictionary<Guid, long>();

    /// <summary>
    /// A feed's storage quota in MiB, 0 when it has none.
    /// </summary>
    public uint GetStorageQuotaMiB(Feed feed)
    {
        return _feedSettings.GetStorageQuotaMiB(feed);
    }

    private async Task LoadFeedsAsync(CancellationToken cancellationToken)
    {
        Feeds = await _feedService.GetAllFeedsAsync(cancellationToken);
        UsedBytes = await _storageUsage.GetUsedBytesByFeedAsync(cancellationToken);
    }

    [BindProperty]
    [Required(ErrorMessage = "Slug is required.")]
    [MaxLength(128)]
    public string NewSlug { get; set; }

    [BindProperty]
    [Required(ErrorMessage = "Name is required.")]
    [MaxLength(256)]
    public string NewName { get; set; }

    [BindProperty]
    [MaxLength(4000)]
    public string NewDescription { get; set; }

    /// <summary>
    /// The key of the new feed's type (see <see cref="FeedTypeRegistry.GetKey"/>).
    /// </summary>
    [BindProperty]
    public string NewType { get; set; } = FeedTypeRegistry.GetKey(FeedType.NuGet);

    /// <summary>
    /// Creates a group feed, which serves other feeds of its type.
    /// </summary>
    [BindProperty]
    public bool NewIsGroup { get; set; }

    public string SuccessMessage { get; set; }
    public string ErrorMessage { get; set; }

    /// <summary>
    /// The create form's properties are bound (and validated) for every POST. Only the Create handler
    /// uses them, so other handlers drop their errors instead of showing "Slug is required." under the form.
    /// </summary>
    public override void OnPageHandlerExecuting(PageHandlerExecutingContext context)
    {
        if (context.HandlerMethod?.MethodInfo.Name != nameof(OnPostCreateAsync))
        {
            ModelState.Clear();
        }
    }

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

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (!await IsCurrentUserAdminAsync(cancellationToken))
            return RedirectToPage("/Index");

        await LoadFeedsAsync(cancellationToken);
        return Page();
    }

    public async Task<IActionResult> OnPostCreateAsync(CancellationToken cancellationToken)
    {
        if (!await IsCurrentUserAdminAsync(cancellationToken))
            return RedirectToPage("/Index");

        if (string.IsNullOrWhiteSpace(NewSlug) || string.IsNullOrWhiteSpace(NewName))
        {
            ErrorMessage = _text["Slug and Name are required."];
            await LoadFeedsAsync(cancellationToken);
            return Page();
        }

        var slug = NewSlug.Trim().ToLowerInvariant();
        if (!_slugRegex.IsMatch(slug))
        {
            ErrorMessage = _text["Slug must be lowercase alphanumeric with optional hyphens (not at start/end), max 128 characters."];
            await LoadFeedsAsync(cancellationToken);
            return Page();
        }

        var existing = await _feedService.GetFeedBySlugAsync(slug, cancellationToken);
        if (existing != null)
        {
            ErrorMessage = _text["A feed with slug '{0}' already exists.", slug];
            await LoadFeedsAsync(cancellationToken);
            return Page();
        }

        if (!FeedTypeRegistry.TryParse(NewType, out var newType))
        {
            ErrorMessage = _text["Unknown feed type."];
            await LoadFeedsAsync(cancellationToken);
            return Page();
        }

        var feed = new Feed
        {
            Slug = slug,
            Name = NewName.Trim(),
            Type = newType,
            Description = string.IsNullOrWhiteSpace(NewDescription) ? null : NewDescription.Trim(),
            IsGroup = NewIsGroup,
        };

        await _feedService.CreateFeedAsync(feed, cancellationToken);
        await _audit.AdminAsync(HttpContext, "feed_created", slug, $"type={FeedTypeRegistry.GetKey(feed.Type)} group={feed.IsGroup}");

        // A new group serves nothing until its members are chosen.
        if (feed.IsGroup)
            return RedirectToPage("/Admin/FeedSettings", new { slug });

        SuccessMessage = _text["Feed '{0}' created successfully.", slug];
        await LoadFeedsAsync(cancellationToken);
        return Page();
    }

    public async Task<IActionResult> OnPostDeleteAsync(Guid feedId, CancellationToken cancellationToken)
    {
        if (!await IsCurrentUserAdminAsync(cancellationToken))
            return RedirectToPage("/Index");

        try
        {
            var slug = (await _feedService.GetFeedByIdAsync(feedId, cancellationToken))?.Slug;
            var deleted = await _feedService.DeleteFeedAsync(feedId, cancellationToken);
            if (!deleted)
            {
                ErrorMessage = _text["Feed not found."];
            }
            else
            {
                await _audit.AdminAsync(HttpContext, "feed_deleted", slug ?? feedId.ToString());
                SuccessMessage = _text["Feed deleted successfully."];
            }
        }
        catch (InvalidOperationException ex)
        {
            ErrorMessage = ex.Message;
        }
        catch (DbUpdateException ex)
        {
            LogDeleteDatabaseError(ex, feedId);
            ErrorMessage = _text["Could not delete the feed because of a database error. Please try again."];
        }
        catch (Exception ex)
        {
            LogDeleteUnexpectedError(ex, feedId);
            ErrorMessage = _text["An unexpected error occurred while deleting the feed."];
        }

        await LoadFeedsAsync(cancellationToken);
        return Page();
    }

    public async Task<IActionResult> OnPostReorderAsync([FromBody] List<Guid> orderedFeedIds, CancellationToken cancellationToken)
    {
        if (!await IsCurrentUserAdminAsync(cancellationToken))
            return Forbid();

        if (orderedFeedIds == null || orderedFeedIds.Count == 0)
            return BadRequest();

        await _feedService.ReorderFeedsAsync(orderedFeedIds, cancellationToken);
        await _audit.AdminAsync(HttpContext, "feeds_reordered", "feeds");
        return new OkResult();
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Database error while deleting feed {FeedId}")]
    private partial void LogDeleteDatabaseError(Exception exception, Guid feedId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Unexpected error while deleting feed {FeedId}")]
    private partial void LogDeleteUnexpectedError(Exception exception, Guid feedId);
}
