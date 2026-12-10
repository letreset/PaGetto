using System;
using System.Linq;
using System.Security.Cryptography;

namespace PaGetto.Core.Terraform;

/// <summary>
/// The OpenPGP public key a provider version is signed with, as the provider registry protocol
/// answers it (<c>signing_keys.gpg_public_keys</c>). Terraform and OpenTofu check the signature of
/// the version's checksums with it; PaGetto stores it as the publisher or the mirror gives it.
/// </summary>
public sealed class TerraformSigningKey
{
    private const string ArmorHeader = "-----BEGIN PGP PUBLIC KEY BLOCK-----";
    private const string ArmorFooter = "-----END PGP PUBLIC KEY BLOCK-----";
    private const int PublicKeyPacketTag = 6;

    /// <summary>
    /// The key id in hexadecimal, e.g. <c>34365D9472D7468F</c>.
    /// </summary>
    public string KeyId { get; init; }

    /// <summary>
    /// The public key, ASCII armored.
    /// </summary>
    public string AsciiArmor { get; init; }

    public string TrustSignature { get; init; }
    public string Source { get; init; }
    public string SourceUrl { get; init; }

    /// <summary>
    /// Reads an ASCII armored OpenPGP public key and computes its key id from its first public key
    /// packet (the last eight bytes of a version 4 key's fingerprint).
    /// </summary>
    /// <exception cref="InvalidTerraformPackageException">The text is not an armored version 4 public key.</exception>
    public static TerraformSigningKey Read(string asciiArmor)
    {
        var armor = asciiArmor?.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
        if (string.IsNullOrEmpty(armor) || !armor.StartsWith(ArmorHeader, StringComparison.Ordinal) || !armor.EndsWith(ArmorFooter, StringComparison.Ordinal))
        {
            throw new InvalidTerraformPackageException($"The signing key must be an ASCII armored OpenPGP public key ({ArmorHeader}).");
        }

        // The armor headers end at the first empty line; the checksum line starts with '='.
        var lines = armor[ArmorHeader.Length..^ArmorFooter.Length].Split('\n');
        var bodyStart = Array.FindIndex(lines, 1, line => line.Trim().Length == 0);
        var base64 = string.Concat(lines
            .Skip(bodyStart < 0 ? 1 : bodyStart + 1)
            .Select(line => line.Trim())
            .TakeWhile(line => !line.StartsWith('=')));

        byte[] packets;
        try
        {
            packets = Convert.FromBase64String(base64);
        }
        catch (FormatException)
        {
            throw new InvalidTerraformPackageException("The signing key is not valid base64 inside its armor.");
        }

        if (!TryReadPacket(packets, out var tag, out var body) || tag != PublicKeyPacketTag)
        {
            throw new InvalidTerraformPackageException("The signing key does not start with an OpenPGP public key packet.");
        }

        if (body.Length < 6 || body[0] != 4)
        {
            throw new InvalidTerraformPackageException("Only version 4 OpenPGP keys are supported, which Terraform and OpenTofu check signatures with.");
        }

        // A version 4 fingerprint is the SHA-1 of 0x99, the two-byte length and the packet body.
        var hashed = new byte[body.Length + 3];
        hashed[0] = 0x99;
        hashed[1] = (byte)(body.Length >> 8);
        hashed[2] = (byte)body.Length;
        body.CopyTo(hashed, 3);
#pragma warning disable CA5350 // OpenPGP defines version 4 fingerprints with SHA-1.
        var fingerprint = SHA1.HashData(hashed);
#pragma warning restore CA5350

        return new TerraformSigningKey
        {
            KeyId = Convert.ToHexString(fingerprint, fingerprint.Length - 8, 8),
            AsciiArmor = asciiArmor.Replace("\r\n", "\n", StringComparison.Ordinal).Trim() + "\n",
        };
    }

    private static bool TryReadPacket(byte[] data, out int tag, out byte[] body)
    {
        tag = 0;
        body = null;
        if (data.Length < 2 || (data[0] & 0x80) == 0)
        {
            return false;
        }

        int length;
        int offset;
        if ((data[0] & 0x40) != 0)
        {
            // The new packet format.
            tag = data[0] & 0x3F;
            var first = data[1];
            if (first < 192)
            {
                (length, offset) = (first, 2);
            }
            else if (first < 224 && data.Length > 2)
            {
                (length, offset) = (((first - 192) << 8) + data[2] + 192, 3);
            }
            else if (first == 255 && data.Length > 5)
            {
                (length, offset) = ((data[2] << 24) | (data[3] << 16) | (data[4] << 8) | data[5], 6);
            }
            else
            {
                return false;
            }
        }
        else
        {
            // The old packet format.
            tag = (data[0] >> 2) & 0x0F;
            switch (data[0] & 0x03)
            {
                case 0:
                    (length, offset) = (data[1], 2);
                    break;
                case 1 when data.Length > 2:
                    (length, offset) = ((data[1] << 8) | data[2], 3);
                    break;
                case 2 when data.Length > 4:
                    (length, offset) = ((data[1] << 24) | (data[2] << 16) | (data[3] << 8) | data[4], 5);
                    break;
                default:
                    return false;
            }
        }

        if (length < 0 || offset + length > data.Length)
        {
            return false;
        }

        body = data.AsSpan(offset, length).ToArray();
        return true;
    }
}
