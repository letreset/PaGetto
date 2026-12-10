using System;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Threading.Tasks;

namespace PaGetto.Core.Terraform;

/// <summary>
/// Turns the archive GitHub makes of a repository (<c>codeload.github.com/{owner}/{repo}/tar.gz/{ref}</c>),
/// whose files are in a top folder named after the repository and commit, into a module archive:
/// the files of the module's folder at the top level.
/// </summary>
public static class TerraformGitHubArchive
{
    /// <summary>
    /// Writes the module archive.
    /// </summary>
    /// <param name="source">The repository archive, a <c>.tar.gz</c>.</param>
    /// <param name="subdirectory">The module's folder in the repository, or null for its root.</param>
    /// <param name="destination">Where the module archive, a <c>.tar.gz</c>, is written.</param>
    /// <param name="cancellationToken">A token to cancel the task.</param>
    /// <exception cref="InvalidTerraformPackageException">The archive can't be read, or has no such folder.</exception>
    public static async Task RepackAsync(Stream source, string subdirectory, Stream destination, CancellationToken cancellationToken)
    {
        var prefix = string.IsNullOrEmpty(subdirectory) ? string.Empty : subdirectory.Trim('/') + "/";
        var found = false;

        try
        {
            await using var gzipIn = new GZipStream(source, CompressionMode.Decompress, leaveOpen: true);
            await using var reader = new TarReader(gzipIn, leaveOpen: true);
            await using var gzipOut = new GZipStream(destination, CompressionLevel.Optimal, leaveOpen: true);
            await using var writer = new TarWriter(gzipOut, TarEntryFormat.Pax, leaveOpen: true);

            // The data is copied, since the writer needs to know an entry's length before it writes it.
            while (await reader.GetNextEntryAsync(copyData: true, cancellationToken) is { } entry)
            {
                if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile or TarEntryType.Directory or TarEntryType.SymbolicLink))
                {
                    continue;
                }

                // Strip the top folder, then keep what is below the module's folder.
                var name = entry.Name.Replace('\\', '/');
                var slash = name.IndexOf('/', StringComparison.Ordinal);
                if (slash < 0)
                {
                    continue;
                }

                name = name[(slash + 1)..];
                if (!name.StartsWith(prefix, StringComparison.Ordinal))
                {
                    continue;
                }

                name = name[prefix.Length..];
                if (name.Length == 0 || name == "/")
                {
                    continue;
                }

                found = true;
                var type = entry.EntryType == TarEntryType.V7RegularFile ? TarEntryType.RegularFile : entry.EntryType;
                var copy = new PaxTarEntry(type, name)
                {
                    Mode = entry.Mode,
                    ModificationTime = entry.ModificationTime,
                };

                if (type == TarEntryType.RegularFile)
                {
                    copy.DataStream = entry.DataStream;
                }
                else if (type == TarEntryType.SymbolicLink)
                {
                    copy.LinkName = entry.LinkName;
                }

                await writer.WriteEntryAsync(copy, cancellationToken);
            }
        }
        catch (Exception e) when (e is InvalidDataException or FormatException)
        {
            throw new InvalidTerraformPackageException("The repository archive can't be read: " + e.Message, e);
        }

        if (!found)
        {
            throw new InvalidTerraformPackageException($"The repository archive has no folder {subdirectory}.");
        }
    }
}
