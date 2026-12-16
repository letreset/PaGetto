using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using PaGetto.Core.Authentication;
using PaGetto.Core.Entities;
using PaGetto.Core.Feeds;
using PaGetto.Core.Oci;
using PaGetto.Core.Replication;
using PaGetto.Core.Transfer;
using PaGetto.Core.Webhooks;
using PaGetto.Web.Audit;
using PaGetto.Web.Authentication;
using PaGetto.Web.Extensions;

namespace PaGetto.Web.Controllers;

/// <summary>
/// What another PaGetto server replicates the current feed through, below
/// <c>{feed}/api/v1/replication</c>. Reading needs the pull permission; every change needs both
/// the push and the delete permission, since it replaces and deletes versions whatever the
/// feed's overwrite and deletion settings are.
/// </summary>
[Authorize(AuthenticationSchemes = AuthenticationConstants.NugetBasicAuthenticationScheme, Policy = AuthenticationConstants.NugetUserPolicy)]
public class ReplicationController : Controller
{
    private const int MaxWebhookBytes = 64 * 1024;

    private readonly IFeedContext _feedContext;
    private readonly FeedChangeAuthorizer _authorizer;
    private readonly FeedInventoryReader _inventory;
    private readonly BundleService _bundles;
    private readonly LocalFeedEditor _editor;
    private readonly OciBlobStore _blobs;
    private readonly ReplicationTrigger _trigger;
    private readonly WebAuditLog _audit;

    public ReplicationController(
        IFeedContext feedContext,
        FeedChangeAuthorizer authorizer,
        FeedInventoryReader inventory,
        BundleService bundles,
        LocalFeedEditor editor,
        OciBlobStore blobs,
        ReplicationTrigger trigger,
        WebAuditLog audit)
    {
        _feedContext = feedContext ?? throw new ArgumentNullException(nameof(feedContext));
        _authorizer = authorizer ?? throw new ArgumentNullException(nameof(authorizer));
        _inventory = inventory ?? throw new ArgumentNullException(nameof(inventory));
        _bundles = bundles ?? throw new ArgumentNullException(nameof(bundles));
        _editor = editor ?? throw new ArgumentNullException(nameof(editor));
        _blobs = blobs ?? throw new ArgumentNullException(nameof(blobs));
        _trigger = trigger ?? throw new ArgumentNullException(nameof(trigger));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
    }

    private Feed CurrentFeed => _feedContext.CurrentFeed;

    [HttpGet]
    public async Task<IActionResult> Inventory(bool includeQuarantined, CancellationToken cancellationToken)
    {
        if (CurrentFeed.IsGroup)
        {
            return GroupRefused();
        }

        // Only a server that pushes to the feed has to know what is quarantined here.
        if (includeQuarantined && await RefuseChangeAsync(cancellationToken) is { } refused)
        {
            return refused;
        }

        return new JsonResult(await _inventory.ReadAsync(CurrentFeed, includeQuarantined, cancellationToken), FeedInventory.Json);
    }

    [HttpGet]
    public async Task<IActionResult> GetVersion(string name, string version, CancellationToken cancellationToken)
    {
        if (CurrentFeed.IsGroup)
        {
            return GroupRefused();
        }

        if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(version))
        {
            return NotFound();
        }

        var bundle = await _bundles.ExportVersionOrNullAsync(CurrentFeed, name, version, cancellationToken);
        return bundle == null ? NotFound() : File(bundle, "application/zip");
    }

    [HttpPost]
    [DisableRequestSizeLimit]
    public async Task<IActionResult> PutVersion(CancellationToken cancellationToken)
    {
        if (await RefuseChangeAsync(cancellationToken) is { } refused)
        {
            return refused;
        }

        await using var bundle = BundleService.CreateTempFile();
        await Request.Body.CopyToAsync(bundle, cancellationToken);
        bundle.Position = 0;

        (string Name, string Version) imported;
        try
        {
            imported = await _bundles.ImportVersionAsync(CurrentFeed, bundle, cancellationToken);
        }
        catch (InvalidDataException e)
        {
            return Problem(e.Message, statusCode: StatusCodes.Status400BadRequest);
        }

        await AuditAsync("package_upload_succeeded", imported.Name, imported.Version);
        return NoContent();
    }

    [HttpDelete]
    public async Task<IActionResult> DeleteVersion(string name, string version, CancellationToken cancellationToken)
    {
        if (await RefuseChangeAsync(cancellationToken) is { } refused)
        {
            return refused;
        }

        var actor = WebAuditLog.GetApiActor(HttpContext, Request.GetApiKey());
        if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(version) || !await _editor.DeleteAsync(CurrentFeed, name, version, actor, cancellationToken))
        {
            return NotFound();
        }

        await AuditAsync("package_delete_succeeded", name, version);
        return NoContent();
    }

    [HttpPut]
    public async Task<IActionResult> SetListing(string name, string version, bool listed, CancellationToken cancellationToken)
    {
        if (await RefuseChangeAsync(cancellationToken) is { } refused)
        {
            return refused;
        }

        if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(version) || !await _editor.SetListedAsync(CurrentFeed, name, version, listed, cancellationToken))
        {
            return NotFound();
        }

        await AuditAsync(listed ? "package_relist_succeeded" : "package_unlist_succeeded", name, version);
        return NoContent();
    }

    [HttpPut]
    public async Task<IActionResult> SetTag(string name, string tag, string version, CancellationToken cancellationToken)
    {
        if (await RefuseChangeAsync(cancellationToken) is { } refused)
        {
            return refused;
        }

        if (string.IsNullOrEmpty(name)
            || string.IsNullOrEmpty(tag)
            || string.IsNullOrEmpty(version)
            || !await _editor.SetTagAsync(CurrentFeed, name, tag, version, cancellationToken))
        {
            return NotFound();
        }

        await AuditAsync("package_tag_succeeded", name, version);
        return NoContent();
    }

    [HttpDelete]
    public async Task<IActionResult> RemoveTag(string name, string tag, CancellationToken cancellationToken)
    {
        if (await RefuseChangeAsync(cancellationToken) is { } refused)
        {
            return refused;
        }

        if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(tag) || !await _editor.RemoveTagAsync(CurrentFeed, name, tag, cancellationToken))
        {
            return NotFound();
        }

        await AuditAsync("package_untag_succeeded", name, tag);
        return NoContent();
    }

    /// <summary>
    /// Answers GET and HEAD.
    /// </summary>
    public async Task<IActionResult> GetBlob(string digest, CancellationToken cancellationToken)
    {
        if (CurrentFeed.IsGroup)
        {
            return GroupRefused();
        }

        var blob = IsBlob(digest) ? await _blobs.OpenOrNullAsync(CurrentFeed, digest, cancellationToken) : null;
        return blob == null ? NotFound() : File(blob, "application/octet-stream");
    }

    [HttpPut]
    [DisableRequestSizeLimit]
    public async Task<IActionResult> PutBlob(string digest, CancellationToken cancellationToken)
    {
        if (await RefuseChangeAsync(cancellationToken) is { } refused)
        {
            return refused;
        }

        if (!IsBlob(digest))
        {
            return NotFound();
        }

        using var blob = await OciTempFile.ReadAsync(Request.Body, long.MaxValue, long.MaxValue, cancellationToken);
        if (blob.Digest != digest)
        {
            return Problem("The content doesn't match the digest.", statusCode: StatusCodes.Status400BadRequest);
        }

        await _blobs.PutAsync(CurrentFeed.Slug, digest, blob.Stream, cancellationToken);
        return NoContent();
    }

    /// <summary>
    /// The webhook of the feed the current one follows: starts a replication. Trusted through its
    /// signature, so it needs no credentials.
    /// </summary>
    [HttpPost]
    [AllowAnonymous]
    public async Task<IActionResult> Notify(CancellationToken cancellationToken)
    {
        var feed = CurrentFeed;
        if (feed.ReplicationMode != ReplicationMode.Pull || string.IsNullOrEmpty(feed.ReplicationWebhookSecret))
        {
            return NotFound();
        }

        var body = new byte[MaxWebhookBytes + 1];
        var length = await Request.Body.ReadAtLeastAsync(body, body.Length, throwOnEndOfStream: false, cancellationToken);
        if (length > MaxWebhookBytes)
        {
            return StatusCode(StatusCodes.Status413PayloadTooLarge);
        }

        var expected = WebhookDeliveryService.Sign(feed.ReplicationWebhookSecret, body[..length]);
        var signature = Request.Headers[WebhookDeliveryService.SignatureHeader].ToString();
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(signature), Encoding.UTF8.GetBytes(expected)))
        {
            return Problem("The webhook's signature is missing or wrong.", statusCode: StatusCodes.Status401Unauthorized);
        }

        _trigger.Request(feed.Slug, ReplicationMode.Pull);
        return Accepted();
    }

    private bool IsBlob(string digest)
    {
        return CurrentFeed.Type == FeedType.Oci && OciDigest.IsValid(digest);
    }

    /// <returns>The answer to a caller who may not change the feed, or null.</returns>
    private async Task<IActionResult> RefuseChangeAsync(CancellationToken cancellationToken)
    {
        if (CurrentFeed.IsGroup)
        {
            return GroupRefused();
        }

        foreach (var permission in new[] { FeedPermissionRequirement.Delete, FeedPermissionRequirement.Push })
        {
            switch (await _authorizer.CheckAsync(User, Request.GetApiKeyOrPassword(), permission, cancellationToken))
            {
                case FeedChangeAccess.Unauthorized:
                    return Problem("Replication needs the pull, push and delete permissions on the feed.", statusCode: StatusCodes.Status403Forbidden);
                case FeedChangeAccess.ReadOnly:
                    return Problem("The feed is read-only.", statusCode: StatusCodes.Status403Forbidden);

                // A full feed can still delete versions, which makes room for others.
                case FeedChangeAccess.QuotaExceeded when Request.Method is "POST" or "PUT" && Request.ContentLength is not (null or 0):
                    return Problem(_authorizer.QuotaExceededMessage, statusCode: StatusCodes.Status413PayloadTooLarge);
            }
        }

        return null;
    }

    private ObjectResult GroupRefused()
    {
        return Problem("A group has no packages of its own; replicate its members.", statusCode: StatusCodes.Status400BadRequest);
    }

    private Task AuditAsync(string eventName, string name, string version)
    {
        return _audit.PackageApiAsync(HttpContext, LogLevel.Information, eventName, CurrentFeed.Slug, name, version, Request.GetApiKeyOrPassword());
    }
}
