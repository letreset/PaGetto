using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using PaGetto.Core.Artifacts;

namespace PaGetto.Core.Oci;

/// <summary>
/// Content read into a temporary file with its digest, so a blob is only stored once its digest
/// is known to be right. Layers can be gigabytes, so only SHA-256 is computed.
/// </summary>
internal sealed class OciTempFile : IDisposable
{
    private const int BufferSize = 81920;

    private OciTempFile(FileStream stream, long size, string digest)
    {
        Stream = stream;
        Size = size;
        Digest = digest;
    }

    public FileStream Stream { get; }

    public long Size { get; }

    public string Digest { get; }

    /// <exception cref="ArtifactFileTooLargeException">The content has more than <paramref name="maxBytes"/>.</exception>
    public static async Task<OciTempFile> ReadAsync(Stream source, long maxBytes, long reportedLimit, CancellationToken cancellationToken)
    {
        var file = new FileStream(
            Path.GetTempFileName(),
            FileMode.Create,
            FileAccess.ReadWrite,
            FileShare.None,
            BufferSize,
            FileOptions.DeleteOnClose | FileOptions.Asynchronous);

        try
        {
            using var sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var limited = new LimitedReadStream(source, Math.Max(0, maxBytes), () => new ArtifactFileTooLargeException(reportedLimit));
            var buffer = new byte[BufferSize];
            long size = 0;
            int read;

            while ((read = await limited.ReadAsync(buffer, cancellationToken)) > 0)
            {
                sha256.AppendData(buffer.AsSpan(0, read));
                await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                size += read;
            }

            await file.FlushAsync(cancellationToken);
            file.Position = 0;

            return new OciTempFile(file, size, OciDigest.FromSha256Hex(Convert.ToHexStringLower(sha256.GetHashAndReset())));
        }
        catch
        {
            await file.DisposeAsync();
            throw;
        }
    }

    public void Dispose()
    {
        Stream.Dispose();
    }
}
