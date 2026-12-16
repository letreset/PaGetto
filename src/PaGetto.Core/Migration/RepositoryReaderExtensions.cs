using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace PaGetto.Core.Migration;

/// <summary>
/// What the repository readers share.
/// </summary>
internal static class RepositoryReaderExtensions
{
    /// <summary>
    /// Sends a request to the server's API and reads the JSON it answers.
    /// </summary>
    /// <exception cref="RepositoryImportException">The server answers something else.</exception>
    public static async Task<JsonDocument> ReadJsonAsync(this HttpClient client, HttpRequestMessage request, string notFoundMessage, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            switch (response.StatusCode)
            {
                case HttpStatusCode.Unauthorized:
                    throw new RepositoryImportException($"{request.RequestUri} refused the credentials, or needs some.");
                case HttpStatusCode.Forbidden:
                    throw new RepositoryImportException($"{request.RequestUri} refused the request: the account may not read the repository through the API.");
                case HttpStatusCode.NotFound:
                    throw new RepositoryImportException(notFoundMessage);
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new RepositoryImportException($"{request.RequestUri} answered {(int)response.StatusCode}.");
            }

            await using var content = await response.Content.ReadAsStreamAsync(cancellationToken);
            return await JsonDocument.ParseAsync(content, cancellationToken: cancellationToken);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException
            || (e is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new RepositoryImportException($"{request.RequestUri} can't be read: {e.Message}", e);
        }
    }

    public static string GetStringOrNull(this JsonElement element, string property)
    {
        return element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(property, out var value)
            && value.ValueKind == JsonValueKind.String
            && value.GetString().Length > 0
            ? value.GetString()
            : null;
    }

    public static long? GetInt64OrNull(this JsonElement element, string property)
    {
        return element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number)
            ? number
            : null;
    }

    public static DateTime? GetDateOrNull(this JsonElement element, string property)
    {
        return element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String && value.TryGetDateTimeOffset(out var date)
            ? date.UtcDateTime
            : null;
    }

    public static string EscapePath(string path)
    {
        return string.Join('/', path.Split('/').Select(Uri.EscapeDataString));
    }
}
