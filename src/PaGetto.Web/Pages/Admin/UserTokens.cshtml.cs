using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using PaGetto.Core.Authentication;
using PaGetto.Core.Entities;
using PaGetto.Core.Feeds;
using PaGetto.Core.Extensions;
using PaGetto.Web.Audit;
using PaGetto.Web.Localization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Localization;

namespace PaGetto.Web.Pages.Admin;

/// <summary>
/// Lists another user's personal access tokens and lets an administrator revoke one or all of them.
/// </summary>
[Authorize(AuthenticationSchemes = Core.Authentication.AuthenticationConstants.CookieScheme)]
public class UserTokensModel : PageModel
{
    private readonly IUserService _userService;
    private readonly ITokenService _tokenService;
    private readonly IFeedService _feedService;
    private readonly SystemTime _systemTime;
    private readonly WebAuditLog _audit;
    private readonly IStringLocalizer<UiText> _text;

    public UserTokensModel(IUserService userService, ITokenService tokenService, IFeedService feedService, SystemTime systemTime, WebAuditLog audit, IStringLocalizer<UiText> text)
    {
        _userService = userService ?? throw new ArgumentNullException(nameof(userService));
        _tokenService = tokenService ?? throw new ArgumentNullException(nameof(tokenService));
        _feedService = feedService ?? throw new ArgumentNullException(nameof(feedService));
        _systemTime = systemTime ?? throw new ArgumentNullException(nameof(systemTime));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _text = text ?? throw new ArgumentNullException(nameof(text));
    }

    public User TargetUser { get; private set; }
    public List<PersonalAccessToken> Tokens { get; private set; } = new();
    public DateTime NowUtc { get; private set; }

    /// <summary>
    /// The names of all feeds by id, to describe the feed a token is limited to.
    /// </summary>
    public Dictionary<Guid, string> FeedNames { get; private set; } = new();

    public string SuccessMessage { get; set; }
    public string ErrorMessage { get; set; }

    public bool IsActive(PersonalAccessToken token)
    {
        return !token.IsRevoked && token.ExpiresAtUtc > NowUtc;
    }

    public async Task<IActionResult> OnGetAsync(Guid userId, CancellationToken cancellationToken)
    {
        if (!await IsCurrentUserAdminAsync(cancellationToken))
            return RedirectToPage("/Index");

        return await LoadAsync(userId, cancellationToken) ? Page() : NotFound();
    }

    public async Task<IActionResult> OnPostRevokeAsync(Guid userId, Guid tokenId, CancellationToken cancellationToken)
    {
        if (!await IsCurrentUserAdminAsync(cancellationToken))
            return RedirectToPage("/Index");

        if (!await LoadAsync(userId, cancellationToken))
            return NotFound();

        // Only a token of the user on this page: the token id comes from the form.
        var token = Tokens.FirstOrDefault(t => t.Id == tokenId);
        if (token == null || token.IsRevoked)
        {
            ErrorMessage = _text["Token not found."];
            return Page();
        }

        await _tokenService.RevokeTokenAsync(token.Id, cancellationToken);
        await _audit.AdminAsync(HttpContext, "token_revoked", TargetUser.Username, $"token={token.Name} prefix={token.TokenPrefix}");
        SuccessMessage = _text["Token '{0}' revoked.", token.Name];

        await LoadAsync(userId, cancellationToken);
        return Page();
    }

    public async Task<IActionResult> OnPostRevokeAllAsync(Guid userId, CancellationToken cancellationToken)
    {
        if (!await IsCurrentUserAdminAsync(cancellationToken))
            return RedirectToPage("/Index");

        if (!await LoadAsync(userId, cancellationToken))
            return NotFound();

        var active = Tokens.Where(IsActive).ToList();
        if (active.Count == 0)
        {
            ErrorMessage = _text["'{0}' has no active tokens.", TargetUser.Username];
            return Page();
        }

        foreach (var token in active)
        {
            await _tokenService.RevokeTokenAsync(token.Id, cancellationToken);
        }

        await _audit.AdminAsync(HttpContext, "tokens_revoked_all", TargetUser.Username, $"count={active.Count}");
        SuccessMessage = active.Count == 1 ? _text["1 token revoked."] : _text["{0} tokens revoked.", active.Count];

        await LoadAsync(userId, cancellationToken);
        return Page();
    }

    /// <returns>False when the user doesn't exist.</returns>
    private async Task<bool> LoadAsync(Guid userId, CancellationToken cancellationToken)
    {
        TargetUser = await _userService.FindByIdAsync(userId, cancellationToken);
        if (TargetUser == null)
            return false;

        Tokens = await _tokenService.GetUserTokensAsync(userId, cancellationToken);
        FeedNames = (await _feedService.GetAllFeedsAsync(cancellationToken)).ToDictionary(f => f.Id, f => f.Name);
        NowUtc = _systemTime.UtcNow;
        return true;
    }

    private async Task<bool> IsCurrentUserAdminAsync(CancellationToken cancellationToken)
    {
        var claim = User.FindFirst(ClaimTypes.NameIdentifier);
        if (claim == null || !Guid.TryParse(claim.Value, out var userId)) return false;
        return await _userService.IsAdminAsync(userId, cancellationToken);
    }
}
