using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Options;
using PaGetto.Core.Artifacts;
using PaGetto.Core.Authentication;
using PaGetto.Core.Configuration;
using PaGetto.Core.Entities;
using PaGetto.Core.Extensions;
using PaGetto.Core.Feeds;
using PaGetto.Web.Authentication;

namespace PaGetto.Web.Controllers;

/// <summary>
/// The parts of the OCI distribution API that belong to no feed: <c>/v2/</c>, which clients ask
/// first and which answers 401 with the token endpoint until they send a token, the token
/// endpoint <c>/v2/token</c>, and the catalog <c>/v2/_catalog</c> of the repositories of every
/// OCI feed the caller may pull, each named with its feed's slug.
/// </summary>
public class OciRootController : Controller
{
    private const int MaxCatalogPageSize = 1000;

    private readonly OciTokenService _tokens;
    private readonly IFeedService _feeds;
    private readonly IArtifactDatabase _artifacts;
    private readonly IPermissionService _permissions;
    private readonly IAuthenticationService _apiKeys;
    private readonly IOptionsSnapshot<PaGettoOptions> _options;
    private readonly SystemTime _time;

    public OciRootController(
        OciTokenService tokens,
        IFeedService feeds,
        IArtifactDatabase artifacts,
        IPermissionService permissions,
        IAuthenticationService apiKeys,
        IOptionsSnapshot<PaGettoOptions> options,
        SystemTime time)
    {
        _tokens = tokens ?? throw new ArgumentNullException(nameof(tokens));
        _feeds = feeds ?? throw new ArgumentNullException(nameof(feeds));
        _artifacts = artifacts ?? throw new ArgumentNullException(nameof(artifacts));
        _permissions = permissions ?? throw new ArgumentNullException(nameof(permissions));
        _apiKeys = apiKeys ?? throw new ArgumentNullException(nameof(apiKeys));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _time = time ?? throw new ArgumentNullException(nameof(time));
    }

    private AuthenticationMode AuthMode => _options.Value.Authentication?.Mode ?? AuthenticationMode.Legacy;

    [NonAction]
    public override void OnActionExecuting(ActionExecutingContext context)
    {
        Response.Headers[OciRegistryController.ApiVersionHeader] = OciRegistryController.ApiVersion;
    }

    // GET and HEAD v2/
    public IActionResult Ping()
    {
        // A token of this server, an anonymous one too, or credentials the server accepted.
        if (_tokens.ReadFromRequestOrNull(Request) != null || User.Identity?.IsAuthenticated == true)
        {
            return Content("{}", "application/json");
        }

        return Unauthorized("Authentication is required.");
    }

    // GET v2/token?service=&scope=
    public async Task<IActionResult> Token(CancellationToken cancellationToken)
    {
        var hasCredentials = Request.Headers.ContainsKey("Authorization");

        string token;
        if (AuthMode == AuthenticationMode.Legacy)
        {
            token = await IssueLegacyTokenOrNullAsync(cancellationToken);
        }
        else if (User.Identity?.IsAuthenticated == true && User.FindFirst(ClaimTypes.NameIdentifier) is { } userId)
        {
            token = _tokens.Issue(User.Identity.Name, userId.Value, apiKey: null);
        }
        else
        {
            // Without credentials a client gets a token for what anonymous callers may do.
            token = hasCredentials ? null : _tokens.Issue(username: null, userId: null, apiKey: null);
        }

        if (token == null)
        {
            return Unauthorized("The username or password is wrong.");
        }

        var json = new JsonObject
        {
            ["token"] = token,
            ["access_token"] = token,
            ["expires_in"] = (int)OciTokenService.Lifetime.TotalSeconds,
            ["issued_at"] = _time.UtcNow.ToString("O", CultureInfo.InvariantCulture),
        };

        return Content(json.ToJsonString(), "application/json");
    }

    // GET v2/_catalog?n=&last=
    public async Task<IActionResult> Catalog(CancellationToken cancellationToken)
    {
        if (_tokens.ReadFromRequestOrNull(Request) == null && User.Identity?.IsAuthenticated != true)
        {
            return Unauthorized("Authentication is required.");
        }

        // A group's repositories are those of its members, which the catalog lists already.
        var feeds = (await _feeds.GetAllFeedsAsync(cancellationToken))
            .Where(f => f.Type == FeedType.Oci && !f.IsGroup)
            .ToList();
        var readable = await FeedAccessGuard.FilterAccessibleFeedsAsync(HttpContext, feeds, _permissions, AuthMode, cancellationToken);

        var repositories = new List<string>();
        foreach (var feed in readable)
        {
            repositories.AddRange((await _artifacts.FindNamesAsync(feed.Id, cancellationToken)).Select(name => $"{feed.Slug}/{name}"));
        }

        var last = Request.Query["last"].ToString();
        var page = repositories
            .Order(StringComparer.Ordinal)
            .Where(r => string.IsNullOrEmpty(last) || string.CompareOrdinal(r, last) > 0)
            .ToList();

        var n = int.TryParse(Request.Query["n"], NumberStyles.None, CultureInfo.InvariantCulture, out var requested)
            ? Math.Min(requested, MaxCatalogPageSize)
            : MaxCatalogPageSize;
        if (page.Count > n && n > 0)
        {
            page = page.Take(n).ToList();
            Response.Headers.Link = $"<{Request.PathBase}/v2/_catalog?n={n}&last={Uri.EscapeDataString(page[^1])}>; rel=\"next\"";
        }
        else if (n == 0)
        {
            page = [];
        }

        var json = new JsonObject { ["repositories"] = new JsonArray(page.Select(r => (JsonNode)r).ToArray()) };
        return Content(json.ToJsonString(), "application/json");
    }

    /// <summary>
    /// In the <c>Legacy</c> mode a caller signs in with configured credentials, or with an API key
    /// as the password, which it then pushes with.
    /// </summary>
    private async Task<string> IssueLegacyTokenOrNullAsync(CancellationToken cancellationToken)
    {
        if (!AuthenticationHeaderValue.TryParse(Request.Headers.Authorization, out var header)
            || !string.Equals(header.Scheme, "Basic", StringComparison.OrdinalIgnoreCase)
            || header.Parameter == null)
        {
            return Request.Headers.ContainsKey("Authorization") ? null : _tokens.Issue(null, null, null);
        }

        string username;
        string password;
        try
        {
            var credentials = Encoding.UTF8.GetString(Convert.FromBase64String(header.Parameter)).Split(':', 2);
            (username, password) = (credentials[0], credentials.Length > 1 ? credentials[1] : string.Empty);
        }
        catch (FormatException)
        {
            return null;
        }

        var configured = _options.Value.Authentication?.Credentials ?? [];
        var hasCredentials = configured.Any(c => !string.IsNullOrWhiteSpace(c.Username) || !string.IsNullOrWhiteSpace(c.Password));
        var credentialsMatch = configured.Any(c => string.Equals(c.Username, username, StringComparison.OrdinalIgnoreCase) && c.Password == password);
        var isApiKey = _options.Value.Authentication?.ApiKeys is { Length: > 0 } && await _apiKeys.AuthenticateAsync(password, cancellationToken);

        if (hasCredentials && !credentialsMatch && !isApiKey)
        {
            return null;
        }

        return _tokens.Issue(string.IsNullOrEmpty(username) ? "api-key" : username, userId: null, apiKey: isApiKey ? password : null);
    }

    private ContentResult Unauthorized(string message)
    {
        Response.Headers.WWWAuthenticate = OciTokenService.GetBearerChallenge(HttpContext);

        var error = new JsonObject { ["code"] = "UNAUTHORIZED", ["message"] = message };
        return new ContentResult
        {
            StatusCode = StatusCodes.Status401Unauthorized,
            ContentType = "application/json",
            Content = new JsonObject { ["errors"] = new JsonArray(error) }.ToJsonString(),
        };
    }
}
