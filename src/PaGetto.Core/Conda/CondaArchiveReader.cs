using System;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpZipLib.BZip2;
using PaGetto.Core.Artifacts;
using PaGetto.Core.Pub;
using ZstdSharp;

namespace PaGetto.Core.Conda;

/// <summary>
/// Reads the metadata of a conda package: <c>info/index.json</c> and <c>info/about.json</c>. A
/// <c>.tar.bz2</c> package is a bzip2-compressed tarball; a <c>.conda</c> package is a zip with
/// <c>metadata.json</c> and the zstandard-compressed tarballs <c>info-{stem}.tar.zst</c> and
/// <c>pkg-{stem}.tar.zst</c>, of which only the first is read.
/// See: https://docs.conda.io/projects/conda-build/en/stable/resources/package-spec.html
/// </summary>
public static class CondaArchiveReader
{
    /// <summary>
    /// The most bytes of the package's tarball that are decompressed while looking for its metadata.
    /// </summary>
    public const long MaxUncompressedBytes = 4L * 1024 * 1024 * 1024;

    private const int MaxIndexBytes = 1024 * 1024;
    private const int MaxAboutBytes = 4 * 1024 * 1024;

    private const string IndexPath = "info/index.json";
    private const string AboutPath = "info/about.json";

    /// <summary>
    /// Reads a package's metadata.
    /// </summary>
    /// <param name="package">The package, seekable. It is read from its current position and left open.</param>
    /// <param name="fileName">The package's file name, which tells its format.</param>
    /// <param name="cancellationToken">A token to cancel the task.</param>
    /// <exception cref="InvalidCondaPackageException">The package is not valid or has no <c>info/index.json</c>.</exception>
    public static async Task<CondaArchive> ReadAsync(Stream package, CondaFileName fileName, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentNullException.ThrowIfNull(fileName);

        try
        {
            return fileName.IsCondaFormat
                ? await ReadCondaAsync(package, fileName, cancellationToken)
                : await ReadTarBz2Async(package, cancellationToken);
        }
        catch (Exception e) when (e is InvalidPubArchiveException or InvalidDataException or ZstdException or BZip2Exception or EndOfStreamException or JsonException)
        {
            throw new InvalidCondaPackageException($"{fileName.FileName} is not a valid conda package: {e.Message}", e);
        }
    }

    private static async Task<CondaArchive> ReadCondaAsync(Stream package, CondaFileName fileName, CancellationToken cancellationToken)
    {
        using var zip = new ZipArchive(package, ZipArchiveMode.Read, leaveOpen: true);

        var metadata = zip.GetEntry("metadata.json")
            ?? throw new InvalidCondaPackageException($"{fileName.FileName} has no metadata.json, so it is not a .conda package.");
        await using (var metadataStream = metadata.Open())
        {
            var version = (await JsonNode.ParseAsync(metadataStream, cancellationToken: cancellationToken))?["conda_pkg_format_version"];
            if (version is not JsonValue value || !value.TryGetValue<int>(out var number) || number != 2)
            {
                throw new InvalidCondaPackageException($"{fileName.FileName} is not a .conda package of format version 2.");
            }
        }

        var info = zip.GetEntry($"info-{fileName.Stem}.tar.zst")
            ?? throw new InvalidCondaPackageException($"{fileName.FileName} has no info-{fileName.Stem}.tar.zst.");

        await using var compressed = info.Open();
        await using var tar = new DecompressionStream(compressed);
        return await ReadTarAsync(tar, stopAtContent: false, cancellationToken);
    }

    private static async Task<CondaArchive> ReadTarBz2Async(Stream package, CancellationToken cancellationToken)
    {
        await using var tar = new BZip2InputStream(package) { IsStreamOwner = false };
        return await ReadTarAsync(tar, stopAtContent: true, cancellationToken);
    }

    /// <summary>
    /// Reads the metadata from a tarball. Packages have their <c>info/</c> folder first, so a
    /// <c>.tar.bz2</c> package is read only up to the first file outside it once its index was found.
    /// </summary>
    private static async Task<CondaArchive> ReadTarAsync(Stream tarStream, bool stopAtContent, CancellationToken cancellationToken)
    {
        await using var limited = new LimitedReadStream(
            tarStream,
            MaxUncompressedBytes,
            () => new InvalidCondaPackageException($"The package is larger than {MaxUncompressedBytes / 1024 / 1024} MiB when decompressed."));
        var tar = new PubTarReader(limited);

        JsonObject index = null;
        JsonObject about = null;
        while (await tar.GetNextEntryAsync(cancellationToken) is { } entry)
        {
            var path = entry.Path.Replace('\\', '/');
            if (path.StartsWith("./", StringComparison.Ordinal))
            {
                path = path[2..];
            }

            if (!entry.IsFile)
            {
                continue;
            }

            if (path == IndexPath && index == null)
            {
                index = ParseObject(await ReadContentAsync(tar, entry, MaxIndexBytes, cancellationToken), IndexPath);
            }
            else if (path == AboutPath && about == null)
            {
                about = ParseObject(await ReadContentAsync(tar, entry, MaxAboutBytes, cancellationToken), AboutPath);
            }
            else if (stopAtContent && index != null && !path.StartsWith("info/", StringComparison.Ordinal))
            {
                break;
            }

            if (index != null && about != null)
            {
                break;
            }
        }

        if (index == null)
        {
            throw new InvalidCondaPackageException($"The package has no {IndexPath}.");
        }

        return new CondaArchive { Index = index, About = about };
    }

    private static async Task<byte[]> ReadContentAsync(PubTarReader tar, PubTarEntry entry, int maxBytes, CancellationToken cancellationToken)
    {
        if (entry.Size > maxBytes)
        {
            throw new InvalidCondaPackageException($"{entry.Path} is larger than {maxBytes / 1024} KiB.");
        }

        return await tar.ReadContentAsync(maxBytes, cancellationToken);
    }

    private static JsonObject ParseObject(byte[] content, string path)
    {
        return JsonNode.Parse(content) as JsonObject
            ?? throw new InvalidCondaPackageException($"{path} is not a JSON object.");
    }
}
