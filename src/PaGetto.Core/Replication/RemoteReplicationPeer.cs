using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using PaGetto.Core.Entities;
using PaGetto.Core.Transfer;

namespace PaGetto.Core.Replication;

/// <summary>
/// A feed of another PaGetto server, through its <c>api/v1/replication</c> endpoints.
/// </summary>
public sealed class RemoteReplicationPeer : IReplicationPeer, IDisposable
{
    private const string ApiKeyHeader = "X-NuGet-ApiKey";
    private const string ServiceIndexPath = "/v3/index.json";
    private const string NotAFeedMessage = "The URL is not a feed of a PaGetto server that supports replication.";

    // Long enough for a large package over a slow line; a server that can't be reached fails sooner.
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromHours(1);

    private readonly HttpClient _client;

    /// <param name="handler">Sends the requests; not disposed.</param>
    /// <param name="feed">The feed whose replication settings name the other server.</param>
    public RemoteReplicationPeer(HttpMessageHandler handler, Feed feed)
    {
        ArgumentNullException.ThrowIfNull(feed);

        _client = new HttpClient(handler, disposeHandler: false)
        {
            BaseAddress = new Uri(GetFeedUrl(feed.ReplicationUrl) + "/api/v1/replication/"),
            Timeout = RequestTimeout,
        };
        _client.DefaultRequestHeaders.UserAgent.ParseAdd("PaGetto-Replication");

        if (!string.IsNullOrEmpty(feed.ReplicationUsername))
        {
            var credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{feed.ReplicationUsername}:{feed.ReplicationToken}"));
            _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", credentials);
        }
        else if (!string.IsNullOrEmpty(feed.ReplicationToken))
        {
            _client.DefaultRequestHeaders.Add(ApiKeyHeader, feed.ReplicationToken);
        }
    }

    public async Task<FeedInventory> GetInventoryAsync(bool includeQuarantined, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Get, includeQuarantined ? "inventory?includeQuarantined=true" : "inventory", null, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            throw new HttpRequestException(NotAFeedMessage, null, response.StatusCode);
        }

        FeedInventory inventory;
        try
        {
            inventory = await response.Content.ReadFromJsonAsync<FeedInventory>(FeedInventory.Json, cancellationToken);
        }
        catch (JsonException e)
        {
            throw new HttpRequestException(NotAFeedMessage, e);
        }

        if (inventory?.FormatVersion != FeedInventory.CurrentFormatVersion)
        {
            throw new HttpRequestException("The other server runs a version of PaGetto this one can't replicate with. Upgrade both to the same version.");
        }

        return inventory;
    }

    public async Task<Stream> ExportVersionOrNullAsync(string name, string version, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Get, GetVersionPath("versions", name, version), null, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        var file = BundleService.CreateTempFile();
        try
        {
            await response.Content.CopyToAsync(file, cancellationToken);
            file.Position = 0;
            return file;
        }
        catch
        {
            await file.DisposeAsync();
            throw;
        }
    }

    public async Task ImportVersionAsync(Stream bundle, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Post, "versions", CreateContent(bundle, "application/zip"), cancellationToken);
        EnsureFound(response);
    }

    public Task<bool> SetListedAsync(string name, string version, bool listed, CancellationToken cancellationToken)
    {
        return ChangeAsync(HttpMethod.Put, GetVersionPath("listing", name, version) + (listed ? "&listed=true" : "&listed=false"), cancellationToken);
    }

    public Task<bool> DeleteVersionAsync(string name, string version, CancellationToken cancellationToken)
    {
        return ChangeAsync(HttpMethod.Delete, GetVersionPath("versions", name, version), cancellationToken);
    }

    public Task<bool> SetTagAsync(string name, string tag, string version, CancellationToken cancellationToken)
    {
        return ChangeAsync(HttpMethod.Put, $"{GetVersionPath("tags", name, version)}&tag={Uri.EscapeDataString(tag)}", cancellationToken);
    }

    public Task<bool> RemoveTagAsync(string name, string tag, CancellationToken cancellationToken)
    {
        return ChangeAsync(HttpMethod.Delete, $"tags?name={Uri.EscapeDataString(name)}&tag={Uri.EscapeDataString(tag)}", cancellationToken);
    }

    public Task<bool> HasBlobAsync(string digest, CancellationToken cancellationToken)
    {
        return ChangeAsync(HttpMethod.Head, GetBlobPath(digest), cancellationToken);
    }

    public async Task<Stream> OpenBlobOrNullAsync(string digest, CancellationToken cancellationToken)
    {
        // Not disposed here: the response is freed with the stream of its content.
        var response = await SendAsync(HttpMethod.Get, GetBlobPath(digest), null, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            response.Dispose();
            return null;
        }

        return await response.Content.ReadAsStreamAsync(cancellationToken);
    }

    public async Task PutBlobAsync(string digest, Stream content, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Put, GetBlobPath(digest), CreateContent(content, "application/octet-stream"), cancellationToken);
        EnsureFound(response);
    }

    public void Dispose()
    {
        _client.Dispose();
    }

    /// <summary>
    /// The feed's URL without a slash at the end. The service index URL, which Admin &gt; Feeds
    /// copies, works too.
    /// </summary>
    private static string GetFeedUrl(string url)
    {
        url = url.TrimEnd('/');
        return url.EndsWith(ServiceIndexPath, StringComparison.OrdinalIgnoreCase) ? url[..^ServiceIndexPath.Length] : url;
    }

    // In the query, since names have slashes, which servers and proxies treat differently when they are encoded in a path.
    private static string GetVersionPath(string path, string name, string version)
    {
        return $"{path}?name={Uri.EscapeDataString(name)}&version={Uri.EscapeDataString(version)}";
    }

    private static string GetBlobPath(string digest)
    {
        return "blobs?digest=" + Uri.EscapeDataString(digest);
    }

    private static StreamContent CreateContent(Stream stream, string mediaType)
    {
        var content = new StreamContent(stream);
        content.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
        return content;
    }

    private async Task<bool> ChangeAsync(HttpMethod method, string path, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(method, path, null, cancellationToken);
        return response.StatusCode != HttpStatusCode.NotFound;
    }

    /// <summary>
    /// Sends a request and throws for every answer but success and 404, with the detail of a problem.
    /// </summary>
    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, HttpContent content, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path) { Content = content };
        var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.IsSuccessStatusCode || response.StatusCode == HttpStatusCode.NotFound)
        {
            return response;
        }

        using (response)
        {
            var detail = await ReadDetailAsync(response, cancellationToken);
            throw new HttpRequestException(
                FormattableString.Invariant($"The other server answered {(int)response.StatusCode}") + (detail == null ? "." : $": {detail}"),
                null,
                response.StatusCode);
        }
    }

    private static void EnsureFound(HttpResponseMessage response)
    {
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            throw new HttpRequestException("The other server answered 404.", null, response.StatusCode);
        }
    }

    private static async Task<string> ReadDetailAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentType?.MediaType?.EndsWith("json", StringComparison.OrdinalIgnoreCase) != true)
        {
            return null;
        }

        try
        {
            var problem = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
            return problem.ValueKind == JsonValueKind.Object && problem.TryGetProperty("detail", out var detail) && detail.ValueKind == JsonValueKind.String
                ? detail.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
