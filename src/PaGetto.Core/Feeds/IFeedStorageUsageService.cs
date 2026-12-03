using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace PaGetto.Core.Feeds;

/// <summary>
/// How much storage the packages of a feed use: the sizes of its NuGet packages and of its
/// versions of other feed types, published or mirrored, quarantined ones included. Symbol
/// packages are not counted.
/// </summary>
public interface IFeedStorageUsageService
{
    /// <summary>
    /// The bytes the packages of a feed use.
    /// </summary>
    Task<long> GetUsedBytesAsync(Guid feedId, CancellationToken cancellationToken);

    /// <summary>
    /// The bytes the packages of every feed use, by feed id. A feed without packages is left out.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, long>> GetUsedBytesByFeedAsync(CancellationToken cancellationToken);
}
