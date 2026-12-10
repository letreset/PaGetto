using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.Logging;
using PaGetto.Core.Authentication;
using PaGetto.Core.Entities;
using PaGetto.Core.Feeds;
using PaGetto.Core.Generic;
using PaGetto.Core.Maven;
using PaGetto.Web.Audit;
using PaGetto.Web.Authentication;
using PaGetto.Web.Extensions;

namespace PaGetto.Web.Controllers;

/// <summary>
/// The files of generic feeds, at <c>files/</c> under the feed: <c>PUT</c> uploads a file to a path
/// (as <c>curl -T</c> does), <c>GET</c> and <c>HEAD</c> download it with its checksums as headers,
/// <c>DELETE</c> removes it, and a path ending with a slash is the directory listing of a folder, as
/// HTML or, for <c>Accept: application/json</c> or <c>?format=json</c>, as JSON.
/// </summary>
[FeedType(FeedType.Generic)]
[Authorize(AuthenticationSchemes = AuthenticationConstants.NugetBasicAuthenticationScheme, Policy = AuthenticationConstants.NugetUserPolicy)]
public class GenericRepositoryController : Controller
{
    private const long BytesPerMiB = 1024L * 1024;

    private static readonly FileExtensionContentTypeProvider ContentTypes = new();

    private readonly IGenericRepositoryService _repository;
    private readonly IFeedContext _feedContext;
    private readonly FeedChangeAuthorizer _changes;
    private readonly IFeedSettingsResolver _feedSettings;
    private readonly WebAuditLog _audit;

    public GenericRepositoryController(
        IGenericRepositoryService repository,
        IFeedContext feedContext,
        FeedChangeAuthorizer changes,
        IFeedSettingsResolver feedSettings,
        WebAuditLog audit)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _feedContext = feedContext ?? throw new ArgumentNullException(nameof(feedContext));
        _changes = changes ?? throw new ArgumentNullException(nameof(changes));
        _feedSettings = feedSettings ?? throw new ArgumentNullException(nameof(feedSettings));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
    }

    /// <summary>
    /// The content type of a file, by its extension.
    /// </summary>
    public static string GetContentType(string fileName)
    {
        return ContentTypes.TryGetContentType(fileName, out var contentType) ? contentType : "application/octet-stream";
    }

    // GET, HEAD files/{**path}
    public async Task<IActionResult> Get(string path, CancellationToken cancellationToken)
    {
        if (!GenericPath.TryParse(path, IsDirectoryRequest(), out var genericPath))
        {
            return TextError(StatusCodes.Status404NotFound, "Not found.");
        }

        var feed = _feedContext.CurrentFeed;
        if (genericPath.IsDirectory)
        {
            // The links of a listing are relative to the folder, so the root needs its slash too.
            if (!IsDirectoryRequest())
            {
                return LocalRedirect($"{Request.PathBase}{Request.Path}/{Request.QueryString}");
            }

            return await ListAsync(genericPath, cancellationToken);
        }

        var content = await _repository.GetAsync(feed, genericPath, countDownload: !HttpMethods.IsHead(Request.Method), cancellationToken);
        if (content == null)
        {
            // A folder asked for without its trailing slash, as a browser or wget may.
            if (GenericPath.TryParse(genericPath.FilePath, isDirectory: true, out var folder)
                && await _repository.ListAsync(feed, folder, cancellationToken) != null)
            {
                return LocalRedirect($"{Request.PathBase}{Request.Path}/{Request.QueryString}");
            }

            return TextError(StatusCodes.Status404NotFound, $"{genericPath.FilePath} was not found.");
        }

        if (content.File is not { } file)
        {
            return File(content.Stream, content.ContentType);
        }

        Response.Headers["X-Checksum-SHA1"] = file.Sha1;
        Response.Headers["X-Checksum-MD5"] = file.Md5;
        Response.Headers["X-Checksum-SHA256"] = file.Sha256;

        return File(
            content.Stream,
            GetContentType(genericPath.FileName),
            new DateTimeOffset(DateTime.SpecifyKind(file.CreatedAtUtc, DateTimeKind.Utc)),
            new Microsoft.Net.Http.Headers.EntityTagHeaderValue($"\"{file.Sha256}\""));
    }

    // PUT files/{**path}
    public async Task<IActionResult> Put(string path, CancellationToken cancellationToken)
    {
        var feed = _feedContext.CurrentFeed;

        if (!GenericPath.TryParse(path, IsDirectoryRequest(), out var genericPath) || genericPath.IsDirectory)
        {
            await AuditAsync(LogLevel.Warning, "package_upload_invalid_package", null);
            return TextError(
                StatusCodes.Status400BadRequest,
                $"{path} is not a file path this feed can store: its folders and file name can't be empty, . or .., end with a dot or space, or have \\ : * ? \" < > | %, and the whole path is at most 128 characters.");
        }

        var denied = await CheckCanChangeAsync(FeedPermissionRequirement.Push, "package_upload", genericPath, cancellationToken);
        if (denied != null)
        {
            return denied;
        }

        // The server-wide request limit applies before the feed is known; a feed can only lower it.
        var maxBytes = _feedSettings.GetMaxPackageSizeBytes(feed);
        if (Request.ContentLength > maxBytes)
        {
            await AuditAsync(LogLevel.Warning, "package_upload_too_large", genericPath);
            return TooLarge(maxBytes);
        }

        var sizeLimit = HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (sizeLimit is { IsReadOnly: false })
        {
            sizeLimit.MaxRequestBodySize = maxBytes;
        }

        MavenPutResult result;
        try
        {
            result = await _repository.PutAsync(feed, genericPath, Request.Body, maxBytes, cancellationToken);
        }
        catch (BadHttpRequestException e) when (e.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            await AuditAsync(LogLevel.Warning, "package_upload_too_large", genericPath);
            return TooLarge(maxBytes);
        }

        switch (result.Status)
        {
            case MavenPutStatus.Success:
                // Checksums are only checked, so only stored files are audited.
                if (result.StoredFile)
                {
                    await AuditAsync(LogLevel.Information, "package_upload_succeeded", genericPath);
                }

                return StatusCode(StatusCodes.Status201Created);

            case MavenPutStatus.Conflict:
                await AuditAsync(LogLevel.Warning, "package_upload_already_exists", genericPath);
                return TextError(StatusCodes.Status409Conflict, result.Message);

            case MavenPutStatus.TooLarge:
                await AuditAsync(LogLevel.Warning, "package_upload_too_large", genericPath);
                return TextError(StatusCodes.Status413PayloadTooLarge, result.Message);

            default:
                await AuditAsync(LogLevel.Warning, "package_upload_invalid_package", genericPath);
                return TextError(StatusCodes.Status400BadRequest, result.Message);
        }
    }

    // DELETE files/{**path}
    public async Task<IActionResult> Delete(string path, CancellationToken cancellationToken)
    {
        if (!GenericPath.TryParse(path, IsDirectoryRequest(), out var genericPath) || genericPath.IsDirectory || genericPath.Checksum != null)
        {
            return TextError(StatusCodes.Status404NotFound, "Only a file can be deleted.");
        }

        var denied = await CheckCanChangeAsync(FeedPermissionRequirement.Delete, "package_delete", genericPath, cancellationToken);
        if (denied != null)
        {
            return denied;
        }

        if (!await _repository.DeleteAsync(_feedContext.CurrentFeed, genericPath, WebAuditLog.GetActor(HttpContext), cancellationToken))
        {
            await AuditAsync(LogLevel.Warning, "package_delete_not_found", genericPath);
            return TextError(StatusCodes.Status404NotFound, $"{genericPath.FilePath} was not found.");
        }

        await AuditAsync(LogLevel.Information, "package_delete_succeeded", genericPath);

        return NoContent();
    }

    /// <summary>
    /// The JSON listing of a folder, as the API serves it and the web UI describes it.
    /// </summary>
    public static JsonObject ToJson(GenericPath folder, IReadOnlyList<GenericEntry> entries)
    {
        var items = new JsonArray();
        foreach (var entry in entries)
        {
            var item = new JsonObject
            {
                ["name"] = entry.Name,
                ["path"] = entry.IsFolder ? entry.Path + "/" : entry.Path,
                ["type"] = entry.IsFolder ? "folder" : "file",
                ["size"] = entry.Size,
                ["lastModified"] = DateTime.SpecifyKind(entry.LastModifiedUtc, DateTimeKind.Utc),
            };

            if (!entry.IsFolder)
            {
                item["downloads"] = entry.Downloads;
            }

            items.Add(item);
        }

        return new JsonObject
        {
            ["path"] = folder.FilePath.Length == 0 ? string.Empty : folder.FilePath + "/",
            ["entries"] = items,
        };
    }

    private async Task<IActionResult> ListAsync(GenericPath folder, CancellationToken cancellationToken)
    {
        var entries = await _repository.ListAsync(_feedContext.CurrentFeed, folder, cancellationToken);
        if (entries == null)
        {
            return TextError(StatusCodes.Status404NotFound, $"{folder.FilePath}/ was not found.");
        }

        if (WantsJson())
        {
            return Content(ToJson(folder, entries).ToJsonString(), "application/json; charset=utf-8");
        }

        // A plain listing that tools such as wget can follow: links are relative to the folder.
        var title = WebUtility.HtmlEncode($"Index of /{(folder.FilePath.Length == 0 ? string.Empty : folder.FilePath + "/")}");
        var html = new StringBuilder($"<!DOCTYPE html>\n<html>\n<head><title>{title}</title></head>\n<body>\n<h1>{title}</h1>\n<pre>\n");
        if (folder.FilePath.Length > 0)
        {
            html.Append("<a href=\"../\">../</a>\n");
        }

        foreach (var entry in entries)
        {
            var name = entry.IsFolder ? entry.Name + "/" : entry.Name;
            var link = WebUtility.HtmlEncode(Uri.EscapeDataString(entry.Name) + (entry.IsFolder ? "/" : string.Empty));
            var modified = DateTime.SpecifyKind(entry.LastModifiedUtc, DateTimeKind.Utc).ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);
            var size = entry.IsFolder ? "-" : entry.Size.ToString(System.Globalization.CultureInfo.InvariantCulture);
            html.Append($"<a href=\"{link}\">{WebUtility.HtmlEncode(name)}</a>{new string(' ', Math.Max(1, 50 - name.Length))}{modified}  {size,12}\n");
        }

        html.Append("</pre>\n</body>\n</html>\n");

        return Content(html.ToString(), "text/html; charset=utf-8");
    }

    private bool WantsJson()
    {
        if (string.Equals(Request.Query["format"], "json", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var accept = Request.GetTypedHeaders().Accept;
        var json = accept.Where(a => a.MediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase)).Select(a => a.Quality ?? 1).DefaultIfEmpty(-1).Max();
        var html = accept.Where(a => a.MediaType.Equals("text/html", StringComparison.OrdinalIgnoreCase)).Select(a => a.Quality ?? 1).DefaultIfEmpty(-1).Max();

        return json > html;
    }

    /// <summary>
    /// Whether the request names a folder: its path ends with a slash, which the route value doesn't keep.
    /// </summary>
    private bool IsDirectoryRequest()
    {
        return Request.Path.Value?.EndsWith('/') == true;
    }

    /// <summary>
    /// Returns null when the caller may change the current feed, or the response to send otherwise.
    /// The caller is already known to be allowed to read the feed.
    /// </summary>
    private async Task<IActionResult> CheckCanChangeAsync(string permission, string action, GenericPath path, CancellationToken cancellationToken)
    {
        var access = await _changes.CheckAsync(User, Request.GetApiKeyOrPassword(), permission, cancellationToken);
        if (access == FeedChangeAccess.Unauthorized)
        {
            // curl only sends its credentials when it is told to, so a challenge tells it what is missing.
            if (!Request.Headers.ContainsKey("Authorization"))
            {
                return Challenge(AuthenticationConstants.NugetBasicAuthenticationScheme);
            }

            await AuditAsync(LogLevel.Warning, $"{action}_unauthorized", path);
            return TextError(
                StatusCodes.Status403Forbidden,
                permission == FeedPermissionRequirement.Push
                    ? "You do not have permission to upload files to this feed."
                    : "You do not have permission to delete files from this feed.");
        }

        if (access == FeedChangeAccess.ReadOnly)
        {
            await AuditAsync(LogLevel.Warning, $"{action}_read_only", path);
            return TextError(StatusCodes.Status403Forbidden, "This feed is read-only.");
        }

        if (access == FeedChangeAccess.QuotaExceeded)
        {
            await AuditAsync(LogLevel.Warning, $"{action}_quota_exceeded", path);
            return TextError(StatusCodes.Status413PayloadTooLarge, _changes.QuotaExceededMessage);
        }

        return null;
    }

    private static ContentResult TooLarge(long maxBytes)
    {
        return TextError(StatusCodes.Status413PayloadTooLarge, $"The file is larger than the feed's limit of {maxBytes / BytesPerMiB} MiB.");
    }

    private static ContentResult TextError(int statusCode, string message)
    {
        return new ContentResult
        {
            StatusCode = statusCode,
            ContentType = "text/plain; charset=utf-8",
            Content = message + "\n",
        };
    }

    private async Task AuditAsync(LogLevel level, string eventName, GenericPath path)
    {
        await _audit.PackageApiAsync(
            HttpContext,
            level,
            eventName,
            _feedContext.CurrentFeed.Slug,
            path?.FilePath,
            path == null ? null : GenericPath.Version,
            Request.GetApiKeyOrPassword());
    }
}
