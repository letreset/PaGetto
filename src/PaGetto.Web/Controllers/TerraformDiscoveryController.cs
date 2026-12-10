using System;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using PaGetto.Core.Authentication;
using PaGetto.Core.Configuration;
using PaGetto.Core.Entities;
using PaGetto.Core.Feeds;

namespace PaGetto.Web.Controllers;

/// <summary>
/// The service discovery document of Terraform and OpenTofu (<c>/.well-known/terraform.json</c>),
/// which names the module and provider registry URLs of a host. Clients only read it at the host's
/// root, where it points at one Terraform feed (<see cref="PaGettoOptions.TerraformRegistryFeed"/>,
/// or the only one), and anonymously. Below a Terraform feed it points at that feed, for other
/// servers that mirror it.
/// See: https://developer.hashicorp.com/terraform/internals/remote-service-discovery
/// </summary>
public class TerraformDiscoveryController : Controller
{
    private readonly IFeedContext _feedContext;
    private readonly IFeedService _feeds;
    private readonly IAuthorizationService _authorization;
    private readonly IOptionsSnapshot<PaGettoOptions> _options;

    public TerraformDiscoveryController(
        IFeedContext feedContext,
        IFeedService feeds,
        IAuthorizationService authorization,
        IOptionsSnapshot<PaGettoOptions> options)
    {
        _feedContext = feedContext ?? throw new ArgumentNullException(nameof(feedContext));
        _feeds = feeds ?? throw new ArgumentNullException(nameof(feeds));
        _authorization = authorization ?? throw new ArgumentNullException(nameof(authorization));
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    // GET .well-known/terraform.json
    [AllowAnonymous]
    public async Task<IActionResult> Discovery(CancellationToken cancellationToken)
    {
        string servicesPath;
        if (_feedContext.IsDefaultRoute)
        {
            var feed = await FindRegistryFeedOrNullAsync(cancellationToken);
            if (feed == null)
            {
                return NotFound();
            }

            servicesPath = $"{Request.PathBase}/feeds/{feed.Slug}/terraform";
        }
        else
        {
            // Below a feed, the caller needs to be allowed to read it, so feeds can't be probed.
            var authorization = await _authorization.AuthorizeAsync(User, resource: null, AuthenticationConstants.NugetUserPolicy);
            if (!authorization.Succeeded)
            {
                return User.Identity?.IsAuthenticated == true
                    ? Forbid(AuthenticationConstants.NugetBasicAuthenticationScheme)
                    : Challenge(AuthenticationConstants.NugetBasicAuthenticationScheme);
            }

            if (_feedContext.CurrentFeed.Type != FeedType.Terraform)
            {
                return NotFound();
            }

            servicesPath = $"{Request.PathBase}/terraform";
        }

        return new ContentResult
        {
            StatusCode = StatusCodes.Status200OK,
            ContentType = "application/json",
            Content = new JsonObject
            {
                ["modules.v1"] = $"{servicesPath}/modules/v1/",
                ["providers.v1"] = $"{servicesPath}/providers/v1/",
            }.ToJsonString(),
        };
    }

    private async Task<Feed> FindRegistryFeedOrNullAsync(CancellationToken cancellationToken)
    {
        var slug = _options.Value.TerraformRegistryFeed;
        if (!string.IsNullOrEmpty(slug))
        {
            var configured = await _feeds.GetFeedBySlugAsync(slug, cancellationToken);
            return configured?.Type == FeedType.Terraform ? configured : null;
        }

        var terraformFeeds = (await _feeds.GetAllFeedsAsync(cancellationToken)).Where(f => f.Type == FeedType.Terraform).Take(2).ToList();
        return terraformFeeds.Count == 1 ? terraformFeeds[0] : null;
    }
}
