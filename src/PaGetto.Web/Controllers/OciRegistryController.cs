using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Logging;
using PaGetto.Core.Authentication;
using PaGetto.Core.Entities;
using PaGetto.Core.Feeds;
using PaGetto.Core.Oci;
using PaGetto.Web.Audit;
using PaGetto.Web.Authentication;
using PaGetto.Web.Extensions;
using PaGetto.Web.Middleware;

namespace PaGetto.Web.Controllers;

/// <summary>
/// The OCI distribution API of OCI feeds, at <c>/v2/{feedSlug}/{name}/</c> on the host: the feed's
/// slug is the first part of every repository name, so <c>docker pull host/internal/team/app:1.0</c>
/// pulls the repository <c>team/app</c> of the feed <c>internal</c>. Errors are the JSON errors
/// of the specification, whose message the clients show.
/// See: https://github.com/opencontainers/distribution-spec/blob/main/spec.md
/// </summary>
[FeedType(FeedType.Oci)]
[Authorize(AuthenticationSchemes = AuthenticationConstants.NugetBasicAuthenticationScheme, Policy = AuthenticationConstants.NugetUserPolicy)]
public partial class OciRegistryController : Controller
{
    /// <summary>
    /// The header every answer of the API has, which clients check.
    /// </summary>
    public const string ApiVersionHeader = "Docker-Distribution-API-Version";
    public const string ApiVersion = "registry/2.0";

    private const string DigestHeader = "Docker-Content-Digest";
    private const string UploadUuidHeader = "Docker-Upload-UUID";
    private const string BlobContentType = "application/octet-stream";
    private const int MaxTagsPerPage = 1000;

    private readonly IOciRegistryService _registry;
    private readonly IFeedContext _feedContext;
    private readonly FeedChangeAuthorizer _changes;
    private readonly IFeedSettingsResolver _feedSettings;
    private readonly OciTokenService _tokens;
    private readonly WebAuditLog _audit;

    public OciRegistryController(
        IOciRegistryService registry,
        IFeedContext feedContext,
        FeedChangeAuthorizer changes,
        IFeedSettingsResolver feedSettings,
        OciTokenService tokens,
        WebAuditLog audit)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _feedContext = feedContext ?? throw new ArgumentNullException(nameof(feedContext));
        _changes = changes ?? throw new ArgumentNullException(nameof(changes));
        _feedSettings = feedSettings ?? throw new ArgumentNullException(nameof(feedSettings));
        _tokens = tokens ?? throw new ArgumentNullException(nameof(tokens));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
    }

    [NonAction]
    public override void OnActionExecuting(ActionExecutingContext context)
    {
        Response.Headers[ApiVersionHeader] = ApiVersion;
    }

    // GET and HEAD v2/{slug}/{name}/manifests/{reference}, /blobs/{digest}, /blobs/uploads/{id},
    // /tags/list and /referrers/{digest}
    public async Task<IActionResult> Get(string path, CancellationToken cancellationToken)
    {
        if (!TryParse(path, out var route))
        {
            return NameUnknown();
        }

        var feed = _feedContext.CurrentFeed;
        switch (route.Kind)
        {
            case RouteKind.Manifest:
                return await GetManifestAsync(feed, route, cancellationToken);

            case RouteKind.Blob:
                return await GetBlobAsync(feed, route, cancellationToken);

            case RouteKind.Upload:
                var length = await _registry.GetUploadLengthOrNullAsync(feed, route.Reference, cancellationToken);
                if (length == null)
                {
                    return Error(StatusCodes.Status404NotFound, "BLOB_UPLOAD_UNKNOWN", "The upload was not found.");
                }

                SetUploadHeaders(route, length.Value);
                return StatusCode(StatusCodes.Status204NoContent);

            case RouteKind.Tags:
                return await ListTagsAsync(feed, route, cancellationToken);

            case RouteKind.Referrers:
                return await ListReferrersAsync(feed, route, cancellationToken);

            default:
                return NameUnknown();
        }
    }

    // PUT v2/{slug}/{name}/manifests/{reference} and /blobs/uploads/{id}?digest=
    public async Task<IActionResult> Put(string path, string digest, CancellationToken cancellationToken)
    {
        if (!TryParse(path, out var route) || route.Kind is not (RouteKind.Manifest or RouteKind.Upload))
        {
            return NameUnknown();
        }

        var denied = await CheckCanChangeAsync(route, FeedPermissionRequirement.Push, cancellationToken);
        if (denied != null)
        {
            return denied;
        }

        if (route.Kind == RouteKind.Manifest)
        {
            return await PushManifestAsync(route, cancellationToken);
        }

        if (!OciDigest.IsValid(digest))
        {
            return Error(StatusCodes.Status400BadRequest, "DIGEST_INVALID", "The digest is missing or invalid; only sha256 digests are supported.");
        }

        AllowBlobRequestBody();
        var result = await _registry.CompleteUploadAsync(_feedContext.CurrentFeed, route.Reference, digest, Request.Body, cancellationToken);
        return result.Status == OciUploadStatus.Success
            ? BlobCreated(route, digest)
            : UploadFailed(route, result);
    }

    // POST v2/{slug}/{name}/blobs/uploads/, with ?digest= for a blob in one request, or ?mount=&from=
    public async Task<IActionResult> Post(string path, string digest, string mount, CancellationToken cancellationToken)
    {
        if (!TryParse(path, out var route) || route.Kind != RouteKind.StartUpload)
        {
            return NameUnknown();
        }

        var denied = await CheckCanChangeAsync(route, FeedPermissionRequirement.Push, cancellationToken);
        if (denied != null)
        {
            return denied;
        }

        var feed = _feedContext.CurrentFeed;

        // Blobs are shared by the repositories of a feed: a blob of another repository of the
        // feed is there already. Else the client uploads it, as the specification asks.
        if (OciDigest.IsValid(mount) && await _registry.CanMountBlobAsync(feed, mount, cancellationToken))
        {
            return BlobCreated(route, mount);
        }

        if (digest != null)
        {
            if (!OciDigest.IsValid(digest))
            {
                return Error(StatusCodes.Status400BadRequest, "DIGEST_INVALID", "The digest is invalid; only sha256 digests are supported.");
            }

            AllowBlobRequestBody();
            var result = await _registry.PutBlobAsync(feed, digest, Request.Body, cancellationToken);
            return result.Status == OciUploadStatus.Success
                ? BlobCreated(route, digest)
                : UploadFailed(route, result);
        }

        var id = await _registry.StartUploadAsync(feed, cancellationToken);
        var upload = route with { Kind = RouteKind.Upload, Reference = id };
        SetUploadHeaders(upload, 0);
        return StatusCode(StatusCodes.Status202Accepted);
    }

    // PATCH v2/{slug}/{name}/blobs/uploads/{id}
    public async Task<IActionResult> Patch(string path, CancellationToken cancellationToken)
    {
        if (!TryParse(path, out var route) || route.Kind != RouteKind.Upload)
        {
            return NameUnknown();
        }

        var denied = await CheckCanChangeAsync(route, FeedPermissionRequirement.Push, cancellationToken);
        if (denied != null)
        {
            return denied;
        }

        long? start = null;
        var contentRange = Request.Headers.ContentRange.ToString();
        if (!string.IsNullOrEmpty(contentRange))
        {
            var match = ContentRangeRegex().Match(contentRange);
            if (!match.Success)
            {
                return Error(StatusCodes.Status416RangeNotSatisfiable, "BLOB_UPLOAD_INVALID", "The Content-Range is invalid.");
            }

            start = long.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        }

        AllowBlobRequestBody();
        var result = await _registry.AppendUploadAsync(_feedContext.CurrentFeed, route.Reference, Request.Body, start, cancellationToken);
        if (result.Status != OciUploadStatus.Success)
        {
            return UploadFailed(route, result);
        }

        SetUploadHeaders(route, result.Length);
        return StatusCode(StatusCodes.Status202Accepted);
    }

    // DELETE v2/{slug}/{name}/manifests/{reference} and /blobs/uploads/{id}
    public async Task<IActionResult> Delete(string path, CancellationToken cancellationToken)
    {
        if (!TryParse(path, out var route))
        {
            return NameUnknown();
        }

        if (route.Kind == RouteKind.Blob)
        {
            // Blobs go when no manifest needs them any more (see OciGarbageCollector).
            return Error(StatusCodes.Status405MethodNotAllowed, "UNSUPPORTED", "Blobs are removed by the garbage collection once no manifest references them.");
        }

        if (route.Kind == RouteKind.Upload)
        {
            var push = await CheckCanChangeAsync(route, FeedPermissionRequirement.Push, cancellationToken);
            if (push != null)
            {
                return push;
            }

            return await _registry.CancelUploadAsync(_feedContext.CurrentFeed, route.Reference, cancellationToken)
                ? StatusCode(StatusCodes.Status204NoContent)
                : Error(StatusCodes.Status404NotFound, "BLOB_UPLOAD_UNKNOWN", "The upload was not found.");
        }

        if (route.Kind != RouteKind.Manifest)
        {
            return NameUnknown();
        }

        var denied = await CheckCanChangeAsync(route, FeedPermissionRequirement.Delete, cancellationToken);
        if (denied != null)
        {
            return denied;
        }

        var feed = _feedContext.CurrentFeed;
        bool deleted;
        if (OciDigest.IsValid(route.Reference))
        {
            deleted = await _registry.DeleteManifestAsync(feed, route.Name, route.Reference, WebAuditLog.GetApiActor(HttpContext, GetApiKey()), cancellationToken);
            await AuditAsync(deleted ? LogLevel.Information : LogLevel.Warning, deleted ? "package_delete_succeeded" : "package_delete_not_found", route.Name, route.Reference);
        }
        else
        {
            deleted = await _registry.DeleteTagAsync(feed, route.Name, route.Reference, cancellationToken);
            if (deleted)
            {
                await AuditAsync(LogLevel.Information, "package_untag_succeeded", route.Name, route.Reference);
            }
        }

        return deleted
            ? StatusCode(StatusCodes.Status202Accepted)
            : Error(StatusCodes.Status404NotFound, "MANIFEST_UNKNOWN", $"The manifest {route.Reference} was not found in {route.FullName}.");
    }

    private async Task<IActionResult> GetManifestAsync(Feed feed, OciRoute route, CancellationToken cancellationToken)
    {
        var manifest = await _registry.GetManifestOrNullAsync(feed, route.Name, route.Reference, cancellationToken);
        if (manifest == null)
        {
            return Error(StatusCodes.Status404NotFound, "MANIFEST_UNKNOWN", $"The manifest {route.Reference} was not found in {route.FullName}.");
        }

        Response.Headers[DigestHeader] = manifest.Digest;
        Response.Headers.ETag = $"\"{manifest.Digest}\"";
        if (HttpMethods.IsHead(Request.Method))
        {
            Response.ContentType = manifest.MediaType;
            Response.ContentLength = manifest.Content.Length;
            return new EmptyResult();
        }

        await _registry.AddDownloadAsync(feed, route.Name, manifest.Digest, cancellationToken);
        return File(manifest.Content, manifest.MediaType);
    }

    private async Task<IActionResult> GetBlobAsync(Feed feed, OciRoute route, CancellationToken cancellationToken)
    {
        if (!OciDigest.IsValid(route.Reference))
        {
            return Error(StatusCodes.Status400BadRequest, "DIGEST_INVALID", "The digest is invalid; only sha256 digests are supported.");
        }

        var blob = await _registry.OpenBlobOrNullAsync(feed, route.Name, route.Reference, cancellationToken);
        if (blob == null)
        {
            return Error(StatusCodes.Status404NotFound, "BLOB_UNKNOWN", $"The blob {route.Reference} was not found in {route.FullName}.");
        }

        Response.Headers[DigestHeader] = route.Reference;
        Response.Headers.ETag = $"\"{route.Reference}\"";
        if (HttpMethods.IsHead(Request.Method))
        {
            Response.ContentType = BlobContentType;
            Response.ContentLength = blob.Length;
            await blob.DisposeAsync();
            return new EmptyResult();
        }

        return File(blob, BlobContentType, enableRangeProcessing: blob.CanSeek);
    }

    private async Task<IActionResult> PushManifestAsync(OciRoute route, CancellationToken cancellationToken)
    {
        if (!OciDigest.IsValid(route.Reference) && !OciNames.IsValidTag(route.Reference))
        {
            return Error(StatusCodes.Status400BadRequest, "TAG_INVALID", $"{route.Reference} is not a valid tag.");
        }

        if (Request.ContentLength > OciRegistryService.MaxManifestBytes)
        {
            return ManifestTooLarge();
        }

        byte[] content;
        using (var buffer = new MemoryStream())
        {
            var chunk = new byte[81920];
            int read;
            while ((read = await Request.Body.ReadAsync(chunk, cancellationToken)) > 0)
            {
                if (buffer.Length + read > OciRegistryService.MaxManifestBytes)
                {
                    return ManifestTooLarge();
                }

                buffer.Write(chunk, 0, read);
            }

            content = buffer.ToArray();
        }

        var result = await _registry.PushManifestAsync(_feedContext.CurrentFeed, route.Name, route.Reference, content, Request.ContentType, cancellationToken);
        switch (result.Status)
        {
            case OciManifestPushStatus.Success:
                await AuditAsync(LogLevel.Information, "package_upload_succeeded", route.Name, result.Digest);
                Response.Headers[DigestHeader] = result.Digest;
                Response.Headers.Location = GetUrl(route, "manifests/" + result.Digest);
                if (result.SubjectDigest != null)
                {
                    Response.Headers["OCI-Subject"] = result.SubjectDigest;
                }

                return StatusCode(StatusCodes.Status201Created);

            case OciManifestPushStatus.TooLarge:
                return ManifestTooLarge();

            case OciManifestPushStatus.DigestMismatch:
                await AuditAsync(LogLevel.Warning, "package_upload_invalid_package", route.Name, route.Reference);
                return Error(StatusCodes.Status400BadRequest, "DIGEST_INVALID", result.Message);

            case OciManifestPushStatus.BlobUnknown:
                await AuditAsync(LogLevel.Warning, "package_upload_invalid_package", route.Name, route.Reference);
                return Error(StatusCodes.Status400BadRequest, "MANIFEST_BLOB_UNKNOWN", result.Message, result.Digest);

            default:
                await AuditAsync(LogLevel.Warning, "package_upload_invalid_package", route.Name, route.Reference);
                return Error(StatusCodes.Status400BadRequest, "MANIFEST_INVALID", result.Message);
        }
    }

    private async Task<IActionResult> ListTagsAsync(Feed feed, OciRoute route, CancellationToken cancellationToken)
    {
        var tags = await _registry.ListTagsOrNullAsync(feed, route.Name, cancellationToken);
        if (tags == null)
        {
            return NameUnknown();
        }

        var last = Request.Query["last"].ToString();
        var page = tags.Where(t => string.IsNullOrEmpty(last) || string.CompareOrdinal(t, last) > 0);

        if (int.TryParse(Request.Query["n"], NumberStyles.None, CultureInfo.InvariantCulture, out var n))
        {
            var taken = page.Take(Math.Min(n, MaxTagsPerPage) + 1).ToList();
            if (taken.Count > n && n > 0)
            {
                taken.RemoveAt(n);
                Response.Headers.Link = $"<{GetUrl(route, "tags/list")}?n={n}&last={Uri.EscapeDataString(taken[^1])}>; rel=\"next\"";
            }

            page = taken.Take(n);
        }

        var json = new JsonObject
        {
            ["name"] = route.FullName,
            ["tags"] = new JsonArray(page.Select(t => (JsonNode)t).ToArray()),
        };

        return Content(json.ToJsonString(), "application/json");
    }

    private async Task<IActionResult> ListReferrersAsync(Feed feed, OciRoute route, CancellationToken cancellationToken)
    {
        if (!OciDigest.IsValid(route.Reference))
        {
            return Error(StatusCodes.Status400BadRequest, "DIGEST_INVALID", "The digest is invalid; only sha256 digests are supported.");
        }

        var artifactType = Request.Query["artifactType"].ToString();
        var referrers = await _registry.ListReferrersAsync(feed, route.Name, route.Reference, artifactType, cancellationToken);

        var manifests = new JsonArray();
        foreach (var referrer in referrers)
        {
            var descriptor = new JsonObject
            {
                ["mediaType"] = referrer.MediaType,
                ["digest"] = referrer.Digest,
                ["size"] = referrer.Size,
            };

            if (referrer.ArtifactType != null)
            {
                descriptor["artifactType"] = referrer.ArtifactType;
            }

            if (referrer.Annotations.Count > 0)
            {
                descriptor["annotations"] = new JsonObject(referrer.Annotations.Select(a => new System.Collections.Generic.KeyValuePair<string, JsonNode>(a.Key, a.Value)));
            }

            manifests.Add(descriptor);
        }

        if (!string.IsNullOrEmpty(artifactType))
        {
            Response.Headers["OCI-Filters-Applied"] = "artifactType";
        }

        var index = new JsonObject
        {
            ["schemaVersion"] = 2,
            ["mediaType"] = OciManifest.OciIndexMediaType,
            ["manifests"] = manifests,
        };

        return Content(index.ToJsonString(), OciManifest.OciIndexMediaType);
    }

    /// <summary>
    /// Returns null when the caller may change the current feed, or the response to send otherwise.
    /// </summary>
    private async Task<IActionResult> CheckCanChangeAsync(OciRoute route, string permission, CancellationToken cancellationToken)
    {
        var access = await _changes.CheckAsync(User, GetApiKey(), permission, cancellationToken);
        var change = permission == FeedPermissionRequirement.Push ? "upload" : "delete";
        switch (access)
        {
            case FeedChangeAccess.Unauthorized:
                await AuditAsync(LogLevel.Warning, $"package_{change}_unauthorized", route.Name, route.Reference);
                return Error(StatusCodes.Status403Forbidden, "DENIED", permission == FeedPermissionRequirement.Push
                    ? "You do not have permission to push to this feed."
                    : "You do not have permission to delete from this feed.");

            case FeedChangeAccess.ReadOnly:
                await AuditAsync(LogLevel.Warning, $"package_{change}_read_only", route.Name, route.Reference);
                return Error(StatusCodes.Status403Forbidden, "DENIED", "This feed is read-only.");

            case FeedChangeAccess.QuotaExceeded:
                await AuditAsync(LogLevel.Warning, "package_upload_quota_exceeded", route.Name, route.Reference);
                return Error(StatusCodes.Status413PayloadTooLarge, "DENIED", _changes.QuotaExceededMessage);

            default:
                return null;
        }
    }

    /// <summary>
    /// The API key of the <c>Legacy</c> mode: the one the caller's token was issued for, or the
    /// one the request sends.
    /// </summary>
    private string GetApiKey()
    {
        return _tokens.ReadFromRequestOrNull(Request)?.ApiKey ?? Request.GetApiKeyOrPassword();
    }

    /// <summary>
    /// Lets the request body of a blob or chunk be as large as the feed allows.
    /// </summary>
    private void AllowBlobRequestBody()
    {
        var sizeLimit = HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (sizeLimit is { IsReadOnly: false })
        {
            sizeLimit.MaxRequestBodySize = _feedSettings.GetMaxPackageSizeBytes(_feedContext.CurrentFeed);
        }
    }

    private StatusCodeResult BlobCreated(OciRoute route, string digest)
    {
        Response.Headers[DigestHeader] = digest;
        Response.Headers.Location = GetUrl(route, "blobs/" + digest);
        return StatusCode(StatusCodes.Status201Created);
    }

    private ContentResult UploadFailed(OciRoute route, OciUploadResult result)
    {
        switch (result.Status)
        {
            case OciUploadStatus.UploadUnknown:
                return Error(StatusCodes.Status404NotFound, "BLOB_UPLOAD_UNKNOWN", "The upload was not found.");

            case OciUploadStatus.RangeInvalid:
                SetUploadHeaders(route, result.Length);
                return Error(StatusCodes.Status416RangeNotSatisfiable, "BLOB_UPLOAD_INVALID", $"The chunk does not start at the end of the upload, at {result.Length}.");

            case OciUploadStatus.DigestInvalid:
                return Error(StatusCodes.Status400BadRequest, "DIGEST_INVALID", "The content does not match the digest.");

            default:
                var maxBytes = _feedSettings.GetMaxPackageSizeBytes(_feedContext.CurrentFeed);
                return Error(StatusCodes.Status413PayloadTooLarge, "SIZE_INVALID", $"The blob is larger than the feed's limit of {maxBytes / (1024 * 1024)} MiB.");
        }
    }

    private void SetUploadHeaders(OciRoute route, long length)
    {
        Response.Headers.Location = GetUrl(route, "blobs/uploads/" + route.Reference);
        Response.Headers.Range = length > 0 ? FormattableString.Invariant($"0-{length - 1}") : "0-0";
        Response.Headers[UploadUuidHeader] = route.Reference;
    }

    private string GetUrl(OciRoute route, string rest)
    {
        return $"{Request.PathBase}/v2/{route.FullName}/{rest}";
    }

    private static ContentResult ManifestTooLarge()
    {
        return Error(StatusCodes.Status413PayloadTooLarge, "MANIFEST_INVALID", $"The manifest is larger than {OciRegistryService.MaxManifestBytes / (1024 * 1024)} MiB.");
    }

    private static ContentResult NameUnknown()
    {
        return Error(StatusCodes.Status404NotFound, "NAME_UNKNOWN", "The repository was not found.");
    }

    /// <summary>
    /// An error of the distribution specification.
    /// </summary>
    private static ContentResult Error(int statusCode, string code, string message, string detail = null)
    {
        var error = new JsonObject { ["code"] = code, ["message"] = message };
        if (detail != null)
        {
            error["detail"] = detail;
        }

        return new ContentResult
        {
            StatusCode = statusCode,
            ContentType = "application/json",
            Content = new JsonObject { ["errors"] = new JsonArray(error) }.ToJsonString(),
        };
    }

    private async Task AuditAsync(LogLevel level, string eventName, string name, string reference)
    {
        await _audit.PackageApiAsync(HttpContext, level, eventName, _feedContext.CurrentFeed.Slug, name, reference, GetApiKey());
    }

    /// <summary>
    /// Reads the path after <c>/v2/</c>. The first segment must be the slug of the feed the request
    /// was resolved to; the API is not served below <c>/feeds/{slug}/</c>.
    /// </summary>
    private bool TryParse(string path, out OciRoute route)
    {
        route = default;

        var slug = FeedResolutionMiddleware.GetOciFeedSlug(HttpContext);
        var segments = (path ?? string.Empty).TrimEnd('/').Split('/');
        if (slug == null || segments.Length < 3 || segments[0] != slug)
        {
            return false;
        }

        RouteKind kind;
        string reference = null;
        int nameEnd;

        if (segments[^2] == "tags" && segments[^1] == "list")
        {
            (kind, nameEnd) = (RouteKind.Tags, segments.Length - 2);
        }
        else if (segments[^2] == "blobs" && segments[^1] == "uploads" && HttpMethods.IsPost(Request.Method))
        {
            (kind, nameEnd) = (RouteKind.StartUpload, segments.Length - 2);
        }
        else if (segments.Length >= 4 && segments[^3] == "blobs" && segments[^2] == "uploads")
        {
            (kind, reference, nameEnd) = (RouteKind.Upload, segments[^1], segments.Length - 3);
        }
        else
        {
            kind = segments[^2] switch
            {
                "manifests" => RouteKind.Manifest,
                "blobs" => RouteKind.Blob,
                "referrers" => RouteKind.Referrers,
                _ => RouteKind.None,
            };

            (reference, nameEnd) = (segments[^1], segments.Length - 2);
        }

        var name = string.Join('/', segments[1..nameEnd]);
        if (kind == RouteKind.None || !OciNames.IsValidRepository(name))
        {
            return false;
        }

        route = new OciRoute(kind, slug, name, reference);
        return true;
    }

    [GeneratedRegex(@"\A(?:bytes[ =])?(\d+)-(\d+)(?:/(?:\d+|\*))?\z", RegexOptions.CultureInvariant)]
    private static partial Regex ContentRangeRegex();

    private enum RouteKind
    {
        None,
        Manifest,
        Blob,
        StartUpload,
        Upload,
        Tags,
        Referrers,
    }

    /// <summary>
    /// What a request names: a manifest by its tag or digest, a blob by its digest, an upload by its id.
    /// </summary>
    private readonly record struct OciRoute(RouteKind Kind, string Slug, string Name, string Reference)
    {
        /// <summary>
        /// The repository name as clients know it, with the feed's slug.
        /// </summary>
        public string FullName => $"{Slug}/{Name}";
    }
}
