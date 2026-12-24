using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using PaGetto.Core.Artifacts;
using PaGetto.Core.Authentication;
using PaGetto.Core.Feeds;
using PaGetto.Web;
using PaGetto.Web.Audit;
using PaGetto.Web.Authentication;
using PaGetto.Web.Extensions;

namespace TemplateFeedType;

/// <summary>
/// The protocol of the template clients. Routes are relative to the feed (<c>/feeds/{slug}/</c>).
/// <c>[FeedType]</c> keeps them to feeds of this type, and <c>[Authorize]</c> to callers who may read the feed.
/// </summary>
[FeedType(TemplateFeedType.TypeValue)]
[Authorize(AuthenticationSchemes = AuthenticationConstants.NugetBasicAuthenticationScheme, Policy = AuthenticationConstants.NugetUserPolicy)]
public class TemplateController : Controller
{
    private readonly TemplatePackageService _templates;
    private readonly IFeedContext _feedContext;
    private readonly FeedChangeAuthorizer _changes;
    private readonly WebAuditLog _audit;

    public TemplateController(TemplatePackageService templates, IFeedContext feedContext, FeedChangeAuthorizer changes, WebAuditLog audit)
    {
        _templates = templates;
        _feedContext = feedContext;
        _changes = changes;
        _audit = audit;
    }

    [HttpGet("templates/index.json")]
    public async Task<IActionResult> Index(CancellationToken cancellationToken)
    {
        return Json(await _templates.GetIndexAsync(_feedContext.CurrentFeed, cancellationToken));
    }

    [HttpGet("templates/{name}/{version}.zip")]
    public async Task<IActionResult> Download(string name, string version, CancellationToken cancellationToken)
    {
        var archive = await _templates.DownloadOrNullAsync(_feedContext.CurrentFeed, name, version, cancellationToken);
        return archive == null ? NotFound() : File(archive, "application/zip");
    }

    [HttpPut("templates/{name}/{version}.zip")]
    public async Task<IActionResult> Upload(string name, string version, CancellationToken cancellationToken)
    {
        // [Authorize] only checks reading; this checks pushing, read-only mode and the storage quota.
        var access = await _changes.CheckAsync(User, Request.GetApiKeyOrPassword(), FeedPermissionRequirement.Push, cancellationToken);
        if (access != FeedChangeAccess.Allowed)
        {
            await AuditAsync(LogLevel.Warning, "package_upload_denied", name, version);
            return access == FeedChangeAccess.Unauthorized && !Request.Headers.ContainsKey("Authorization")
                ? Challenge(AuthenticationConstants.NugetBasicAuthenticationScheme)
                : StatusCode(access == FeedChangeAccess.QuotaExceeded ? StatusCodes.Status413PayloadTooLarge : StatusCodes.Status403Forbidden);
        }

        try
        {
            if (!await _templates.UploadAsync(_feedContext.CurrentFeed, name, version, Request.Body, cancellationToken))
            {
                return Conflict($"{name} {version} already exists.");
            }
        }
        catch (InvalidDataException e)
        {
            return BadRequest(e.Message);
        }
        catch (ArtifactFileTooLargeException e)
        {
            return StatusCode(StatusCodes.Status413PayloadTooLarge, e.Message);
        }

        // Also sends the feed's webhook.
        await AuditAsync(LogLevel.Information, "package_upload_succeeded", name, version);
        return StatusCode(StatusCodes.Status201Created);
    }

    private Task AuditAsync(LogLevel level, string eventName, string name, string version)
    {
        return _audit.PackageApiAsync(HttpContext, level, eventName, _feedContext.CurrentFeed.Slug, name, version, Request.GetApiKeyOrPassword());
    }
}
