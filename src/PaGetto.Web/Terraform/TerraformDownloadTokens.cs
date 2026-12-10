using System;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;

namespace PaGetto.Web.Terraform;

/// <summary>
/// The tokens in the download URLs of Terraform feeds. Terraform and OpenTofu send their
/// credentials to the registry API, but not when they download what it points at (a module
/// archive, a provider package, its checksums and signature), so those URLs carry a token instead:
/// a version of a feed, encrypted and timed with Data Protection, issued to a caller that may read
/// the feed. Every replica that shares the key ring accepts it.
/// </summary>
public class TerraformDownloadTokens
{
    /// <summary>
    /// How long a download URL works. Clients download right after they ask for it.
    /// </summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);

    private const string Purpose = "PaGetto.TerraformDownload.v1";

    private readonly ITimeLimitedDataProtector _protector;

    public TerraformDownloadTokens(IDataProtectionProvider dataProtection)
    {
        ArgumentNullException.ThrowIfNull(dataProtection);

        _protector = dataProtection.CreateProtector(Purpose).ToTimeLimitedDataProtector();
    }

    /// <summary>
    /// Issues a token for the files of a version.
    /// </summary>
    /// <param name="feedId">The feed that stores the version.</param>
    /// <param name="storedName">The stored name.</param>
    /// <param name="version">The version.</param>
    public string Issue(Guid feedId, string storedName, string version)
    {
        return _protector.Protect($"{feedId:N}\n{storedName}\n{version}", Lifetime);
    }

    /// <summary>
    /// Reads a token.
    /// </summary>
    /// <returns>False if the token is not a valid token of this server, or it expired.</returns>
    public bool TryRead(string token, out Guid feedId, out string storedName, out string version)
    {
        feedId = Guid.Empty;
        storedName = version = null;

        string payload;
        try
        {
            payload = _protector.Unprotect(token ?? string.Empty);
        }
        catch (Exception e) when (e is CryptographicException or FormatException)
        {
            return false;
        }

        var parts = payload.Split('\n');
        if (parts.Length != 3 || !Guid.TryParseExact(parts[0], "N", out feedId))
        {
            return false;
        }

        (storedName, version) = (parts[1], parts[2]);
        return true;
    }
}
