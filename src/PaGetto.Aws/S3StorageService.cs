using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Amazon.S3;
using Amazon.S3.Model;
using PaGetto.Core.Storage;
using Microsoft.Extensions.Options;

namespace PaGetto.Aws;

public class S3StorageService : IStorageService
{
    private const string Separator = "/";
    private readonly string _bucket;
    private readonly string _prefix;
    private readonly bool _useChunkEncoding;
    private readonly AmazonS3Client _client;

    public S3StorageService(IOptionsSnapshot<S3StorageOptions> options, AmazonS3Client client)
    {
        ArgumentNullException.ThrowIfNull(options);

        _bucket = options.Value.Bucket;
        _prefix = options.Value.Prefix;
        _useChunkEncoding = options.Value.UseChunkEncoding;
        _client = client ?? throw new ArgumentNullException(nameof(client));

        if (!string.IsNullOrEmpty(_prefix) && !_prefix.EndsWith(Separator))
            _prefix += Separator;
    }

    private string PrepareKey(string path)
    {
        return _prefix + path.Replace("\\", Separator);
    }

    public async Task<Stream> GetAsync(string path, CancellationToken cancellationToken = default)
    {
        var stream = new MemoryStream();

        try
        {
            using (var request = await _client.GetObjectAsync(_bucket, PrepareKey(path), cancellationToken))
            {
                await request.ResponseStream.CopyToAsync(stream, cancellationToken);
            }

            stream.Seek(0, SeekOrigin.Begin);
        }
        catch (Exception)
        {
            stream.Dispose();

            // TODO
            throw;
        }

        return stream;
    }

    public Task<Uri> GetDownloadUriAsync(string path, CancellationToken cancellationToken = default)
    {
        var url = _client.GetPreSignedURL(new GetPreSignedUrlRequest
        {
            BucketName = _bucket,
            Key = PrepareKey(path)
        });

        return Task.FromResult(new Uri(url));
    }

    public async Task<StoragePutResult> PutAsync(string path, Stream content, string contentType, CancellationToken cancellationToken = default)
    {
        // TODO: Uploads should be idempotent. This should fail if and only if the blob
        // already exists but has different content.

        using var seekableContent = new MemoryStream();
        await content.CopyToAsync(seekableContent, 4096, cancellationToken);

        seekableContent.Seek(0, SeekOrigin.Begin);

        await _client.PutObjectAsync(new PutObjectRequest
        {
            BucketName = _bucket,
            Key = PrepareKey(path),
            InputStream = seekableContent,
            ContentType = contentType,
            AutoResetStreamPosition = false,
            AutoCloseStream = false,
            UseChunkEncoding = _useChunkEncoding
        }, cancellationToken);

        return StoragePutResult.Success;
    }

    public async Task DeleteAsync(string path, CancellationToken cancellationToken = default)
    {
        await _client.DeleteObjectAsync(_bucket, PrepareKey(path), cancellationToken);
    }

    public async IAsyncEnumerable<string> ListAsync(string prefix, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var request = new ListObjectsV2Request
        {
            BucketName = _bucket,
            Prefix = string.IsNullOrEmpty(prefix) ? _prefix : PrepareKey(prefix).TrimEnd('/') + Separator,
        };

        var prefixLength = _prefix?.Length ?? 0;
        ListObjectsV2Response response;
        do
        {
            response = await _client.ListObjectsV2Async(request, cancellationToken);
            foreach (var item in response.S3Objects ?? [])
            {
                yield return item.Key[prefixLength..];
            }

            request.ContinuationToken = response.NextContinuationToken;
        }
        while (response.IsTruncated == true);
    }
}
