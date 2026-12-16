using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using PaGetto.Core.Entities;

namespace PaGetto.Core.Migration;

/// <summary>
/// Reads a repository of a repository manager through its API.
/// </summary>
internal interface IRepositoryReader
{
    /// <summary>
    /// Lists the files of the repository.
    /// </summary>
    /// <param name="client">A client that signs in to the server.</param>
    /// <param name="type">The type the repository must have.</param>
    /// <param name="cancellationToken">A token to cancel the task.</param>
    /// <exception cref="RepositoryImportException">The repository can't be read, or is of another type.</exception>
    Task<IReadOnlyList<RepositoryFile>> ListFilesAsync(HttpClient client, FeedType type, CancellationToken cancellationToken);

    /// <summary>
    /// The URL at which the repository speaks the protocol of the npm or Python clients.
    /// </summary>
    string GetIndexUrl(FeedType type);
}
