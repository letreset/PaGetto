using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PaGetto.Core.BackgroundJobs;
using PaGetto.Core.Entities;
using PaGetto.Core.Retention;
using PaGetto.Core.Webhooks;
using PaGetto.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace PaGetto.Tests;

/// <summary>
/// The admin page of the background jobs: their last runs, Run now and the retry of a failed
/// webhook delivery.
/// </summary>
public class WebUiBackgroundJobsTests : IDisposable
{
    private const string Password = "LocalPassword123!";
    private const string HookUrl = "https://hooks.test/pagetto";

    private readonly HookReceiver _receiver = new();
    private readonly PaGettoApplication _app;

    public WebUiBackgroundJobsTests(ITestOutputHelper output)
    {
        _app = new PaGettoApplication(output, _receiver, dict => dict["Authentication:Mode"] = "Local");
    }

    [Fact]
    public async Task ListsEveryBackgroundJob()
    {
        using var admin = await SignInAdminAsync();

        var page = await admin.GetStringAsync("/Admin/BackgroundJobs");

        foreach (var title in new[]
        {
            "Token expiry emails",
            "Package metadata backfill",
            "Audit retention",
            "Retention cleanup",
            "Webhook delivery",
            "Vulnerability scan",
            "Malicious package refresh",
            "Release check",
        })
        {
            Assert.Contains(title, page, StringComparison.Ordinal);
        }

        // The test host turns the release check off.
        Assert.Contains("UpdateCheck:Enabled is false.", page, StringComparison.Ordinal);
        Assert.Contains("No webhook delivery failed.", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunsTheRetentionCleanupNow()
    {
        using var admin = await SignInAdminAsync();

        using (var run = await admin.PostFormAsync("/Admin/BackgroundJobs", "Run", new Dictionary<string, string> { ["name"] = RetentionCleanupService.JobName }))
        {
            Assert.Equal(HttpStatusCode.OK, run.StatusCode);
            Assert.Contains("Retention cleanup starts in a moment.", await run.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        // Without Run now the first cleanup would wait a minute.
        var job = await WaitForAsync(RetentionCleanupService.JobName, BackgroundJobState.Succeeded);
        Assert.Equal("Removed 0 versions, purged 0 from the recycle bin", job.Summary);
        Assert.Contains("Removed 0 versions", await admin.GetStringAsync("/Admin/BackgroundJobs"), StringComparison.Ordinal);

        var auditEvent = await SingleAuditEventAsync("background_job_started");
        Assert.Equal(RetentionCleanupService.JobName, auditEvent.Target);
        Assert.Equal("admin", auditEvent.Actor);
    }

    [Fact]
    public async Task DoesNotRunAJobThatCantBeStarted()
    {
        using var admin = await SignInAdminAsync();

        using var run = await admin.PostFormAsync("/Admin/BackgroundJobs", "Run", new Dictionary<string, string> { ["name"] = "audit-retention" });

        Assert.DoesNotContain("starts in a moment", await run.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RetriesAFailedWebhookDelivery()
    {
        await _app.CreateNpmFeedAsync("npm", configure: f => f.WebhookUrl = HookUrl);
        var failures = _app.Services.GetRequiredService<WebhookDeliveryFailures>();
        failures.Add(new WebhookEvent("package_upload_succeeded", "npm", "my-package", "1.0.0", "alice", DateTime.UtcNow), HookUrl, "The webhook answered 503.");
        using var admin = await SignInAdminAsync();

        var page = await admin.GetStringAsync("/Admin/BackgroundJobs");
        Assert.Contains("The webhook answered 503.", page, StringComparison.Ordinal);
        Assert.Contains("my-package 1.0.0", page, StringComparison.Ordinal);

        var id = Assert.Single(failures.List()).Id;
        using (var retry = await admin.PostFormAsync("/Admin/BackgroundJobs", "Retry", new Dictionary<string, string> { ["id"] = id.ToString() }))
        {
            Assert.Contains("package_upload_succeeded of feed npm is sent again.", await retry.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        Assert.Contains("\"my-package\"", await _receiver.NextAsync(), StringComparison.Ordinal);
        Assert.Empty(failures.List());

        var job = await WaitForAsync(WebhookDeliveryService.JobName, BackgroundJobState.Succeeded);
        Assert.Equal("Sent package_upload_succeeded of feed npm", job.Summary);

        var auditEvent = await SingleAuditEventAsync("webhook_delivery_retried");
        Assert.Equal("npm", auditEvent.Target);
        Assert.Equal("event=package_upload_succeeded package=my-package version=1.0.0", auditEvent.Detail);
    }

    [Fact]
    public async Task OnlyAdminsSeeThePage()
    {
        await WebUiSession.SeedLocalUserAsync(_app, "user", Password);
        using var user = await WebUiSession.SignInAsync(_app, "user", Password);

        using var response = await user.Client.GetAsync("/Admin/BackgroundJobs");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
    }

    public void Dispose()
    {
        _app.Dispose();
        _receiver.Dispose();
        GC.SuppressFinalize(this);
    }

    private async Task<WebUiSession> SignInAdminAsync()
    {
        await WebUiSession.SeedLocalUserAsync(_app, "admin", Password, isAdmin: true);
        return await WebUiSession.SignInAsync(_app, "admin", Password);
    }

    private async Task<BackgroundJobStatus> WaitForAsync(string name, BackgroundJobState state)
    {
        var monitor = _app.Services.GetRequiredService<BackgroundJobMonitor>();
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            var job = monitor.List().Single(j => j.Name == name);
            if (job.State == state)
            {
                return job;
            }

            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException($"The job {name} is {job.State}: {job.Summary}");
            }

            await Task.Delay(50);
        }
    }

    private async Task<AuditEvent> SingleAuditEventAsync(string eventName)
    {
        using var scope = _app.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IContext>().AuditEvents.SingleAsync(e => e.Event == eventName);
    }

    /// <summary>
    /// Receives the webhook POSTs; every other request (a mirror's) is a 404.
    /// </summary>
    private sealed class HookReceiver : HttpMessageHandler
    {
        private readonly SemaphoreSlim _received = new(0);
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _bodies = new();

        public async Task<string> NextAsync()
        {
            if (!await _received.WaitAsync(TimeSpan.FromSeconds(10)))
            {
                throw new TimeoutException("No webhook was sent.");
            }

            _bodies.TryDequeue(out var body);
            return body;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method != HttpMethod.Post)
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            _bodies.Enqueue(await request.Content!.ReadAsStringAsync(cancellationToken));
            _received.Release();
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }

        protected override void Dispose(bool disposing)
        {
            _received.Dispose();
            base.Dispose(disposing);
        }
    }
}
