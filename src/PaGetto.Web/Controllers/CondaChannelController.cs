using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;
using PaGetto.Core.Authentication;
using PaGetto.Core.Conda;
using PaGetto.Core.Entities;
using PaGetto.Core.Feeds;
using PaGetto.Web.Audit;
using PaGetto.Web.Authentication;
using PaGetto.Web.Extensions;

namespace PaGetto.Web.Controllers;

/// <summary>
/// The conda channel of conda feeds, at <c>conda/</c> under the feed: the index of each subdir
/// (<c>repodata.json</c>, and its <c>.zst</c> and <c>.bz2</c> forms) and the package files, which
/// conda, mamba and pixi read, and an upload of package files, which conda has no protocol for.
/// The upload takes a <c>PUT</c> of the package to its path, as Artifactory does, which is what
/// <c>rattler-build upload artifactory</c> and <c>pixi upload</c> send.
/// See: https://docs.conda.io/projects/conda-build/en/stable/concepts/generating-index.html
/// </summary>
[FeedType(FeedType.Conda)]
[Authorize(AuthenticationSchemes = AuthenticationConstants.NugetBasicAuthenticationScheme, Policy = AuthenticationConstants.NugetUserPolicy)]
public class CondaChannelController : Controller
{
    private const long BytesPerMiB = 1024L * 1024;

    private const string TextContentType = "text/plain; charset=utf-8";
    private const string PackageContentType = "application/octet-stream";

    private readonly ICondaChannelService _channel;
    private readonly IFeedContext _feedContext;
    private readonly FeedChangeAuthorizer _changes;
    private readonly IFeedSettingsResolver _feedSettings;
    private readonly WebAuditLog _audit;

    public CondaChannelController(
        ICondaChannelService channel,
        IFeedContext feedContext,
        FeedChangeAuthorizer changes,
        IFeedSettingsResolver feedSettings,
        WebAuditLog audit)
    {
        _channel = channel ?? throw new ArgumentNullException(nameof(channel));
        _feedContext = feedContext ?? throw new ArgumentNullException(nameof(feedContext));
        _changes = changes ?? throw new ArgumentNullException(nameof(changes));
        _feedSettings = feedSettings ?? throw new ArgumentNullException(nameof(feedSettings));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
    }

    // GET/HEAD conda/{subdir}/{file}: the subdir's index or a package file. Other files clients
    // try first (current_repodata.json, the sharded index, JLAP patches) are 404, after which they
    // read repodata.json.
    public async Task<IActionResult> ChannelFile(string subdir, string file, CancellationToken cancellationToken)
    {
        var feed = _feedContext.CurrentFeed;

        CondaIndexFormat? format = file switch
        {
            "repodata.json" => CondaIndexFormat.Json,
            "repodata.json.zst" => CondaIndexFormat.Zstd,
            "repodata.json.bz2" => CondaIndexFormat.Bzip2,
            _ => null,
        };

        if (format is { } indexFormat)
        {
            // mamba and pixi ask with HEAD whether the compressed index exists. Building the index of a
            // mirror such as conda-forge takes a while the first time, longer than they wait, so HEAD
            // is answered without it.
            if (HttpMethods.IsHead(Request.Method) && CondaNames.KnownSubdirs.Contains(subdir))
            {
                Response.ContentType = ContentType(indexFormat);
                return Ok();
            }

            var index = await _channel.GetIndexAsync(feed, subdir, indexFormat, cancellationToken);
            if (index == null)
            {
                return NotFound();
            }

            var contentType = ContentType(indexFormat);

            // Clients revalidate the index with its ETag before every solve.
            var entityTag = new EntityTagHeaderValue($"\"{index.ETag}\"");
            if (index.Content != null)
            {
                return File(index.Content, contentType, lastModified: null, entityTag);
            }

            FileStream stream;
            try
            {
                stream = OpenIndex(index.Path);
            }
            catch (FileNotFoundException)
            {
                // A newer index replaced this one meanwhile.
                index = await _channel.GetIndexAsync(feed, subdir, indexFormat, cancellationToken);
                entityTag = new EntityTagHeaderValue($"\"{index.ETag}\"");
                stream = OpenIndex(index.Path);
            }

            return File(stream, contentType, lastModified: null, entityTag, enableRangeProcessing: true);
        }

        var countDownload = HttpMethods.IsGet(Request.Method);
        var download = await _channel.DownloadOrNullAsync(feed, subdir, file, countDownload, cancellationToken);
        if (download == null)
        {
            return NotFound();
        }

        return File(download.Stream, PackageContentType, lastModified: null, new EntityTagHeaderValue($"\"{download.File.Sha256}\""), enableRangeProcessing: true);
    }

    // PUT conda/{subdir}/{file}: uploads a package file, e.g. with curl -T. The action has no
    // parameters: clients that send the body with a form content type (Python's urllib, curl
    // --data-binary) would otherwise make model binding read the package as a form.
    public async Task<IActionResult> Upload()
    {
        var cancellationToken = HttpContext.RequestAborted;
        var subdir = RouteData.Values["subdir"] as string;
        var file = RouteData.Values["file"] as string;
        var feed = _feedContext.CurrentFeed;
        var parsed = CondaFileName.TryParse(file, out var fileName);
        var name = parsed ? fileName.Name : file;
        var version = parsed ? fileName.Version.Text : null;

        var denied = await CheckCanPublishAsync(name, version, cancellationToken);
        if (denied != null)
        {
            return denied;
        }

        // The server-wide request limit applies before the feed is known; a feed can only lower it.
        var maxBytes = _feedSettings.GetMaxPackageSizeBytes(feed);
        if (Request.ContentLength > maxBytes)
        {
            await AuditAsync(LogLevel.Warning, "package_upload_too_large", name, version);
            return TooLarge(maxBytes);
        }

        var sizeLimit = HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (sizeLimit is { IsReadOnly: false })
        {
            sizeLimit.MaxRequestBodySize = maxBytes;
        }

        CondaUploadResult result;
        try
        {
            result = await _channel.UploadAsync(feed, subdir, file, Request.Body, maxBytes, cancellationToken);
        }
        catch (BadHttpRequestException e) when (e.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            await AuditAsync(LogLevel.Warning, "package_upload_too_large", name, version);
            return TooLarge(maxBytes);
        }

        var packageName = result.Name ?? name;
        var packageVersion = result.Version ?? version;
        switch (result.Status)
        {
            case CondaUploadStatus.Success:
                await AuditAsync(LogLevel.Information, "package_upload_succeeded", packageName, packageVersion);
                return StatusCode(StatusCodes.Status201Created);

            case CondaUploadStatus.AlreadyExists:
                await AuditAsync(LogLevel.Warning, "package_upload_already_exists", packageName, packageVersion);
                return Text(StatusCodes.Status409Conflict, result.Message);

            case CondaUploadStatus.TooLarge:
                await AuditAsync(LogLevel.Warning, "package_upload_too_large", packageName, packageVersion);
                return Text(StatusCodes.Status413PayloadTooLarge, result.Message);

            default:
                await AuditAsync(LogLevel.Warning, "package_upload_invalid_package", packageName, packageVersion);
                return Text(StatusCodes.Status400BadRequest, result.Message);
        }
    }

    /// <summary>
    /// Returns null when the caller may publish to the current feed, or the response to send
    /// otherwise. The caller is already known to be allowed to read the feed.
    /// </summary>
    private async Task<IActionResult> CheckCanPublishAsync(string name, string version, CancellationToken cancellationToken)
    {
        var access = await _changes.CheckAsync(User, Request.GetApiKeyOrPassword(), FeedPermissionRequirement.Push, cancellationToken);
        if (access == FeedChangeAccess.Unauthorized)
        {
            if (!Request.Headers.ContainsKey("Authorization"))
            {
                return Challenge(AuthenticationConstants.NugetBasicAuthenticationScheme);
            }

            await AuditAsync(LogLevel.Warning, "package_upload_unauthorized", name, version);
            return Text(StatusCodes.Status403Forbidden, "You do not have permission to upload packages to this feed.");
        }

        if (access == FeedChangeAccess.ReadOnly)
        {
            await AuditAsync(LogLevel.Warning, "package_upload_read_only", name, version);
            return Text(StatusCodes.Status403Forbidden, "This feed is read-only.");
        }

        if (access == FeedChangeAccess.QuotaExceeded)
        {
            await AuditAsync(LogLevel.Warning, "package_upload_quota_exceeded", name, version);
            return Text(StatusCodes.Status413PayloadTooLarge, _changes.QuotaExceededMessage);
        }

        return null;
    }

    private static string ContentType(CondaIndexFormat format)
    {
        return format switch
        {
            CondaIndexFormat.Json => "application/json",
            CondaIndexFormat.Zstd => "application/zstd",
            _ => "application/x-bzip2",
        };
    }

    private static FileStream OpenIndex(string path)
    {
        return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1024 * 1024, useAsync: true);
    }

    private static ContentResult TooLarge(long maxBytes)
    {
        return Text(StatusCodes.Status413PayloadTooLarge, $"The package is larger than the feed's limit of {maxBytes / BytesPerMiB} MiB.");
    }

    private static ContentResult Text(int statusCode, string message)
    {
        return new ContentResult
        {
            StatusCode = statusCode,
            ContentType = TextContentType,
            Content = message,
        };
    }

    private async Task AuditAsync(LogLevel level, string eventName, string packageName, string packageVersion)
    {
        await _audit.PackageApiAsync(HttpContext, level, eventName, _feedContext.CurrentFeed.Slug, packageName, packageVersion, Request.GetApiKeyOrPassword());
    }
}
