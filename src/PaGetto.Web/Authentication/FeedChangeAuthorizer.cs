using System;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using PaGetto.Core.Authentication;
using PaGetto.Core.Configuration;
using PaGetto.Core.Feeds;

namespace PaGetto.Web.Authentication;

/// <summary>
/// Decides whether the caller of a package API may change the current feed: publish to it, or
/// unlist and delete its packages. Each API answers a refusal in its own client's format.
/// A request that needs the push permission is refused while the feed is full, or when its body
/// would take the feed over its storage quota; deletes are never refused for the quota.
/// </summary>
public class FeedChangeAuthorizer
{
    private readonly IFeedContext _feedContext;
    private readonly IFeedSettingsResolver _feedSettings;
    private readonly IAuthenticationService _authentication;
    private readonly IPermissionService _permissionService;
    private readonly IOptionsSnapshot<PaGettoOptions> _options;
    private readonly FeedStorageQuota _quota;
    private readonly IHttpContextAccessor _httpContextAccessor;

    public FeedChangeAuthorizer(
        IFeedContext feedContext,
        IFeedSettingsResolver feedSettings,
        IAuthenticationService authentication,
        IPermissionService permissionService,
        IOptionsSnapshot<PaGettoOptions> options,
        FeedStorageQuota quota,
        IHttpContextAccessor httpContextAccessor)
    {
        _feedContext = feedContext ?? throw new ArgumentNullException(nameof(feedContext));
        _feedSettings = feedSettings ?? throw new ArgumentNullException(nameof(feedSettings));
        _authentication = authentication ?? throw new ArgumentNullException(nameof(authentication));
        _permissionService = permissionService ?? throw new ArgumentNullException(nameof(permissionService));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _quota = quota ?? throw new ArgumentNullException(nameof(quota));
        _httpContextAccessor = httpContextAccessor ?? throw new ArgumentNullException(nameof(httpContextAccessor));
    }

    /// <summary>
    /// The message for <see cref="FeedChangeAccess.QuotaExceeded"/>.
    /// </summary>
    public string QuotaExceededMessage => _quota.GetExceededMessage(_feedContext.CurrentFeed);

    /// <param name="user">The caller.</param>
    /// <param name="apiKey">
    /// The API key the caller sent, as its client sends it. Only the <c>Legacy</c> authentication
    /// mode checks it; the other modes check the permission of the signed-in user.
    /// </param>
    /// <param name="permission">
    /// <see cref="FeedPermissionRequirement.Push"/> or <see cref="FeedPermissionRequirement.Delete"/>.
    /// </param>
    /// <param name="cancellationToken">The cancellation token.</param>
    public async Task<FeedChangeAccess> CheckAsync(
        ClaimsPrincipal user,
        string apiKey,
        string permission,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);

        var feed = _feedContext.CurrentFeed;
        var authMode = _options.Value.Authentication?.Mode ?? AuthenticationMode.Legacy;

        bool authorized;
        if (authMode == AuthenticationMode.Legacy)
        {
            // Static auth mode: the configured API key.
            authorized = await _authentication.AuthenticateAsync(apiKey, cancellationToken);
        }
        else
        {
            var userIdClaim = user.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            authorized = Guid.TryParse(userIdClaim, out var userId)
                && (permission == FeedPermissionRequirement.Push
                    ? await _permissionService.CanPushAsync(userId, feed.Id, cancellationToken)
                    : await _permissionService.CanDeleteAsync(userId, feed.Id, cancellationToken));
        }

        if (!authorized)
        {
            return FeedChangeAccess.Unauthorized;
        }

        if (_feedSettings.GetIsReadOnlyMode(feed))
        {
            return FeedChangeAccess.ReadOnly;
        }

        // The request's length includes a multipart envelope where there is one, a few hundred
        // bytes more than the package; a chunked request is only refused once the feed is full.
        if (permission == FeedPermissionRequirement.Push
            && !await _quota.CanStoreAsync(feed, _httpContextAccessor.HttpContext?.Request.ContentLength ?? 0, cancellationToken))
        {
            return FeedChangeAccess.QuotaExceeded;
        }

        return FeedChangeAccess.Allowed;
    }
}
