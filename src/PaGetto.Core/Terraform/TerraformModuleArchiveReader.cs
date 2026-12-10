using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PaGetto.Core.Artifacts;
using PaGetto.Core.Pub;

namespace PaGetto.Core.Terraform;

/// <summary>
/// Reads the archive of a module version, which Terraform and OpenTofu download and unpack as the
/// module's folder: a <c>.tar.gz</c> or a <c>.zip</c> with the module's files at its top level.
/// </summary>
public static class TerraformModuleArchiveReader
{
    public const string TarGzExtension = ".tar.gz";
    public const string ZipExtension = ".zip";

    private const int MaxReadmeBytes = 1024 * 1024;
    private const long MaxUncompressedBytes = 4L * 1024 * 1024 * 1024;
    private const string ReadmeFileName = "README.md";

    /// <summary>
    /// Reads and checks a module archive.
    /// </summary>
    /// <param name="archive">The archive. It must be seekable, and is left open.</param>
    /// <param name="requireConfiguration">Whether the archive must have a Terraform configuration file.</param>
    /// <param name="cancellationToken">A token to cancel the task.</param>
    /// <returns>The archive's extension, <see cref="TarGzExtension"/> or <see cref="ZipExtension"/>, and its readme or null.</returns>
    /// <exception cref="InvalidTerraformPackageException">The archive can't be read.</exception>
    public static async Task<(string Extension, string Readme)> ReadAsync(Stream archive, bool requireConfiguration, CancellationToken cancellationToken)
    {
        var magic = new byte[2];
        archive.Position = 0;
        var read = await archive.ReadAtLeastAsync(magic, 2, throwOnEndOfStream: false, cancellationToken);
        archive.Position = 0;

        (string Extension, string Readme, bool HasConfiguration) result;
        if (read == 2 && magic[0] == 0x1F && magic[1] == 0x8B)
        {
            result = await ReadTarGzAsync(archive, cancellationToken);
        }
        else if (read == 2 && magic[0] == (byte)'P' && magic[1] == (byte)'K')
        {
            result = ReadZip(archive);
        }
        else
        {
            throw new InvalidTerraformPackageException("A module must be uploaded as a .tar.gz or .zip archive of the module's folder.");
        }

        archive.Position = 0;

        if (requireConfiguration && !result.HasConfiguration)
        {
            throw new InvalidTerraformPackageException(
                "The archive has no Terraform configuration (.tf, .tf.json or .tofu file). Archive the files of the module's folder, not the folder itself.");
        }

        return (result.Extension, result.Readme);
    }

    private static async Task<(string, string, bool)> ReadTarGzAsync(Stream archive, CancellationToken cancellationToken)
    {
        string readme = null;
        var hasConfiguration = false;

        try
        {
            await using var gzip = new GZipStream(archive, CompressionMode.Decompress, leaveOpen: true);
            await using var limited = new LimitedReadStream(
                gzip,
                MaxUncompressedBytes,
                () => new InvalidTerraformPackageException($"The archive is larger than {MaxUncompressedBytes / 1024 / 1024} MiB when decompressed."));

            var tar = new PubTarReader(limited);
            while (await tar.GetNextEntryAsync(cancellationToken) is { } entry)
            {
                if (!entry.IsFile)
                {
                    continue;
                }

                var path = Normalize(entry.Path);
                hasConfiguration |= IsConfiguration(path);

                if (readme == null && string.Equals(path, ReadmeFileName, StringComparison.OrdinalIgnoreCase) && entry.Size <= MaxReadmeBytes)
                {
                    readme = Encoding.UTF8.GetString(await tar.ReadContentAsync(MaxReadmeBytes, cancellationToken));
                }
            }
        }
        catch (Exception e) when (e is InvalidPubArchiveException or InvalidDataException)
        {
            throw new InvalidTerraformPackageException("The .tar.gz archive can't be read: " + e.Message, e);
        }

        return (TarGzExtension, readme, hasConfiguration);
    }

    private static (string, string, bool) ReadZip(Stream archive)
    {
        string readme = null;
        var hasConfiguration = false;

        try
        {
            using var zip = new ZipArchive(archive, ZipArchiveMode.Read, leaveOpen: true, Encoding.UTF8);
            foreach (var entry in zip.Entries)
            {
                var path = Normalize(entry.FullName);
                hasConfiguration |= IsConfiguration(path);

                if (readme == null && string.Equals(path, ReadmeFileName, StringComparison.OrdinalIgnoreCase) && entry.Length <= MaxReadmeBytes)
                {
                    using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
                    readme = reader.ReadToEnd();
                }
            }
        }
        catch (InvalidDataException e)
        {
            throw new InvalidTerraformPackageException("The .zip archive can't be read: " + e.Message, e);
        }

        return (ZipExtension, readme, hasConfiguration);
    }

    private static string Normalize(string path)
    {
        path = path.Replace('\\', '/');
        return path.StartsWith("./", StringComparison.Ordinal) ? path[2..] : path;
    }

    private static bool IsConfiguration(string path)
    {
        return path.EndsWith(".tf", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".tf.json", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".tofu", StringComparison.OrdinalIgnoreCase);
    }
}
