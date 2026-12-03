using System;
using Microsoft.Extensions.Caching.Memory;

namespace PaGetto.Core.Oci;

/// <summary>
/// The bearer tokens the token services of upstream registries issued, by mirror, credentials and
/// scope, kept until shortly before they expire. Registries such as Docker Hub hand out a token per
/// repository and limit how often they do, so a token serves every request of its scope. Singleton.
/// </summary>
public sealed class OciUpstreamTokenCache : IDisposable
{
    // How long before its expiry a token is no longer used, so it doesn't expire on the way.
    private static readonly TimeSpan Margin = TimeSpan.FromSeconds(30);

    private readonly MemoryCache _cache = new(new MemoryCacheOptions { SizeLimit = 10_000 });

    public string GetOrNull(string key)
    {
        return _cache.TryGetValue(key, out string token) ? token : null;
    }

    public void Set(string key, string token, TimeSpan lifetime)
    {
        var duration = lifetime - Margin;
        if (duration > TimeSpan.Zero)
        {
            _cache.Set(key, token, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = duration, Size = 1 });
        }
    }

    public void Dispose()
    {
        _cache.Dispose();
    }
}
