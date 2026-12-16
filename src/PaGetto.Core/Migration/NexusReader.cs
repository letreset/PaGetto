using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using PaGetto.Core.Entities;

namespace PaGetto.Core.Migration;

/// <summary>
/// Reads a repository of a Sonatype Nexus Repository 3 server through its components API.
/// See: https://help.sonatype.com/en/components-api.html
/// </summary>
internal sealed class NexusReader : IRepositoryReader
{
    private readonly string _baseUrl;
    private readonly string _repository;

    public NexusReader(string baseUrl, string repository)
    {
        _baseUrl = baseUrl;
        _repository = repository;
    }

    private string RepositoryUrl => $"{_baseUrl}/repository/{Uri.EscapeDataString(_repository)}/";

    public string GetIndexUrl(FeedType type)
    {
        return type == FeedType.PyPI ? RepositoryUrl + "simple/" : RepositoryUrl;
    }

    public async Task<IReadOnlyList<RepositoryFile>> ListFilesAsync(HttpClient client, FeedType type, CancellationToken cancellationToken)
    {
        var files = new List<RepositoryFile>();
        string continuationToken = null;
        do
        {
            var url = $"{_baseUrl}/service/rest/v1/components?repository={Uri.EscapeDataString(_repository)}";
            if (continuationToken != null)
            {
                url += $"&continuationToken={Uri.EscapeDataString(continuationToken)}";
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            using var page = await client.ReadJsonAsync(
                request,
                $"{_baseUrl} has no repository '{_repository}', or is not a Nexus Repository 3 server.",
                cancellationToken);

            if (!page.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
            {
                throw new RepositoryImportException($"{request.RequestUri} answered something else than a list of components.");
            }

            foreach (var component in items.EnumerateArray())
            {
                var format = component.GetStringOrNull("format");
                if (format != GetFormat(type))
                {
                    throw new RepositoryImportException($"'{_repository}' has the format {format}, but the feed is of type {type}.");
                }

                foreach (var asset in component.GetProperty("assets").EnumerateArray())
                {
                    files.Add(ReadFile(component, asset, type));
                }
            }

            continuationToken = page.RootElement.GetStringOrNull("continuationToken");
        }
        while (continuationToken != null);

        return files;
    }

    private RepositoryFile ReadFile(JsonElement component, JsonElement asset, FeedType type)
    {
        // Older versions leave the leading slash out.
        var path = asset.GetStringOrNull("path").TrimStart('/');
        var name = component.GetStringOrNull("name");
        if (type == FeedType.Npm && component.GetStringOrNull("group") is { } scope)
        {
            name = $"@{scope}/{name}";
        }

        var checksums = asset.TryGetProperty("checksum", out var checksum) ? checksum : default;

        return new RepositoryFile
        {
            Path = path,

            // Not the asset's downloadUrl: it has the host the server is configured with, which may
            // not be the one it is reached at.
            Url = RepositoryUrl + RepositoryReaderExtensions.EscapePath(path),
            PackageName = type == FeedType.Maven ? null : name,
            PackageVersion = type == FeedType.Maven ? null : component.GetStringOrNull("version"),
            Size = asset.GetInt64OrNull("fileSize"),
            Sha1 = checksums.GetStringOrNull("sha1"),
            Sha256 = checksums.GetStringOrNull("sha256"),
            CreatedAtUtc = asset.GetDateOrNull("blobCreated") ?? asset.GetDateOrNull("lastModified"),
        };
    }

    private static string GetFormat(FeedType type)
    {
        return type switch
        {
            FeedType.Maven => "maven2",
            FeedType.PyPI => "pypi",
            FeedType.Npm => "npm",
            _ => "nuget",
        };
    }
}
