using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PaGetto.Core.Authentication;
using PaGetto.Core.Conan;
using PaGetto.Core.Configuration;
using PaGetto.Core.Entities;
using PaGetto.Core.Feeds;
using PaGetto.Core.Maven;
using PaGetto.Web.Audit;
using PaGetto.Web.Authentication;
using PaGetto.Web.Extensions;

namespace PaGetto.Web.Controllers;

/// <summary>
/// The Conan 2 remote of Conan feeds: the REST API v2 that <c>conan</c> speaks with a remote, at
/// <c>conan/</c> under the feed (<c>conan remote add {name} https://server/feeds/{slug}/conan</c>).
/// Conan asks <c>v1/ping</c> for the server's capabilities, signs in at <c>users/authenticate</c>
/// with Basic credentials for a token it then sends as a bearer token, and reads and writes
/// recipes and binaries below <c>v2/conans/{name}/{version}/{user}/{channel}</c>. Answers to errors
/// are plain text, which Conan shows.
/// </summary>
[FeedType(FeedType.Conan)]
[Authorize(AuthenticationSchemes = AuthenticationConstants.NugetBasicAuthenticationScheme, Policy = AuthenticationConstants.NugetUserPolicy)]
public class ConanController : Controller
{
    /// <summary>
    /// What the server tells Conan it supports. Conan 2 needs revisions.
    /// </summary>
    public const string Capabilities = "revisions";

    private const long BytesPerMiB = 1024L * 1024;

    private readonly IConanRepositoryService _repository;
    private readonly IFeedContext _feedContext;
    private readonly FeedChangeAuthorizer _changes;
    private readonly IFeedSettingsResolver _feedSettings;
    private readonly WebAuditLog _audit;
    private readonly IOptionsSnapshot<NugetAuthenticationOptions> _authOptions;

    public ConanController(
        IConanRepositoryService repository,
        IFeedContext feedContext,
        FeedChangeAuthorizer changes,
        IFeedSettingsResolver feedSettings,
        WebAuditLog audit,
        IOptionsSnapshot<NugetAuthenticationOptions> authOptions)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _feedContext = feedContext ?? throw new ArgumentNullException(nameof(feedContext));
        _changes = changes ?? throw new ArgumentNullException(nameof(changes));
        _feedSettings = feedSettings ?? throw new ArgumentNullException(nameof(feedSettings));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _authOptions = authOptions ?? throw new ArgumentNullException(nameof(authOptions));
    }

    // GET conan/v1/ping
    public IActionResult Ping()
    {
        Response.Headers["X-Conan-Server-Capabilities"] = Capabilities;
        return Ok();
    }

    // GET conan/v1/users/authenticate, conan/v2/users/authenticate
    // conan remote login sends Basic credentials and keeps the answer as its bearer token. A
    // personal access token is accepted as a bearer token, so it is the answer; a password is not.
    public IActionResult Authenticate()
    {
        var password = Request.GetApiKeyOrPassword();
        if (string.IsNullOrEmpty(password))
        {
            return Challenge(AuthenticationConstants.NugetBasicAuthenticationScheme);
        }

        // The Legacy mode checks API keys itself, as the token of every upload.
        if (_authOptions.Value.Mode == AuthenticationMode.Legacy || password.StartsWith(TokenService.TokenPrefix, StringComparison.Ordinal))
        {
            return Content(password, "text/plain");
        }

        return TextError(
            StatusCodes.Status401Unauthorized,
            "Sign in with a personal access token as the password (My Tokens in the web UI): conan remote login <remote> <username> -p <token>");
    }

    // GET conan/v1/users/check_credentials, conan/v2/users/check_credentials
    public IActionResult CheckCredentials()
    {
        return Content(User.Identity?.Name ?? string.Empty, "text/plain");
    }

    // GET conan/v2/conans/search?q={pattern}&ignorecase=False
    public async Task<IActionResult> Search(string q, string ignorecase, CancellationToken cancellationToken)
    {
        var ignoreCase = !string.Equals(ignorecase, "false", StringComparison.OrdinalIgnoreCase);
        var results = await _repository.SearchAsync(_feedContext.CurrentFeed, q, ignoreCase, cancellationToken);

        return Json(new JsonObject { ["results"] = new JsonArray(results.Select(r => (JsonNode)r).ToArray()) });
    }

    // GET conan/v2/conans/{name}/{version}/{user}/{channel}/latest
    public async Task<IActionResult> RecipeLatest(string name, string version, string user, string channel, CancellationToken cancellationToken)
    {
        if (!TryGetReference(name, version, user, channel, out var reference))
        {
            return InvalidReference();
        }

        var revisions = await _repository.ListRecipeRevisionsAsync(_feedContext.CurrentFeed, reference, cancellationToken);

        return revisions.Count == 0 ? RecipeNotFound(reference) : Json(ToJson(revisions[0]));
    }

    // GET conan/v2/conans/{name}/{version}/{user}/{channel}/revisions
    public async Task<IActionResult> RecipeRevisions(string name, string version, string user, string channel, CancellationToken cancellationToken)
    {
        if (!TryGetReference(name, version, user, channel, out var reference))
        {
            return InvalidReference();
        }

        var revisions = await _repository.ListRecipeRevisionsAsync(_feedContext.CurrentFeed, reference, cancellationToken);

        return revisions.Count == 0 ? RecipeNotFound(reference) : Json(ToJson(reference.ToSearchResult(), revisions));
    }

    // GET conan/v2/conans/{name}/{version}/{user}/{channel}/revisions/{recipeRevision}/files
    // GET .../revisions/{recipeRevision}/packages/{packageId}/revisions/{packageRevision}/files
    public async Task<IActionResult> Files(
        string name,
        string version,
        string user,
        string channel,
        string recipeRevision,
        string packageId,
        string packageRevision,
        CancellationToken cancellationToken)
    {
        if (!TryGetReference(name, version, user, channel, out var reference) || !AreValidIds(recipeRevision, packageId, packageRevision))
        {
            return InvalidReference();
        }

        var paths = await _repository.ListFilesAsync(_feedContext.CurrentFeed, reference, recipeRevision, packageId, packageRevision, cancellationToken);
        if (paths == null)
        {
            return packageId == null
                ? TextError(StatusCodes.Status404NotFound, $"Recipe not found: '{reference}#{recipeRevision}'")
                : PackageNotFound(reference, recipeRevision, packageId, packageRevision);
        }

        var files = new JsonObject();
        foreach (var path in paths.Order(StringComparer.Ordinal))
        {
            files[path] = new JsonObject();
        }

        return Json(new JsonObject { ["files"] = files });
    }

    // GET, HEAD conan/v2/conans/{name}/{version}/{user}/{channel}/revisions/{recipeRevision}/files/{**path}
    // GET, HEAD .../packages/{packageId}/revisions/{packageRevision}/files/{**path}
    public async Task<IActionResult> Download(
        string name,
        string version,
        string user,
        string channel,
        string recipeRevision,
        string packageId,
        string packageRevision,
        string path,
        CancellationToken cancellationToken)
    {
        if (!TryGetFile(name, version, user, channel, recipeRevision, packageId, packageRevision, path, out var reference, out var file))
        {
            return InvalidReference();
        }

        var content = await _repository.GetFileAsync(
            _feedContext.CurrentFeed,
            reference,
            file,
            countDownload: !HttpMethods.IsHead(Request.Method),
            cancellationToken);

        if (content == null)
        {
            return TextError(StatusCodes.Status404NotFound, $"{path} was not found in {reference}#{recipeRevision}.");
        }

        Response.Headers["X-Checksum-Sha1"] = content.File.Sha1;
        Response.Headers["X-Checksum-Md5"] = content.File.Md5;
        Response.Headers["X-Checksum-Sha256"] = content.File.Sha256;

        return File(
            content.Stream,
            content.ContentType,
            new DateTimeOffset(DateTime.SpecifyKind(content.File.CreatedAtUtc, DateTimeKind.Utc)),
            new Microsoft.Net.Http.Headers.EntityTagHeaderValue($"\"{content.File.Sha1}\""));
    }

    // PUT conan/v2/conans/{name}/{version}/{user}/{channel}/revisions/{recipeRevision}/files/{**path}
    // PUT .../packages/{packageId}/revisions/{packageRevision}/files/{**path}
    // conan upload sends a revision's files sorted by name, so conanmanifest.txt, which completes
    // the revision, comes last.
    public async Task<IActionResult> Upload(
        string name,
        string version,
        string user,
        string channel,
        string recipeRevision,
        string packageId,
        string packageRevision,
        string path,
        CancellationToken cancellationToken)
    {
        var feed = _feedContext.CurrentFeed;
        if (!TryGetFile(name, version, user, channel, recipeRevision, packageId, packageRevision, path, out var reference, out var file))
        {
            await AuditAsync(LogLevel.Warning, "package_upload_invalid_package", null);
            return TextError(StatusCodes.Status400BadRequest, "The reference, revision or file path is not valid.");
        }

        var denied = await CheckCanChangeAsync(FeedPermissionRequirement.Push, "package_upload", reference, cancellationToken);
        if (denied != null)
        {
            return denied;
        }

        // The server-wide request limit applies before the feed is known; a feed can only lower it.
        var maxBytes = _feedSettings.GetMaxPackageSizeBytes(feed);
        if (Request.ContentLength > maxBytes)
        {
            await AuditAsync(LogLevel.Warning, "package_upload_too_large", reference);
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
            result = await _repository.PutFileAsync(feed, reference, file, Request.Body, maxBytes, cancellationToken);
        }
        catch (BadHttpRequestException e) when (e.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            await AuditAsync(LogLevel.Warning, "package_upload_too_large", reference);
            return TooLarge(maxBytes);
        }

        switch (result.Status)
        {
            case MavenPutStatus.Success:
                // A revision is uploaded as several files; it is complete with its manifest.
                if (result.StoredFile && file.IsManifest)
                {
                    await AuditAsync(LogLevel.Information, "package_upload_succeeded", reference);
                }

                return StatusCode(StatusCodes.Status201Created);

            case MavenPutStatus.Conflict:
                await AuditAsync(LogLevel.Warning, "package_upload_already_exists", reference);
                return TextError(StatusCodes.Status409Conflict, result.Message);

            case MavenPutStatus.TooLarge:
                await AuditAsync(LogLevel.Warning, "package_upload_too_large", reference);
                return TextError(StatusCodes.Status413PayloadTooLarge, result.Message);

            default:
                await AuditAsync(LogLevel.Warning, "package_upload_invalid_package", reference);
                return TextError(StatusCodes.Status400BadRequest, result.Message);
        }
    }

    // GET conan/v2/conans/{name}/{version}/{user}/{channel}/search
    // GET .../revisions/{recipeRevision}/search
    public async Task<IActionResult> SearchPackages(
        string name,
        string version,
        string user,
        string channel,
        string recipeRevision,
        CancellationToken cancellationToken)
    {
        if (!TryGetReference(name, version, user, channel, out var reference) || !AreValidIds(recipeRevision, null, null, recipeRevisionRequired: false))
        {
            return InvalidReference();
        }

        var packages = await _repository.SearchPackagesAsync(_feedContext.CurrentFeed, reference, recipeRevision, cancellationToken);

        return packages == null ? RecipeNotFound(reference) : Json(packages);
    }

    // GET conan/v2/conans/{name}/{version}/{user}/{channel}/revisions/{recipeRevision}/packages/{packageId}/latest
    public async Task<IActionResult> PackageLatest(
        string name,
        string version,
        string user,
        string channel,
        string recipeRevision,
        string packageId,
        CancellationToken cancellationToken)
    {
        if (!TryGetReference(name, version, user, channel, out var reference) || !AreValidIds(recipeRevision, packageId, null))
        {
            return InvalidReference();
        }

        var revisions = await _repository.ListPackageRevisionsAsync(_feedContext.CurrentFeed, reference, recipeRevision, packageId, cancellationToken);

        return revisions.Count == 0
            ? PackageNotFound(reference, recipeRevision, packageId, null)
            : Json(ToJson(revisions[0]));
    }

    // GET conan/v2/conans/{name}/{version}/{user}/{channel}/revisions/{recipeRevision}/packages/{packageId}/revisions
    public async Task<IActionResult> PackageRevisions(
        string name,
        string version,
        string user,
        string channel,
        string recipeRevision,
        string packageId,
        CancellationToken cancellationToken)
    {
        if (!TryGetReference(name, version, user, channel, out var reference) || !AreValidIds(recipeRevision, packageId, null))
        {
            return InvalidReference();
        }

        var revisions = await _repository.ListPackageRevisionsAsync(_feedContext.CurrentFeed, reference, recipeRevision, packageId, cancellationToken);

        return revisions.Count == 0
            ? PackageNotFound(reference, recipeRevision, packageId, null)
            : Json(ToJson($"{reference.ToSearchResult()}#{recipeRevision}:{packageId}", revisions));
    }

    // DELETE conan/v2/conans/{name}/{version}/{user}/{channel}: the version with all its revisions.
    // DELETE .../revisions/{recipeRevision}: a recipe revision with its binaries.
    // DELETE .../revisions/{recipeRevision}/packages: every binary of a recipe revision.
    // DELETE .../revisions/{recipeRevision}/packages/{packageId}: a binary with all its revisions.
    // DELETE .../revisions/{recipeRevision}/packages/{packageId}/revisions/{packageRevision}: a package revision.
    public async Task<IActionResult> Delete(
        string name,
        string version,
        string user,
        string channel,
        string recipeRevision,
        string packageId,
        string packageRevision,
        bool packages,
        CancellationToken cancellationToken)
    {
        if (!TryGetReference(name, version, user, channel, out var reference)
            || !AreValidIds(recipeRevision, packageId, packageRevision, recipeRevisionRequired: false))
        {
            return InvalidReference();
        }

        var denied = await CheckCanChangeAsync(FeedPermissionRequirement.Delete, "package_delete", reference, cancellationToken);
        if (denied != null)
        {
            return denied;
        }

        var feed = _feedContext.CurrentFeed;
        var deletedBy = WebAuditLog.GetActor(HttpContext);
        bool found;
        if (recipeRevision == null)
        {
            found = await _repository.DeleteRecipeAsync(feed, reference, deletedBy, cancellationToken);
        }
        else
        {
            var prefix = packageRevision != null ? ConanStoredFile.GetPackageRevisionPrefix(recipeRevision, packageId, packageRevision)
                : packageId != null ? ConanStoredFile.GetPackagePrefix(recipeRevision, packageId)
                : packages ? ConanStoredFile.GetPackagePrefix(recipeRevision)
                : ConanStoredFile.GetRevisionPrefix(recipeRevision);

            found = await _repository.DeleteFilesAsync(feed, reference, prefix, deletedBy, cancellationToken);
        }

        if (!found)
        {
            await AuditAsync(LogLevel.Warning, "package_delete_not_found", reference);
            return packageId == null && !packages
                ? RecipeNotFound(reference)
                : PackageNotFound(reference, recipeRevision, packageId, packageRevision);
        }

        await AuditAsync(LogLevel.Information, "package_delete_succeeded", reference);

        return Ok();
    }

    private static bool TryGetReference(string name, string version, string user, string channel, out ConanReference reference)
    {
        return ConanReference.TryCreate(name, version, user, channel, out reference);
    }

    private static bool TryGetFile(
        string name,
        string version,
        string user,
        string channel,
        string recipeRevision,
        string packageId,
        string packageRevision,
        string path,
        out ConanReference reference,
        out ConanStoredFile file)
    {
        file = null;
        if (!TryGetReference(name, version, user, channel, out reference)
            || !AreValidIds(recipeRevision, packageId, packageRevision)
            || (packageId == null) != (packageRevision == null)
            || !ConanReference.IsValidFilePath(path))
        {
            return false;
        }

        file = packageId == null
            ? ConanStoredFile.ForRecipe(recipeRevision, path)
            : ConanStoredFile.ForPackage(recipeRevision, packageId, packageRevision, path);
        return true;
    }

    private static bool AreValidIds(string recipeRevision, string packageId, string packageRevision, bool recipeRevisionRequired = true)
    {
        if (recipeRevision == null)
        {
            return !recipeRevisionRequired && packageId == null && packageRevision == null;
        }

        return ConanReference.IsValidId(recipeRevision)
            && (packageId == null || ConanReference.IsValidId(packageId))
            && (packageRevision == null || (packageId != null && ConanReference.IsValidId(packageRevision)));
    }

    /// <summary>
    /// Returns null when the caller may change the current feed, or the response to send otherwise.
    /// Conan signs in when it is challenged, and shows the text of a 403.
    /// </summary>
    private async Task<IActionResult> CheckCanChangeAsync(string permission, string action, ConanReference reference, CancellationToken cancellationToken)
    {
        var access = await _changes.CheckAsync(User, Request.GetApiKeyOrPassword(), permission, cancellationToken);
        if (access == FeedChangeAccess.Unauthorized)
        {
            if (!Request.Headers.ContainsKey("Authorization"))
            {
                return Challenge(AuthenticationConstants.NugetBasicAuthenticationScheme);
            }

            await AuditAsync(LogLevel.Warning, $"{action}_unauthorized", reference);
            return TextError(
                StatusCodes.Status403Forbidden,
                permission == FeedPermissionRequirement.Push
                    ? "You do not have permission to upload packages to this feed."
                    : "You do not have permission to remove packages from this feed.");
        }

        if (access == FeedChangeAccess.ReadOnly)
        {
            await AuditAsync(LogLevel.Warning, $"{action}_read_only", reference);
            return TextError(StatusCodes.Status403Forbidden, "This feed is read-only.");
        }

        if (access == FeedChangeAccess.QuotaExceeded)
        {
            await AuditAsync(LogLevel.Warning, $"{action}_quota_exceeded", reference);
            return TextError(StatusCodes.Status413PayloadTooLarge, _changes.QuotaExceededMessage);
        }

        return null;
    }

    private static JsonObject ToJson(ConanRevision revision)
    {
        return new JsonObject
        {
            ["revision"] = revision.Revision,
            ["time"] = revision.FormattedTime,
        };
    }

    private static JsonObject ToJson(string reference, IReadOnlyList<ConanRevision> revisions)
    {
        return new JsonObject
        {
            ["reference"] = reference,
            ["revisions"] = new JsonArray(revisions.Select(r => (JsonNode)ToJson(r)).ToArray()),
        };
    }

    private static ContentResult RecipeNotFound(ConanReference reference)
    {
        return TextError(StatusCodes.Status404NotFound, $"Recipe not found: '{reference}'");
    }

    private static ContentResult PackageNotFound(ConanReference reference, string recipeRevision, string packageId, string packageRevision)
    {
        var package = $"{reference}#{recipeRevision}" + (packageId == null ? string.Empty : $":{packageId}")
            + (packageRevision == null ? string.Empty : $"#{packageRevision}");
        return TextError(StatusCodes.Status404NotFound, $"Binary package not found: '{package}'");
    }

    private static ContentResult InvalidReference()
    {
        return TextError(StatusCodes.Status400BadRequest, "The reference, revision or package id is not valid.");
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
            Content = message,
        };
    }

    private async Task AuditAsync(LogLevel level, string eventName, ConanReference reference)
    {
        await _audit.PackageApiAsync(
            HttpContext,
            level,
            eventName,
            _feedContext.CurrentFeed.Slug,
            reference?.PackageName,
            reference?.Version,
            Request.GetApiKeyOrPassword());
    }
}
