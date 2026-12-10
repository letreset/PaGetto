using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;
using PaGetto.Core.Artifacts;
using PaGetto.Core.Authentication;
using PaGetto.Core.Entities;
using PaGetto.Core.Feeds;
using PaGetto.Core.Terraform;
using PaGetto.Web.Audit;
using PaGetto.Web.Authentication;
using PaGetto.Web.Extensions;
using PaGetto.Web.Terraform;

namespace PaGetto.Web.Controllers;

/// <summary>
/// The Terraform and OpenTofu services of Terraform feeds, at <c>terraform/</c> under the feed: the
/// module registry protocol (<c>modules/v1/</c>), the provider registry protocol
/// (<c>providers/v1/</c>), the provider network mirror protocol (<c>mirror/v1/</c>), the uploads
/// the protocols lack, and the files they point at (<c>files/{token}/</c>).
/// See: https://developer.hashicorp.com/terraform/internals/module-registry-protocol,
/// https://developer.hashicorp.com/terraform/internals/provider-registry-protocol and
/// https://developer.hashicorp.com/terraform/internals/provider-network-mirror-protocol
/// </summary>
[FeedType(FeedType.Terraform)]
[Authorize(AuthenticationSchemes = AuthenticationConstants.NugetBasicAuthenticationScheme, Policy = AuthenticationConstants.NugetUserPolicy)]
public class TerraformRegistryController : Controller
{
    private const long BytesPerMiB = 1024L * 1024;

    // The most read of the public key of a provider upload.
    private const int MaxSigningKeyBytes = 1024 * 1024;

    private const string JsonContentType = "application/json";
    private const string SigningKeyPart = "signing-key";

    private readonly ITerraformRegistryService _registry;
    private readonly IFeedContext _feedContext;
    private readonly IFeedService _feeds;
    private readonly FeedChangeAuthorizer _changes;
    private readonly IFeedSettingsResolver _feedSettings;
    private readonly TerraformDownloadTokens _tokens;
    private readonly WebAuditLog _audit;

    public TerraformRegistryController(
        ITerraformRegistryService registry,
        IFeedContext feedContext,
        IFeedService feeds,
        FeedChangeAuthorizer changes,
        IFeedSettingsResolver feedSettings,
        TerraformDownloadTokens tokens,
        WebAuditLog audit)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _feedContext = feedContext ?? throw new ArgumentNullException(nameof(feedContext));
        _feeds = feeds ?? throw new ArgumentNullException(nameof(feeds));
        _changes = changes ?? throw new ArgumentNullException(nameof(changes));
        _feedSettings = feedSettings ?? throw new ArgumentNullException(nameof(feedSettings));
        _tokens = tokens ?? throw new ArgumentNullException(nameof(tokens));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
    }

    // GET terraform/modules/v1/{namespace}/{name}/{system}/versions
    public async Task<IActionResult> ModuleVersions(string @namespace, string name, string system, CancellationToken cancellationToken)
    {
        var versions = await _registry.ListModuleVersionsOrNullAsync(_feedContext.CurrentFeed, @namespace, name, system, cancellationToken);
        if (versions == null)
        {
            return Error(StatusCodes.Status404NotFound, $"Module {@namespace}/{name}/{system} was not found.");
        }

        var list = new JsonArray(versions.Select(v => (JsonNode)new JsonObject { ["version"] = v }).ToArray());
        return JsonText(new JsonObject { ["modules"] = new JsonArray(new JsonObject { ["versions"] = list }) });
    }

    // GET terraform/modules/v1/{namespace}/{name}/{system}/{version}/download
    public async Task<IActionResult> ModuleDownload(string @namespace, string name, string system, string version, CancellationToken cancellationToken)
    {
        var download = await _registry.GetModuleDownloadOrNullAsync(_feedContext.CurrentFeed, @namespace, name, system, version, cancellationToken);
        if (download == null)
        {
            return Error(StatusCodes.Status404NotFound, $"Version {version} of module {@namespace}/{name}/{system} was not found.");
        }

        Response.Headers["X-Terraform-Get"] = download.Location ?? Url.TerraformFile(Issue(download.Release), download.Release.Manifest.File);
        return NoContent();
    }

    // PUT terraform/modules/v1/{namespace}/{name}/{system}/{version}
    // The body is the module's archive, a .tar.gz or .zip of the files of the module's folder.
    // The action has no parameters, so model binding doesn't run: its form value provider would
    // read the body as a form, which curl --data-binary sends as application/x-www-form-urlencoded.
    public async Task<IActionResult> PublishModule()
    {
        var @namespace = (string)RouteData.Values["namespace"];
        var name = (string)RouteData.Values["name"];
        var system = (string)RouteData.Values["system"];
        var version = (string)RouteData.Values["version"];
        var cancellationToken = HttpContext.RequestAborted;
        var address = $"{@namespace}/{name}/{system}";
        var denied = await CheckCanPublishAsync(address, version, cancellationToken);
        if (denied != null)
        {
            return denied;
        }

        var feed = _feedContext.CurrentFeed;
        var maxBytes = _feedSettings.GetMaxPackageSizeBytes(feed);
        if (Request.ContentLength > maxBytes)
        {
            await AuditAsync(LogLevel.Warning, "package_upload_too_large", address, version);
            return Error(StatusCodes.Status413PayloadTooLarge, $"The archive is larger than the feed's limit of {maxBytes / BytesPerMiB} MiB.");
        }

        var result = await _registry.PublishModuleAsync(feed, @namespace, name, system, version, Request.Body, maxBytes, cancellationToken);
        return await PublishedAsync(result, address, version);
    }

    // GET terraform/providers/v1/{namespace}/{type}/versions
    public async Task<IActionResult> ProviderVersions(string @namespace, string type, CancellationToken cancellationToken)
    {
        var versions = await _registry.ListProviderVersionsOrNullAsync(_feedContext.CurrentFeed, @namespace, type, cancellationToken);
        if (versions == null)
        {
            return Error(StatusCodes.Status404NotFound, $"Provider {@namespace}/{type} was not found.");
        }

        var list = versions.Select(v => (JsonNode)new JsonObject
        {
            ["version"] = v.Version,
            ["protocols"] = new JsonArray(v.Protocols.Select(p => (JsonNode)p).ToArray()),
            ["platforms"] = new JsonArray(v.Platforms
                .Select(p => (JsonNode)new JsonObject { ["os"] = p.Os, ["arch"] = p.Arch })
                .ToArray()),
        });

        return JsonText(new JsonObject { ["versions"] = new JsonArray(list.ToArray()) });
    }

    // GET terraform/providers/v1/{namespace}/{type}/{version}/download/{os}/{arch}
    public async Task<IActionResult> ProviderDownload(string @namespace, string type, string version, string os, string arch, CancellationToken cancellationToken)
    {
        var release = await _registry.GetProviderReleaseOrNullAsync(_feedContext.CurrentFeed, @namespace, type, version, cancellationToken);
        var platform = release?.Manifest.FindPlatform(os, arch);
        if (platform == null)
        {
            return Error(StatusCodes.Status404NotFound, $"Version {version} of provider {@namespace}/{type} has no package for {os}_{arch}.");
        }

        var manifest = release.Manifest;
        var token = Issue(release);
        var keys = (manifest.SigningKeys ?? []).Select(k => (JsonNode)new JsonObject
        {
            ["key_id"] = k.KeyId,
            ["ascii_armor"] = k.AsciiArmor,
            ["trust_signature"] = k.TrustSignature ?? string.Empty,
            ["source"] = k.Source ?? string.Empty,
            ["source_url"] = k.SourceUrl,
        });

        return JsonText(new JsonObject
        {
            ["protocols"] = new JsonArray((manifest.Protocols ?? [.. TerraformManifest.DefaultProtocols]).Select(p => (JsonNode)p).ToArray()),
            ["os"] = platform.Os,
            ["arch"] = platform.Arch,
            ["filename"] = platform.FileName,
            ["download_url"] = Url.TerraformFile(token, platform.FileName),
            ["shasums_url"] = Url.TerraformFile(token, TerraformNames.GetShaSumsName(manifest.Type, release.Version.Version)),
            ["shasums_signature_url"] = Url.TerraformFile(token, TerraformNames.GetShaSumsSignatureName(manifest.Type, release.Version.Version)),
            ["shasum"] = platform.Shasum,
            ["signing_keys"] = new JsonObject { ["gpg_public_keys"] = new JsonArray(keys.ToArray()) },
        });
    }

    // POST terraform/providers/v1/{namespace}/{type}/{version}
    // A multipart form with the version's files, each with its file name: a package per platform
    // (terraform-provider-{type}_{version}_{os}_{arch}.zip), the checksums file (..._SHA256SUMS), its
    // detached signature (..._SHA256SUMS.sig), optionally the registry manifest (..._manifest.json),
    // and the ASCII armored public key of the signature as "signing-key".
    // The action has no form parameters, so model binding doesn't read the files into memory.
    public async Task<IActionResult> PublishProvider()
    {
        var @namespace = (string)RouteData.Values["namespace"];
        var type = (string)RouteData.Values["type"];
        var version = (string)RouteData.Values["version"];
        var cancellationToken = HttpContext.RequestAborted;
        var address = $"{@namespace}/{type}";

        var denied = await CheckCanPublishAsync(address, version, cancellationToken);
        if (denied != null)
        {
            return denied;
        }

        if (!Microsoft.Net.Http.Headers.MediaTypeHeaderValue.TryParse(Request.ContentType, out var contentType)
            || !contentType.MediaType.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrEmpty(contentType.Boundary.Value))
        {
            await AuditAsync(LogLevel.Warning, "package_upload_invalid_package", address, version);
            return Error(StatusCodes.Status400BadRequest, "A provider version is uploaded as multipart/form-data with its files and the signing key.");
        }

        var feed = _feedContext.CurrentFeed;
        var maxBytes = _feedSettings.GetMaxPackageSizeBytes(feed);
        var files = new List<TerraformUploadedFile>();
        try
        {
            string signingKey = null;
            try
            {
                var reader = new MultipartReader(Microsoft.Net.Http.Headers.HeaderUtilities.RemoveQuotes(contentType.Boundary).Value, Request.Body);
                while (await reader.ReadNextSectionAsync(cancellationToken) is { } section)
                {
                    var (partName, fileName) = GetPartNames(section);
                    if (partName == SigningKeyPart || fileName?.EndsWith(".asc", StringComparison.OrdinalIgnoreCase) == true)
                    {
                        signingKey = await ReadTextAsync(section.Body, cancellationToken);
                    }
                    else if (!string.IsNullOrEmpty(fileName))
                    {
                        if (files.Any(f => f.FileName == fileName))
                        {
                            await AuditAsync(LogLevel.Warning, "package_upload_invalid_package", address, version);
                            return Error(StatusCodes.Status400BadRequest, $"The file {fileName} is uploaded twice.");
                        }

                        files.Add(new TerraformUploadedFile
                        {
                            FileName = fileName,
                            Content = await ArtifactFileContent.ReadAsync(section.Body, maxBytes, cancellationToken),
                        });
                    }
                }
            }
            catch (Exception e) when (e is ArtifactFileTooLargeException
                || (e is BadHttpRequestException bad && bad.StatusCode == StatusCodes.Status413PayloadTooLarge))
            {
                await AuditAsync(LogLevel.Warning, "package_upload_too_large", address, version);
                return Error(StatusCodes.Status413PayloadTooLarge, $"A file is larger than the feed's limit of {maxBytes / BytesPerMiB} MiB.");
            }
            catch (IOException)
            {
                // A body that ends before its last boundary.
                await AuditAsync(LogLevel.Warning, "package_upload_invalid_package", address, version);
                return Error(StatusCodes.Status400BadRequest, "The multipart body is incomplete.");
            }

            if (signingKey == null)
            {
                await AuditAsync(LogLevel.Warning, "package_upload_invalid_package", address, version);
                return Error(StatusCodes.Status400BadRequest, $"The ASCII armored public key of the signature is missing: send it as '{SigningKeyPart}'.");
            }

            var result = await _registry.PublishProviderAsync(feed, @namespace, type, version, files, signingKey, cancellationToken);
            return await PublishedAsync(result, address, version);
        }
        finally
        {
            foreach (var file in files)
            {
                file.Content.Dispose();
            }
        }
    }

    // GET terraform/mirror/v1/{hostname}/{namespace}/{type}/index.json and .../{version}.json
    // The provider network mirror protocol. The host name is not looked at: the feed serves its
    // providers (and its mirrors') for any host.
    public async Task<IActionResult> Mirror(string @namespace, string type, string file, CancellationToken cancellationToken)
    {
        var feed = _feedContext.CurrentFeed;
        if (file == "index.json")
        {
            var versions = await _registry.ListProviderVersionsOrNullAsync(feed, @namespace, type, cancellationToken);
            if (versions == null)
            {
                return Error(StatusCodes.Status404NotFound, $"Provider {@namespace}/{type} was not found.");
            }

            var list = new JsonObject();
            foreach (var version in versions)
            {
                list[version.Version] = new JsonObject();
            }

            return JsonText(new JsonObject { ["versions"] = list });
        }

        var requested = file.EndsWith(".json", StringComparison.Ordinal) ? file[..^".json".Length] : null;
        var release = requested == null ? null : await _registry.GetProviderReleaseOrNullAsync(feed, @namespace, type, requested, cancellationToken);
        if (release == null)
        {
            return Error(StatusCodes.Status404NotFound, $"Version {requested} of provider {@namespace}/{type} was not found.");
        }

        var token = Issue(release);
        var archives = new JsonObject();
        foreach (var platform in (release.Manifest.Platforms ?? []).Where(p => p.FileName != null))
        {
            archives[$"{platform.Os}_{platform.Arch}"] = new JsonObject
            {
                ["url"] = Url.TerraformFile(token, platform.FileName),
                ["hashes"] = new JsonArray(platform.Shasum == null ? [] : [(JsonNode)("zh:" + platform.Shasum)]),
            };
        }

        return JsonText(new JsonObject { ["archives"] = archives });
    }

    // GET terraform/files/{token}/{fileName}
    // Anonymous: the token stands for a caller that could read the feed (see TerraformDownloadTokens).
    [AllowAnonymous]
    public async Task<IActionResult> DownloadFile(string token, string fileName, CancellationToken cancellationToken)
    {
        if (!_tokens.TryRead(token, out var feedId, out var storedName, out var version))
        {
            return Error(StatusCodes.Status404NotFound, "The download link is not valid, or it expired.");
        }

        // The token names the feed that stores the version, which is a member when the link came from a group feed.
        var feed = await _feeds.GetFeedByIdAsync(feedId, cancellationToken);
        var stream = feed?.Type == FeedType.Terraform
            ? await _registry.GetFileStreamOrNullAsync(feed, storedName, version, fileName, cancellationToken)
            : null;
        if (stream == null)
        {
            return Error(StatusCodes.Status404NotFound, $"{fileName} was not found.");
        }

        var contentType = fileName switch
        {
            _ when fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) => "application/zip",
            _ when fileName.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase) => "application/gzip",
            _ when fileName.EndsWith("_SHA256SUMS", StringComparison.Ordinal) => "text/plain",
            _ => "application/octet-stream",
        };

        return File(stream, contentType);
    }

    private string Issue(TerraformRelease release)
    {
        return _tokens.Issue(release.Version.Artifact.FeedId, release.Version.Artifact.Name, release.Version.Version);
    }

    private async Task<IActionResult> PublishedAsync(TerraformPublishResult result, string address, string version)
    {
        switch (result.Status)
        {
            case TerraformPublishStatus.Success:
                await AuditAsync(LogLevel.Information, "package_upload_succeeded", address, version);
                return new ContentResult
                {
                    StatusCode = StatusCodes.Status201Created,
                    ContentType = JsonContentType,
                    Content = new JsonObject { ["message"] = $"Published {address} {version}." }.ToJsonString(),
                };

            case TerraformPublishStatus.AlreadyExists:
                await AuditAsync(LogLevel.Warning, "package_upload_already_exists", address, version);
                return Error(StatusCodes.Status409Conflict, result.Message);

            case TerraformPublishStatus.TooLarge:
                await AuditAsync(LogLevel.Warning, "package_upload_too_large", address, version);
                return Error(StatusCodes.Status413PayloadTooLarge, result.Message);

            case TerraformPublishStatus.InvalidRequest:
                await AuditAsync(LogLevel.Warning, "package_upload_invalid_package", address, version);
                return Error(StatusCodes.Status400BadRequest, result.Message);

            default:
                await AuditAsync(LogLevel.Warning, "package_upload_invalid_package", address, version);
                return Error(StatusCodes.Status422UnprocessableEntity, result.Message);
        }
    }

    /// <summary>
    /// Returns null when the caller may publish to the current feed, or the response to send
    /// otherwise. The caller is already known to be allowed to read the feed.
    /// </summary>
    private async Task<IActionResult> CheckCanPublishAsync(string address, string version, CancellationToken cancellationToken)
    {
        var access = await _changes.CheckAsync(User, Request.GetApiKeyOrPassword(), FeedPermissionRequirement.Push, cancellationToken);
        if (access == FeedChangeAccess.Unauthorized)
        {
            if (!Request.Headers.ContainsKey("Authorization"))
            {
                return Challenge(AuthenticationConstants.NugetBasicAuthenticationScheme);
            }

            await AuditAsync(LogLevel.Warning, "package_upload_unauthorized", address, version);
            return Error(StatusCodes.Status403Forbidden, "You do not have permission to publish packages to this feed.");
        }

        if (access == FeedChangeAccess.ReadOnly)
        {
            await AuditAsync(LogLevel.Warning, "package_upload_read_only", address, version);
            return Error(StatusCodes.Status403Forbidden, "This feed is read-only.");
        }

        if (access == FeedChangeAccess.QuotaExceeded)
        {
            await AuditAsync(LogLevel.Warning, "package_upload_quota_exceeded", address, version);
            return Error(StatusCodes.Status413PayloadTooLarge, _changes.QuotaExceededMessage);
        }

        return null;
    }

    private static async Task<string> ReadTextAsync(Stream body, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await body.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > MaxSigningKeyBytes)
            {
                throw new ArtifactFileTooLargeException(MaxSigningKeyBytes);
            }

            buffer.Write(chunk, 0, read);
        }

        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    private static (string PartName, string FileName) GetPartNames(MultipartSection section)
    {
        if (!Microsoft.Net.Http.Headers.ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition))
        {
            return (null, null);
        }

        var fileName = Microsoft.Net.Http.Headers.HeaderUtilities.RemoveQuotes(disposition.FileName).Value;
        return (Microsoft.Net.Http.Headers.HeaderUtilities.RemoveQuotes(disposition.Name).Value, string.IsNullOrEmpty(fileName) ? null : Path.GetFileName(fileName));
    }

    private static ContentResult JsonText(JsonNode json)
    {
        return new ContentResult { StatusCode = StatusCodes.Status200OK, ContentType = JsonContentType, Content = json.ToJsonString() };
    }

    /// <summary>
    /// An error as the registry protocols answer them: <c>{"errors": ["..."]}</c>, which Terraform shows.
    /// </summary>
    private static ContentResult Error(int statusCode, string message)
    {
        return new ContentResult
        {
            StatusCode = statusCode,
            ContentType = JsonContentType,
            Content = new JsonObject { ["errors"] = new JsonArray(message) }.ToJsonString(),
        };
    }

    private async Task AuditAsync(LogLevel level, string eventName, string packageName, string packageVersion)
    {
        await _audit.PackageApiAsync(HttpContext, level, eventName, _feedContext.CurrentFeed.Slug, packageName, packageVersion, Request.GetApiKeyOrPassword());
    }
}
