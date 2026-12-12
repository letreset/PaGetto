using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace PaGetto.Core.Conda;

/// <summary>
/// The process-wide store of the conda indexes that are too large to keep in memory: the indexes
/// of mirrors such as conda-forge, and the indexes of feeds merged with them, with their compressed
/// forms. Each is a temporary file in a slot (e.g. a feed's <c>linux-64/repodata.json.zst</c>); a
/// new file replaces the slot's old one, which is deleted. Concurrent requests for the same content
/// share one build, which runs without their cancellation.
/// </summary>
public sealed class CondaIndexFiles : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "pagetto-conda", Guid.NewGuid().ToString("N"));

    private readonly ConcurrentDictionary<string, BuiltFile> _built = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, CondaUpstreamIndex> _upstream = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Lazy<Task<string>>> _building = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Lazy<Task<CondaUpstreamIndex>>> _refreshing = new(StringComparer.Ordinal);

    /// <summary>
    /// A new path for a file of the store.
    /// </summary>
    public string NewPath()
    {
        Directory.CreateDirectory(_folder);
        return Path.Combine(_folder, Guid.NewGuid().ToString("N"));
    }

    /// <summary>
    /// Returns the file of <paramref name="slot"/> when it was built for <paramref name="buildKey"/>,
    /// or builds it.
    /// </summary>
    /// <param name="slot">The file's slot.</param>
    /// <param name="buildKey">Identifies the content: the same key means the same content.</param>
    /// <param name="build">Writes the content to the path it is given.</param>
    /// <param name="cancellationToken">Stops this caller from waiting, without cancelling the shared build.</param>
    /// <returns>The file's path.</returns>
    public async Task<string> GetOrBuildAsync(string slot, string buildKey, Func<string, Task> build, CancellationToken cancellationToken)
    {
        if (_built.TryGetValue(slot, out var built) && built.BuildKey == buildKey && File.Exists(built.Path))
        {
            return built.Path;
        }

        var key = slot + "\n" + buildKey;
        var lazy = _building.GetOrAdd(key, _ => new Lazy<Task<string>>(() => BuildAsync(slot, buildKey, build)));
        try
        {
            return await lazy.Value.WaitAsync(cancellationToken);
        }
        finally
        {
            if (lazy.Value.IsCompleted)
            {
                _building.TryRemove(new(key, lazy));
            }
        }
    }

    /// <summary>
    /// Returns a mirror's index while it has not expired, or refreshes it.
    /// </summary>
    /// <param name="slot">The index's slot: the feed, mirror and subdir.</param>
    /// <param name="feedUpdatedAtUtc">The feed's settings; an index read with others is read again.</param>
    /// <param name="refresh">
    /// Reads the index, given the current one to revalidate (null if there is none) and a path for
    /// a new file. It returns the current one again when it is unchanged.
    /// </param>
    /// <param name="cancellationToken">Stops this caller from waiting, without cancelling the shared refresh.</param>
    public async Task<CondaUpstreamIndex> GetUpstreamAsync(
        string slot,
        DateTime feedUpdatedAtUtc,
        Func<CondaUpstreamIndex, string, Task<CondaUpstreamIndex>> refresh,
        CancellationToken cancellationToken)
    {
        _upstream.TryGetValue(slot, out var current);
        if (current != null && current.FeedUpdatedAtUtc == feedUpdatedAtUtc && current.ExpiresAtUtc > DateTime.UtcNow)
        {
            return current;
        }

        var lazy = _refreshing.GetOrAdd(slot, _ => new Lazy<Task<CondaUpstreamIndex>>(() => RefreshAsync(slot, current?.FeedUpdatedAtUtc == feedUpdatedAtUtc ? current : null, refresh)));
        try
        {
            return await lazy.Value.WaitAsync(cancellationToken);
        }
        finally
        {
            if (lazy.Value.IsCompleted)
            {
                _refreshing.TryRemove(new(slot, lazy));
            }
        }
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_folder))
            {
                Directory.Delete(_folder, recursive: true);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A file still open is left to the temporary folder's cleanup.
        }
    }

    private async Task<string> BuildAsync(string slot, string buildKey, Func<string, Task> build)
    {
        // Leaves the request's context, so the build doesn't hold it.
        await Task.Yield();

        var path = NewPath();
        try
        {
            await build(path);
        }
        catch
        {
            TryDelete(path);
            throw;
        }

        var previous = _built.TryGetValue(slot, out var old) ? old : null;
        _built[slot] = new BuiltFile(buildKey, path);
        if (previous != null && previous.Path != path)
        {
            TryDelete(previous.Path);
        }

        return path;
    }

    private async Task<CondaUpstreamIndex> RefreshAsync(string slot, CondaUpstreamIndex current, Func<CondaUpstreamIndex, string, Task<CondaUpstreamIndex>> refresh)
    {
        await Task.Yield();

        var path = NewPath();
        CondaUpstreamIndex index;
        try
        {
            index = await refresh(current, path);
        }
        catch
        {
            TryDelete(path);
            throw;
        }

        if (index.Path != path)
        {
            TryDelete(path);
        }

        var previous = _upstream.TryGetValue(slot, out var old) ? old : null;
        _upstream[slot] = index;
        if (previous?.Path != null && previous.Path != index.Path)
        {
            TryDelete(previous.Path);
        }

        return index;
    }

    private static void TryDelete(string path)
    {
        try
        {
            // Readers open the files with FileShare.Delete, so a file being served can be deleted.
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Left to the temporary folder's cleanup.
        }
    }

    private sealed record BuiltFile(string BuildKey, string Path);
}
