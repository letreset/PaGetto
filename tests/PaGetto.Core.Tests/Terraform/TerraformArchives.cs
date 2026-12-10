using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace PaGetto.Core.Tests.Terraform;

/// <summary>
/// Archives for the tests of Terraform modules.
/// </summary>
public static class TerraformArchives
{
    /// <summary>
    /// A .tar.gz with the given files and folders, as GitHub or tar writes it.
    /// </summary>
    public static MemoryStream TarGz(params (string Path, string Content)[] files)
    {
        var stream = new MemoryStream();
        using (var gzip = new GZipStream(stream, CompressionLevel.Fastest, leaveOpen: true))
        using (var tar = new TarWriter(gzip, TarEntryFormat.Pax, leaveOpen: true))
        {
            foreach (var (path, content) in files)
            {
                // A path ending with a slash is a folder, as GitHub's archives have them.
                tar.WriteEntry(path.EndsWith('/')
                    ? new PaxTarEntry(TarEntryType.Directory, path)
                    : new PaxTarEntry(TarEntryType.RegularFile, path) { DataStream = new MemoryStream(Encoding.UTF8.GetBytes(content)) });
            }
        }

        stream.Position = 0;
        return stream;
    }
}
