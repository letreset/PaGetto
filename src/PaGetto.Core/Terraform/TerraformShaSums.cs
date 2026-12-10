using System;
using System.Collections.Generic;

namespace PaGetto.Core.Terraform;

/// <summary>
/// The checksums file of a provider version (<c>terraform-provider-{type}_{version}_SHA256SUMS</c>),
/// as <c>sha256sum</c> writes it: a line of the lowercase SHA-256 and the file name per file.
/// </summary>
public static class TerraformShaSums
{
    /// <summary>
    /// Reads the checksums by file name.
    /// </summary>
    /// <exception cref="InvalidTerraformPackageException">A line is not a checksum and a file name.</exception>
    public static IReadOnlyDictionary<string, string> Parse(string text)
    {
        var sums = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var raw in (text ?? string.Empty).Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0)
            {
                continue;
            }

            // "<sha256>  <file>". Terraform takes everything after the two spaces as the file name, so
            // the "<sha256> *<file>" of sha256sum's binary mode would not match the package.
            var space = line.IndexOf("  ", StringComparison.Ordinal);
            var hash = space < 0 ? line : line[..space];
            var fileName = space < 0 ? string.Empty : line[(space + 2)..];

            if (space < 0 && line.Contains(" *", StringComparison.Ordinal))
            {
                throw new InvalidTerraformPackageException(
                    $"The checksums file has a line in sha256sum's binary mode, which Terraform can't read: {line}. Write it with two spaces before the file name.");
            }

            if (hash.Length != 64 || !IsHex(hash) || fileName.Length == 0)
            {
                throw new InvalidTerraformPackageException($"The checksums file has a line that is not a SHA-256 and a file name: {line}");
            }

            sums[fileName] = hash.ToLowerInvariant();
        }

        return sums;
    }

    private static bool IsHex(string text)
    {
        foreach (var c in text)
        {
            if (!char.IsAsciiHexDigit(c))
            {
                return false;
            }
        }

        return true;
    }
}
