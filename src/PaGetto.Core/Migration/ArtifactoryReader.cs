using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using PaGetto.Core.Entities;

namespace PaGetto.Core.Migration;

/// <summary>
/// Reads a local repository of an Artifactory server, or the cache of a remote one. Its files are
/// listed with one AQL query, since the other ways to list them need a commercial edition.
/// See: https://jfrog.com/help/r/jfrog-rest-apis/artifactory-query-language
/// </summary>
internal sealed class ArtifactoryReader : IRepositoryReader
{
    private readonly string _baseUrl;
    private readonly string _repository;

    public ArtifactoryReader(string baseUrl, string repository)
    {
        _baseUrl = baseUrl;
        _repository = repository;
    }

    public string GetIndexUrl(FeedType type)
    {
        return type == FeedType.PyPI
            ? $"{_baseUrl}/api/pypi/{Uri.EscapeDataString(_repository)}/simple/"
            : $"{_baseUrl}/api/npm/{Uri.EscapeDataString(_repository)}/";
    }

    public async Task<IReadOnlyList<RepositoryFile>> ListFilesAsync(HttpClient client, FeedType type, CancellationToken cancellationToken)
    {
        await CheckRepositoryAsync(client, type, cancellationToken);

        var criteria = JsonSerializer.Serialize(new { repo = _repository, type = "file" });
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{_baseUrl}/api/search/aql")
        {
            Content = new StringContent(
                $"items.find({criteria}).include(\"repo\",\"path\",\"name\",\"size\",\"created\",\"actual_sha1\",\"sha256\",\"property.*\")",
                Encoding.UTF8,
                "text/plain"),
        };
        using var document = await client.ReadJsonAsync(request, GetNotFoundMessage(), cancellationToken);

        if (!document.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
        {
            throw new RepositoryImportException($"{request.RequestUri} answered something else than a list of files.");
        }

        // Artifactory says so when its own limit cut the results off.
        if (document.RootElement.TryGetProperty("range", out var range) && range.GetStringOrNull("notification") is { } notification)
        {
            throw new RepositoryImportException($"Artifactory didn't list every file of '{_repository}': {notification}");
        }

        return results.EnumerateArray().Select(item => ReadFile(item, type)).ToList();
    }

    private async Task CheckRepositoryAsync(HttpClient client, FeedType type, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{_baseUrl}/api/repositories");
        using var document = await client.ReadJsonAsync(request, GetNotFoundMessage(), cancellationToken);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        // The cache of a remote repository ("npm-remote-cache") can be read but is not in the list.
        var repository = document.RootElement.EnumerateArray().FirstOrDefault(r => r.GetStringOrNull("key") == _repository);
        if (repository.ValueKind == JsonValueKind.Undefined)
        {
            return;
        }

        if (string.Equals(repository.GetStringOrNull("type"), "VIRTUAL", StringComparison.OrdinalIgnoreCase))
        {
            throw new RepositoryImportException($"'{_repository}' is a virtual repository, which has no files of its own. Import the repositories it combines.");
        }

        if (string.Equals(repository.GetStringOrNull("type"), "REMOTE", StringComparison.OrdinalIgnoreCase))
        {
            throw new RepositoryImportException($"'{_repository}' is a remote repository. Import '{_repository}-cache' to copy what it has cached, or give the feed a mirror instead.");
        }

        var packageType = repository.GetStringOrNull("packageType");
        if (packageType != null && !GetPackageTypes(type).Contains(packageType, StringComparer.OrdinalIgnoreCase))
        {
            throw new RepositoryImportException($"'{_repository}' has the package type {packageType}, but the feed is of type {type}.");
        }
    }

    private RepositoryFile ReadFile(JsonElement item, FeedType type)
    {
        var folder = item.GetStringOrNull("path");
        var name = item.GetStringOrNull("name");

        // The path of a file at the root is a dot.
        var path = folder is null or "." ? name : $"{folder}/{name}";
        var prefix = type switch
        {
            FeedType.NuGet => "nuget.",
            FeedType.Npm => "npm.",
            FeedType.PyPI => "pypi.",
            _ => null,
        };

        return new RepositoryFile
        {
            Path = path,
            Url = $"{_baseUrl}/{Uri.EscapeDataString(_repository)}/{RepositoryReaderExtensions.EscapePath(path)}",
            PackageName = prefix == null ? null : GetPropertyOrNull(item, prefix + (type == FeedType.NuGet ? "id" : "name")),
            PackageVersion = prefix == null ? null : GetPropertyOrNull(item, prefix + "version"),
            Size = item.GetInt64OrNull("size"),
            Sha1 = item.GetStringOrNull("actual_sha1"),
            Sha256 = item.GetStringOrNull("sha256"),
            CreatedAtUtc = item.GetDateOrNull("created"),
        };
    }

    private string GetNotFoundMessage()
    {
        return $"{_baseUrl} is not an Artifactory server. Its URL usually ends with /artifactory.";
    }

    private static string[] GetPackageTypes(FeedType type)
    {
        return type == FeedType.Maven ? ["maven", "gradle", "sbt"] : [type.ToString()];
    }

    /// <summary>
    /// A property Artifactory set when it indexed the package.
    /// </summary>
    private static string GetPropertyOrNull(JsonElement item, string key)
    {
        return item.TryGetProperty("properties", out var properties) && properties.ValueKind == JsonValueKind.Array
            ? properties.EnumerateArray().FirstOrDefault(p => p.GetStringOrNull("key") == key).GetStringOrNull("value")
            : null;
    }
}
