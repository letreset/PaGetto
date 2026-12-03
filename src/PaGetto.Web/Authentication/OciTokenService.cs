using System;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using PaGetto.Web.Middleware;

namespace PaGetto.Web.Authentication;

/// <summary>
/// The bearer tokens of OCI feeds. Container clients don't send credentials to a registry: they
/// ask its token endpoint (<c>/v2/token</c>) for a token with them, and send the token. A token
/// names the user it was issued to, or no one for an anonymous caller, and is encrypted and
/// timed with Data Protection, so every replica that shares the key ring accepts it. The
/// permissions are checked on each request, not when the token is issued.
/// </summary>
public class OciTokenService
{
    /// <summary>
    /// What every token starts with, which tells it from a personal access token.
    /// </summary>
    public const string TokenPrefix = "pgoci.";

    /// <summary>
    /// How long a token is valid. Clients ask for a new one when it expires.
    /// </summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);

    private const string Purpose = "PaGetto.OciToken.v1";

    private readonly ITimeLimitedDataProtector _protector;

    public OciTokenService(IDataProtectionProvider dataProtection)
    {
        ArgumentNullException.ThrowIfNull(dataProtection);

        _protector = dataProtection.CreateProtector(Purpose).ToTimeLimitedDataProtector();
    }

    /// <summary>
    /// Issues a token.
    /// </summary>
    /// <param name="username">The user, or null for an anonymous caller.</param>
    /// <param name="userId">The user's id, or null for a user of the <c>Legacy</c> mode.</param>
    /// <param name="apiKey">The API key the caller signed in with in the <c>Legacy</c> mode, which it pushes with; else null.</param>
    public string Issue(string username, string userId, string apiKey)
    {
        var payload = JsonSerializer.Serialize(new OciTokenPayload { Username = username, UserId = userId, ApiKey = apiKey });
        return TokenPrefix + _protector.Protect(payload, Lifetime);
    }

    /// <summary>
    /// The <c>WWW-Authenticate</c> value of a 401 of the OCI distribution API, which names the
    /// token endpoint.
    /// </summary>
    public static string GetBearerChallenge(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var host = context.Request.Host.ToString();
        var realm = $"{context.Request.Scheme}://{host}{FeedResolutionMiddleware.GetRootPathBase(context)}/v2/token";
        return $"Bearer realm=\"{realm}\",service=\"{host}\"";
    }

    /// <summary>
    /// Reads a token.
    /// </summary>
    /// <returns>What the token says, or null if it is not a valid token of this server.</returns>
    public OciTokenPayload ReadOrNull(string token)
    {
        if (token == null || !token.StartsWith(TokenPrefix, StringComparison.Ordinal))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<OciTokenPayload>(_protector.Unprotect(token[TokenPrefix.Length..]));
        }
        catch (Exception e) when (e is CryptographicException or JsonException or FormatException)
        {
            return null;
        }
    }

    /// <summary>
    /// The token a request carries as its bearer token, or null.
    /// </summary>
    public OciTokenPayload ReadFromRequestOrNull(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return AuthenticationHeaderValue.TryParse(request.Headers.Authorization, out var header)
            && string.Equals(header.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase)
            ? ReadOrNull(header.Parameter)
            : null;
    }
}
