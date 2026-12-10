using System;
using System.Buffers;
using System.Linq;
using PaGetto.Core.Maven;

namespace PaGetto.Core.Generic;

/// <summary>
/// A path in a generic feed, below its <c>files/</c> URL: a folder (the root, or a path that ends
/// with a slash) or a file, e.g. <c>tools/my-tool/1.2.0/my-tool-linux-x64.tar.gz</c>, or the checksum
/// of a file (<c>.sha1</c>, <c>.md5</c>, <c>.sha256</c> or <c>.sha512</c> after its name).
/// Paths are matched regardless of case. Each file is an artifact named by its lowercased path
/// (<see cref="PackageName"/>), with the one version <see cref="Version"/> whose only file is the
/// file's content.
/// </summary>
public sealed class GenericPath
{
    /// <summary>
    /// The version of every file: a path has one content at a time, which an upload replaces when
    /// the feed allows overwriting.
    /// </summary>
    public const string Version = "latest";

    // The length of the artifact name column.
    private const int MaxPathLength = 128;

    // The characters a segment can't have: path separators, and those that some file systems of
    // the storage refuse. A colon also stands for a folder in the storage (see ArtifactStorageService),
    // and a percent sign would make an encoded path ambiguous.
    private static readonly SearchValues<char> InvalidCharacters = SearchValues.Create("\\:*?\"<>|%");

    private GenericPath()
    {
    }

    /// <summary>
    /// The path as written, without leading or trailing slashes. Empty for the root folder.
    /// </summary>
    public string FilePath { get; private init; }

    /// <summary>
    /// Whether the path is a folder, whose content is a directory listing, rather than a file.
    /// </summary>
    public bool IsDirectory { get; private init; }

    /// <summary>
    /// The name a file is stored under: its path, lowercased. Null for a folder.
    /// </summary>
    public string PackageName { get; private init; }

    /// <summary>
    /// The last segment of the path as written, e.g. <c>my-tool-linux-x64.tar.gz</c>. Empty for the root folder.
    /// </summary>
    public string FileName { get; private init; }

    /// <summary>
    /// The checksum the path asks for, or null when it is the file itself.
    /// </summary>
    public MavenChecksum? Checksum { get; private init; }

    /// <summary>
    /// The file a checksum path is the checksum of, or null when the path is not a checksum.
    /// </summary>
    public GenericPath ChecksumOf { get; private init; }

    /// <summary>
    /// The folders above the path, as written, from the top: <c>a</c> and <c>a/b</c> for <c>a/b/c</c>.
    /// </summary>
    public string[] ParentFolders
    {
        get
        {
            var segments = FilePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            return Enumerable.Range(1, Math.Max(0, segments.Length - 1))
                .Select(count => string.Join('/', segments.Take(count)))
                .ToArray();
        }
    }

    /// <summary>
    /// Parses a path below <c>files/</c>.
    /// </summary>
    /// <param name="path">The path, e.g. <c>tools/app.zip</c>, <c>tools/</c> or an empty string for the root.</param>
    /// <param name="isDirectory">Whether the request named a folder, with a trailing slash.</param>
    /// <param name="result">The path.</param>
    /// <returns>False if the path is not one a generic feed stores.</returns>
    public static bool TryParse(string path, bool isDirectory, out GenericPath result)
    {
        result = null;
        path ??= string.Empty;

        if (path.EndsWith('/'))
        {
            isDirectory = true;
        }

        var trimmed = path.Trim('/');
        if (trimmed.Length > MaxPathLength)
        {
            return false;
        }

        var segments = trimmed.Split('/');
        if (trimmed.Length > 0 && !segments.All(IsValidSegment))
        {
            return false;
        }

        if (trimmed.Length == 0)
        {
            if (!isDirectory && path.Length > 0)
            {
                return false;
            }

            result = new GenericPath { FilePath = string.Empty, IsDirectory = true, FileName = string.Empty };
            return true;
        }

        if (isDirectory)
        {
            result = new GenericPath { FilePath = trimmed, IsDirectory = true, FileName = segments[^1] };
            return true;
        }

        GenericPath checksumOf = null;
        if (MavenChecksums.TryParse(trimmed, out var checksum, out var checkedPath)
            && TryParse(checkedPath, isDirectory: false, out var checkedFile)
            && !checkedFile.IsDirectory)
        {
            checksumOf = checkedFile;
        }

        result = new GenericPath
        {
            FilePath = trimmed,
            PackageName = trimmed.ToLowerInvariant(),
            FileName = segments[^1],
            Checksum = checksumOf == null ? null : checksum,
            ChecksumOf = checksumOf,
        };
        return true;
    }

    /// <summary>
    /// Whether a name can be a file or folder of a generic feed: not empty, not <c>.</c> or
    /// <c>..</c>, without control characters, <see cref="InvalidCharacters"/>, or a trailing dot or
    /// space, which Windows drops.
    /// </summary>
    public static bool IsValidSegment(string segment)
    {
        return !string.IsNullOrEmpty(segment)
            && segment != "."
            && segment != ".."
            && !segment.EndsWith('.')
            && !segment.EndsWith(' ')
            && segment.AsSpan().IndexOfAny(InvalidCharacters) < 0
            && !segment.Any(char.IsControl);
    }
}
