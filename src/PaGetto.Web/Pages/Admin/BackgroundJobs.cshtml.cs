using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Localization;
using PaGetto.Core.Authentication;
using PaGetto.Core.BackgroundJobs;
using PaGetto.Core.Webhooks;
using PaGetto.Web.Audit;
using PaGetto.Web.Localization;

namespace PaGetto.Web.Pages.Admin;

/// <summary>
/// The background jobs of this server with their last run, and the webhook deliveries that failed.
/// </summary>
[Authorize(AuthenticationSchemes = AuthenticationConstants.CookieScheme)]
public class BackgroundJobsModel : PageModel
{
    /// <summary>
    /// The audit event of a job an administrator started.
    /// </summary>
    public const string JobStartedEvent = "background_job_started";

    /// <summary>
    /// The audit event of a failed webhook delivery an administrator sent again.
    /// </summary>
    public const string WebhookRetriedEvent = "webhook_delivery_retried";

    private readonly BackgroundJobMonitor _jobs;
    private readonly WebhookDeliveryFailures _failures;
    private readonly WebhookQueue _webhooks;
    private readonly IUserService _userService;
    private readonly WebAuditLog _audit;
    private readonly IStringLocalizer<UiText> _text;

    public BackgroundJobsModel(
        BackgroundJobMonitor jobs,
        WebhookDeliveryFailures failures,
        WebhookQueue webhooks,
        IUserService userService,
        WebAuditLog audit,
        IStringLocalizer<UiText> text)
    {
        _jobs = jobs ?? throw new ArgumentNullException(nameof(jobs));
        _failures = failures ?? throw new ArgumentNullException(nameof(failures));
        _webhooks = webhooks ?? throw new ArgumentNullException(nameof(webhooks));
        _userService = userService ?? throw new ArgumentNullException(nameof(userService));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _text = text ?? throw new ArgumentNullException(nameof(text));
    }

    public IReadOnlyList<BackgroundJobStatus> Jobs { get; private set; } = [];

    public IReadOnlyList<FailedWebhookDelivery> FailedDeliveries { get; private set; } = [];

    public string SuccessMessage { get; set; }

    /// <summary>
    /// A duration in the largest unit that fits, e.g. <c>0.4 s</c> or <c>3 min</c>.
    /// </summary>
    public static string FormatDuration(TimeSpan duration)
    {
        if (duration < TimeSpan.FromSeconds(10))
        {
            return duration.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s";
        }

        if (duration < TimeSpan.FromMinutes(2))
        {
            return duration.TotalSeconds.ToString("0", CultureInfo.InvariantCulture) + " s";
        }

        return duration.TotalMinutes.ToString("0", CultureInfo.InvariantCulture) + " min";
    }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (!await IsCurrentUserAdminAsync(cancellationToken))
            return RedirectToPage("/Index");

        Load();
        return Page();
    }

    public async Task<IActionResult> OnPostRunAsync(string name, CancellationToken cancellationToken)
    {
        if (!await IsCurrentUserAdminAsync(cancellationToken))
            return RedirectToPage("/Index");

        if (_jobs.RequestRun(name))
        {
            await _audit.AdminAsync(HttpContext, JobStartedEvent, name);
            var title = _jobs.List().First(j => j.Name == name).Title;
            SuccessMessage = _text["{0} starts in a moment.", title];
        }

        Load();
        return Page();
    }

    public async Task<IActionResult> OnPostRetryAsync(Guid id, CancellationToken cancellationToken)
    {
        if (!await IsCurrentUserAdminAsync(cancellationToken))
            return RedirectToPage("/Index");

        var failure = _failures.Remove(id);
        if (failure != null)
        {
            var change = failure.Change;
            _webhooks.Enqueue(change);
            await _audit.AdminAsync(HttpContext, WebhookRetriedEvent, change.FeedSlug, $"event={change.Event} package={change.PackageId} version={change.PackageVersion}");
            SuccessMessage = _text["{0} of feed {1} is sent again.", change.Event, change.FeedSlug];
        }

        Load();
        return Page();
    }

    private void Load()
    {
        Jobs = _jobs.List();
        FailedDeliveries = _failures.List();
    }

    private async Task<bool> IsCurrentUserAdminAsync(CancellationToken cancellationToken)
    {
        var claim = User.FindFirst(ClaimTypes.NameIdentifier);
        if (claim == null || !Guid.TryParse(claim.Value, out var userId)) return false;
        return await _userService.IsAdminAsync(userId, cancellationToken);
    }
}
