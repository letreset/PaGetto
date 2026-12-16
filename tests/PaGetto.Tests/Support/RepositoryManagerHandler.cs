using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace PaGetto.Tests.Support;

/// <summary>
/// An Artifactory and a Nexus server with one repository, which answer as the real ones do
/// (Artifactory 7.77, Nexus 3.76). Nexus lists one component on each page.
/// </summary>
internal sealed class RepositoryManagerHandler : HttpMessageHandler
{
    public const string ArtifactoryUrl = "https://repo.test/artifactory";
    public const string NexusUrl = "https://nexus.test";
    public const string Repository = "my-repo";
    public const string Username = "reader";
    public const string Password = "secret";

    public static readonly DateTime Created = new(2018, 5, 6, 7, 8, 9, DateTimeKind.Utc);

    private readonly Dictionary<string, (string ContentType, byte[] Content)> _files = new(StringComparer.Ordinal);
    private readonly JsonArray _aqlResults = [];
    private readonly List<JsonObject> _components = [];

    /// <summary>
    /// The package type of the Artifactory repository, e.g. <c>Npm</c>.
    /// </summary>
    public string PackageType { get; init; }

    /// <summary>
    /// The paths of the repository that were downloaded.
    /// </summary>
    public List<string> Downloads { get; } = [];

    /// <summary>
    /// Paths of the repository that can't be downloaded.
    /// </summary>
    public HashSet<string> Broken { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether downloads fail as if the server was gone.
    /// </summary>
    public bool IsGone { get; set; }

    /// <summary>
    /// Adds a file to the Artifactory repository, with the properties Artifactory sets for a package.
    /// </summary>
    public void AddToArtifactory(string path, byte[] content, params (string Key, string Value)[] properties)
    {
        var slash = path.LastIndexOf('/');
        _files[$"/artifactory/{Repository}/{path}"] = ("application/octet-stream", content);
        _aqlResults.Add(new JsonObject
        {
            ["repo"] = Repository,
            ["path"] = slash < 0 ? "." : path[..slash],
            ["name"] = path[(slash + 1)..],
            ["size"] = content.Length,
            ["created"] = "2018-05-06T07:08:09.000Z",
            ["actual_sha1"] = Sha1(content),
            ["sha256"] = PyPITestClient.Sha256(content),
            ["properties"] = new JsonArray(properties.Select(p => (JsonNode)new JsonObject { ["key"] = p.Key, ["value"] = p.Value }).ToArray()),
        });
    }

    /// <summary>
    /// Adds a component with one asset to the Nexus repository.
    /// </summary>
    public void AddToNexus(string format, string group, string name, string version, string path, byte[] content)
    {
        _files[$"/repository/{Repository}/{path}"] = ("application/octet-stream", content);

        // Nexus has only the SHA-1 of npm packages.
        var checksum = new JsonObject { ["sha1"] = Sha1(content) };
        if (format != "npm")
        {
            checksum["sha256"] = PyPITestClient.Sha256(content);
        }

        _components.Add(new JsonObject
        {
            ["format"] = format,
            ["group"] = group,
            ["name"] = name,
            ["version"] = version,
            ["assets"] = new JsonArray(new JsonObject
            {
                ["downloadUrl"] = $"http://internal.invalid/repository/{Repository}/{path}",
                ["path"] = "/" + path,
                ["checksum"] = checksum,
                ["fileSize"] = content.Length,
                ["lastModified"] = "2018-05-06T07:08:09.000+00:00",
                ["blobCreated"] = "2018-05-06T10:08:09.000+03:00",
            }),
        });
    }

    /// <summary>
    /// Serves a document at a path of the server, e.g. the index of a package.
    /// </summary>
    public void AddDocument(string path, string contentType, string content)
    {
        _files[path] = (contentType, Encoding.UTF8.GetBytes(content));
    }

    /// <summary>
    /// Replaces the content of a path without changing what the server lists about it.
    /// </summary>
    public void Damage(string path)
    {
        _files[path] = ("application/octet-stream", "damaged"u8.ToArray());
    }

    public static string Sha1(byte[] content)
    {
#pragma warning disable CA5350 // What the servers list, not for security.
        return Convert.ToHexStringLower(SHA1.HashData(content));
#pragma warning restore CA5350
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{Username}:{Password}"));
        if (request.Headers.Authorization?.ToString() != "Basic " + credentials)
        {
            return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        }

        var url = request.RequestUri!;
        switch (Uri.UnescapeDataString(url.AbsolutePath))
        {
            case "/artifactory/api/repositories":
                return Json(new JsonArray(new JsonObject { ["key"] = Repository, ["type"] = "LOCAL", ["packageType"] = PackageType }));

            case "/artifactory/api/search/aql":
                var query = await request.Content!.ReadAsStringAsync(cancellationToken);
                var results = query.StartsWith($$"""items.find({"repo":"{{Repository}}","type":"file"}).include(""", StringComparison.Ordinal)
                    ? _aqlResults.DeepClone()
                    : new JsonArray();
                return Json(new JsonObject { ["results"] = results, ["range"] = new JsonObject { ["start_pos"] = 0 } });

            case "/service/rest/v1/components" when url.Query.StartsWith($"?repository={Repository}", StringComparison.Ordinal):
                var page = url.Query.Contains("continuationToken=", StringComparison.Ordinal) ? int.Parse(url.Query[(url.Query.LastIndexOf('=') + 1)..]) : 0;
                return Json(new JsonObject
                {
                    ["items"] = new JsonArray(_components.Skip(page).Take(1).Select(c => c.DeepClone()).ToArray()),
                    ["continuationToken"] = page + 1 < _components.Count ? $"{page + 1}" : null,
                });

            case var path when _files.TryGetValue(path, out var file):
                var marker = $"/{Repository}/";
                if (file.ContentType == "application/octet-stream")
                {
                    var name = path[(path.IndexOf(marker, StringComparison.Ordinal) + marker.Length)..];
                    if (IsGone)
                    {
                        throw new HttpRequestException("Connection refused.");
                    }

                    if (Broken.Contains(name))
                    {
                        return new HttpResponseMessage(HttpStatusCode.NotFound);
                    }

                    Downloads.Add(name);
                }

                var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(file.Content) };
                response.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(file.ContentType);
                return response;

            default:
                return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    private static HttpResponseMessage Json(JsonNode body)
    {
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
    }
}
