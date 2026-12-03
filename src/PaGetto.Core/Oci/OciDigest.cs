using System;
using System.Text.RegularExpressions;

namespace PaGetto.Core.Oci;

/// <summary>
/// The digests of the OCI Distribution Specification, which name blobs and manifests by their
/// content. Only SHA-256 is accepted, the algorithm every client uses.
/// </summary>
public static partial class OciDigest
{
    /// <summary>
    /// The algorithm prefix of a SHA-256 digest.
    /// </summary>
    public const string Sha256Prefix = "sha256:";

    /// <summary>
    /// Whether a string is a SHA-256 digest: <c>sha256:</c> and 64 lowercase hex digits.
    /// </summary>
    public static bool IsValid(string digest)
    {
        return digest != null && DigestRegex().IsMatch(digest);
    }

    /// <summary>
    /// The digest of content whose SHA-256 is known as lowercase hex.
    /// </summary>
    public static string FromSha256Hex(string sha256)
    {
        ArgumentException.ThrowIfNullOrEmpty(sha256);

        return Sha256Prefix + sha256;
    }

    /// <summary>
    /// The digest of content.
    /// </summary>
    public static string Compute(ReadOnlySpan<byte> content)
    {
        return FromSha256Hex(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(content)));
    }

    /// <summary>
    /// The hex part of a valid digest.
    /// </summary>
    public static string GetHex(string digest)
    {
        return digest[Sha256Prefix.Length..];
    }

    [GeneratedRegex(@"\Asha256:[a-f0-9]{64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex DigestRegex();
}
