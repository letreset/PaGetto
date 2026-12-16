using System;

namespace PaGetto.Core.Migration;

/// <summary>
/// A file as a repository manager lists it.
/// </summary>
public sealed class RepositoryFile
{
    /// <summary>
    /// The path below the repository, without a leading slash.
    /// </summary>
    public string Path { get; init; }

    /// <summary>
    /// The URL the file is downloaded from.
    /// </summary>
    public string Url { get; init; }

    /// <summary>
    /// The name of the package the server says the file belongs to, or null if it doesn't say.
    /// </summary>
    public string PackageName { get; init; }

    /// <summary>
    /// The version the server says the file belongs to, or null if it doesn't say.
    /// </summary>
    public string PackageVersion { get; init; }

    public long? Size { get; init; }

    /// <summary>
    /// The hex SHA-1, or null.
    /// </summary>
    public string Sha1 { get; init; }

    /// <summary>
    /// The hex SHA-256, or null.
    /// </summary>
    public string Sha256 { get; init; }

    /// <summary>
    /// When the file was stored on the server, or null if it doesn't say.
    /// </summary>
    public DateTime? CreatedAtUtc { get; init; }

    public string FileName => Path[(Path.LastIndexOf('/') + 1)..];

    /// <summary>
    /// Whether content with these checksums can be this file. The server may not have every checksum.
    /// </summary>
    public bool Matches(string sha1, string sha256)
    {
        return (Sha256 == null || sha256 == null || string.Equals(Sha256, sha256, StringComparison.OrdinalIgnoreCase))
            && (Sha1 == null || sha1 == null || string.Equals(Sha1, sha1, StringComparison.OrdinalIgnoreCase));
    }
}
