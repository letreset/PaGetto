using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PaGetto.Core.Storage;

/// <summary>
/// A minimal storage implementation, used for advanced scenarios.
/// </summary>
public class NullStorageService : IStorageService
{
    public Task DeleteAsync(string path, CancellationToken cancellationToken = default)
    {
        return Task.CompletedTask;
    }

    public Task<Stream> GetAsync(string path, CancellationToken cancellationToken = default)
    {
        return Task.FromResult<Stream>(null);
    }

    public Task<Uri> GetDownloadUriAsync(string path, CancellationToken cancellationToken = default)
    {
        return Task.FromResult<Uri>(null);
    }

    public Task<StoragePutResult> PutAsync(
        string path,
        Stream content,
        string contentType,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(StoragePutResult.Success);
    }

    public IAsyncEnumerable<string> ListAsync(string prefix, CancellationToken cancellationToken = default)
    {
        return AsyncEnumerable.Empty<string>();
    }
}
