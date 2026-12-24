using System;
using System.IO;
using System.Linq;
using PaGetto.Aliyun;
using PaGetto.Aws;
using PaGetto.Azure;
using PaGetto.DataProtection;
using PaGetto.Core;
using PaGetto.Core.Audit;
using PaGetto.Core.Configuration;
using PaGetto.Core.Diagnostics;
using PaGetto.Core.Email;
using PaGetto.Core.Entities;
using PaGetto.Core.Extensions;
using PaGetto.Core.Indexing;
using PaGetto.Core.Notifications;
using PaGetto.Core.Oci;
using PaGetto.Core.Replication;
using PaGetto.Core.Retention;
using PaGetto.Core.Search;
using PaGetto.Core.Storage;
using PaGetto.Core.Updates;
using PaGetto.Core.MaliciousPackages;
using PaGetto.Core.Vulnerabilities;
using PaGetto.Core.Webhooks;
using PaGetto.Database.MySql;
using PaGetto.Database.PostgreSql;
using PaGetto.Database.Sqlite;
using PaGetto.Database.SqlServer;
using PaGetto.Gcp;
using PaGetto.Tencent;
using PaGetto.Web;
using PaGetto.Web.Extensions;
using PaGetto.Web.Middleware;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using HealthCheckOptions = Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions;

namespace PaGetto;

public class Startup
{
    private IConfiguration Configuration { get; }
    private IWebHostEnvironment Environment { get; }

    public Startup(IConfiguration configuration, IWebHostEnvironment environment)
    {
        Configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        Environment = environment ?? throw new ArgumentNullException(nameof(environment));
    }

    public void ConfigureServices(IServiceCollection services)
    {
        services.ConfigureOptions<ValidatePaGettoOptions>();
        services.ConfigureOptions<ConfigurePaGettoServer>();

        services.AddPaGettoOptions<IISServerOptions>(nameof(IISServerOptions));
        services.AddPaGettoWebApplication(ConfigurePaGettoApplication);
        AddExtensions(services);

        // You can swap between implementations of subsystems like storage and search using PaGetto's configuration.
        // Each subsystem's implementation has a provider that reads the configuration to determine if it should be
        // activated. PaGetto will run through all its providers until it finds one that is active.
        services.AddScoped(DependencyInjectionExtensions.GetServiceFromProviders<IContext>);
        services.AddTransient(DependencyInjectionExtensions.GetServiceFromProviders<IStorageService>);
        services.AddTransient(DependencyInjectionExtensions.GetServiceFromProviders<IPackageDatabase>);
        services.AddTransient(DependencyInjectionExtensions.GetServiceFromProviders<ISearchService>);
        services.AddTransient(DependencyInjectionExtensions.GetServiceFromProviders<ISearchIndexer>);
        services.AddTransient(DependencyInjectionExtensions.GetServiceFromProviders<IEmailSender>);

        // Emails token owners as their personal access tokens approach expiry.
        services.AddHostedService<PatExpiryNotificationService>();

        // Fills size, copyright and license expression of packages stored before they were recorded.
        services.AddHostedService<PackageMetadataBackfillService>();

        // Deletes audit events older than Audit:RetentionDays.
        services.AddHostedService<AuditRetentionService>();

        // Removes unused mirrored versions and versions beyond the retention limits of artifact feeds.
        services.AddHostedService<RetentionCleanupService>();

        // Removes the blobs of OCI feeds that no manifest references, and abandoned uploads.
        services.AddHostedService<OciGarbageCollectionService>();

        // Sends package changes to the webhooks of their feeds.
        services.AddHostedService<WebhookDeliveryService>();

        // Brings the feeds that are replicated with another server up to date.
        services.AddHostedService<ReplicationService>();

        // Matches stored versions against the OSV vulnerability database.
        services.AddHostedService<VulnerabilityScanService>();
        services.AddHostedService<MaliciousPackageRefreshService>();

        // Looks up the latest PaGetto release for the notice on the admin pages.
        services.AddHostedService<ReleaseCheckService>();

        services.AddHealthChecks();

        AddMetrics(services);

        services.AddCors();

        // Configured by ConfigurePaGettoServer; only used when RequestRateLimit:Enabled is true.
        services.AddRateLimiter(_ => { });

        // text/html is left out on purpose: compressing pages that carry antiforgery tokens
        // over HTTPS enables BREACH-style attacks. The NuGet API is JSON; the other package APIs
        // serve their indexes as text, XML and their own JSON and HTML types. A range response is
        // never compressed, so Bundler's partial /versions updates still match their digests.
        services.AddResponseCompression(options =>
        {
            options.EnableForHttps = true;
            options.MimeTypes =
            [
                "application/json", "text/css", "text/javascript", "application/javascript", "image/svg+xml",
                "text/plain", "application/xml", "text/xml", "application/atom+xml",
                "application/vnd.pypi.simple.v1+json", "application/vnd.pypi.simple.v1+html",
                "application/vnd.pub.v2+json", "application/vnd.swift.registry.v1+json",
            ];
            options.Providers.Add<BrotliCompressionProvider>();
            options.Providers.Add<GzipCompressionProvider>();
        });

        var securityHeaders = Configuration.GetSection(nameof(PaGettoOptions.SecurityHeaders)).Get<SecurityHeadersOptions>() ?? new SecurityHeadersOptions();
        services.AddHsts(options => options.MaxAge = TimeSpan.FromDays(securityHeaders.HstsMaxAgeDays));

        ConfigureDataProtection(services, Configuration.GetSection(nameof(PaGettoOptions.DataProtection)).Get<KeyProtectionOptions>());
    }

    /// <summary>
    /// Adds the feed types of the extensions folder. The default folder may be missing, a configured one may not.
    /// </summary>
    private void AddExtensions(IServiceCollection services)
    {
        var configured = Configuration[nameof(PaGettoOptions.ExtensionsPath)];
        var folder = Path.Combine(Environment.ContentRootPath, string.IsNullOrEmpty(configured) ? "extensions" : configured);

        if (!string.IsNullOrEmpty(configured) || Directory.Exists(folder))
        {
            services.AddPaGettoExtensions(folder);
        }
    }

    private static void ConfigureDataProtection(IServiceCollection services, KeyProtectionOptions keyProtection)
    {
        // Persist the Data Protection key ring through PaGetto's storage abstraction so it survives
        // container restarts and new revisions, for every storage backend (FileSystem, Azure Blob,
        // S3, GCS, OSS, COS). Without persistence the key ring lives in the container's ephemeral
        // filesystem and is regenerated on every restart, invalidating all existing antiforgery and
        // auth cookies — form POSTs then fail with HTTP 400 until users clear their cookies.
        var dataProtection = services
            .AddDataProtection()
            .SetApplicationName("PaGetto");

        // Encrypt the keys at rest when a certificate is configured. The same certificate decrypts
        // them, also when it was loaded from a file rather than from a certificate store.
        var certificate = DataProtectionCertificate.Load(keyProtection);
        if (certificate != null)
        {
            dataProtection
                .ProtectKeysWithCertificate(certificate)
                .UnprotectKeysWithAnyCertificate(certificate);
        }

        services.AddSingleton<IConfigureOptions<KeyManagementOptions>>(
            sp => new ConfigureStorageXmlRepository(sp));
    }

    /// <summary>
    /// Exports metrics over OTLP when <c>OTEL_EXPORTER_OTLP_ENDPOINT</c> is set, and for Prometheus
    /// to scrape when <c>Prometheus:Enabled</c> is true: PaGetto's own, and those of ASP.NET Core,
    /// Kestrel, HttpClient (the upstream requests), the runtime and EF Core. The OTLP exporter reads
    /// the other standard <c>OTEL_*</c> settings, e.g. the protocol and headers.
    /// </summary>
    private void AddMetrics(IServiceCollection services)
    {
        var exportToOtlp = !string.IsNullOrEmpty(Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]);
        var prometheus = Configuration.GetSection(nameof(PaGettoOptions.Prometheus)).Get<PrometheusOptions>();
        var exportToPrometheus = prometheus?.Enabled == true;
        if (!exportToOtlp && !exportToPrometheus)
        {
            return;
        }

        var serviceName = Configuration["OTEL_SERVICE_NAME"];
        services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(
                string.IsNullOrEmpty(serviceName) ? "pagetto" : serviceName,
                serviceVersion: typeof(Startup).Assembly.GetName().Version?.ToString()))
            .WithMetrics(metrics =>
            {
                metrics.AddMeter(
                    PaGettoMetrics.MeterName,
                    "Microsoft.AspNetCore.Hosting",
                    "Microsoft.AspNetCore.Server.Kestrel",
                    "Microsoft.AspNetCore.Routing",
                    "Microsoft.AspNetCore.Diagnostics",
                    "Microsoft.AspNetCore.RateLimiting",
                    "System.Net.Http",
                    "System.Runtime",
                    "Microsoft.EntityFrameworkCore");

                if (exportToOtlp)
                {
                    metrics.AddOtlpExporter();
                }

                if (exportToPrometheus)
                {
                    metrics.AddPrometheusExporter();
                }
            });
    }

    /// <summary>
    /// Serves the metrics to Prometheus, on the separate port only when one is set.
    /// </summary>
    private static void UsePrometheus(IApplicationBuilder app, PrometheusOptions prometheus)
    {
        if (prometheus.Port is { } port)
        {
            ListenOn(app, port);
        }

        app.UseOpenTelemetryPrometheusScrapingEndpoint(
            meterProvider: null,
            predicate: context => context.Request.Path.Equals(prometheus.Path, StringComparison.OrdinalIgnoreCase)
                && (prometheus.Port == null || context.Connection.LocalPort == prometheus.Port),
            path: null,
            configureBranchedPipeline: branch =>
            {
                if (!string.IsNullOrEmpty(prometheus.Token))
                {
                    branch.UseMiddleware<PrometheusTokenMiddleware>(prometheus.Token);
                }
            },
            optionsName: null);
    }

    /// <summary>
    /// Adds a port to the addresses the server binds to when it starts, which is after the pipeline
    /// is built.
    /// </summary>
    private static void ListenOn(IApplicationBuilder app, int port)
    {
        var addresses = app.ServerFeatures.Get<IServerAddressesFeature>()?.Addresses;
        if (addresses is not { IsReadOnly: false } || addresses.Any(address => BindingAddress.Parse(address).Port == port))
        {
            return;
        }

        if (addresses.Count == 0)
        {
            // Kestrel only falls back to its default address when there is no other.
            addresses.Add("http://localhost:5000");
        }

        addresses.Add($"http://+:{port}");
    }

    private void ConfigurePaGettoApplication(PaGettoApplication app)
    {
        //Add base authentication and authorization
        app.AddNugetBasicHttpAuthentication();
        app.AddNugetBasicHttpAuthorization();

        // Add the web session, with single sign-on (Entra ID or OIDC) when configured
        app.AddWebUiAuthentication(Configuration, Environment);

        // Add database providers.
        app.AddMySqlDatabase();
        app.AddPostgreSqlDatabase();
        app.AddSqliteDatabase();
        app.AddSqlServerDatabase();

        // Add storage providers.
        app.AddFileStorage();
        app.AddAliyunOssStorage();
        app.AddAwsS3Storage();
        app.AddAzureBlobStorage();
        app.AddGoogleCloudStorage();
        app.AddTencentOssStorage();

        // Add search providers.
        //app.AddAzureSearch();

        // Add email providers. SMTP and the no-op sender are registered by the
        // core defaults; Graph needs its Azure client wired up here.
        app.AddGraphEmail();
    }

    // This method gets called by the runtime. Use this method to configure the HTTP request pipeline.
    public void Configure(IApplicationBuilder app, IWebHostEnvironment env)
    {
        var options = Configuration.Get<PaGettoOptions>();

        if (env.IsDevelopment())
        {
            app.UseDeveloperExceptionPage();
            app.UseStatusCodePages();
        }

        app.UseForwardedHeaders();
        app.UsePathBase(options.PathBase);

        if (!env.IsDevelopment() && options.SecurityHeaders?.EnableHsts == true)
        {
            app.UseHsts();
        }

        app.UseMiddleware<SecurityHeadersMiddleware>();
        app.UseResponseCompression();

        // Liveness probe
        // registered before FeedResolutionMiddleware so it never resolves the DbContext or other services.
        app.UseHealthChecks("/livez", new HealthCheckOptions { Predicate = _ => false });

        // Like the probe, before authentication and the rate limiter: a scrape only needs the token.
        if (options.Prometheus?.Enabled == true)
        {
            UsePrometheus(app, options.Prometheus);
        }

        app.UseMiddleware<FeedStaticFilePathMiddleware>();
        app.UseStaticFiles();

        // The language of the web UI's text, from the language cookie or the browser.
        app.UseRequestLocalization();

        // Before authentication: moves the token of a VSIX or VS Code gallery URL to the Authorization header.
        app.UseMiddleware<VsixGalleryTokenMiddleware>();
        app.UseMiddleware<VsCodeGalleryTokenMiddleware>();
        app.UseAuthentication();

        // After authentication so requests can be partitioned by user name.
        if (options.RequestRateLimit?.Enabled == true)
        {
            app.UseRateLimiter();
        }

        app.UseMiddleware<FeedResolutionMiddleware>();
        app.UseMiddleware<MustChangePasswordMiddleware>();
        app.UseRouting();
        app.UseMiddleware<GroupFeedPushTargetMiddleware>();
        app.UseAuthorization();
        app.UseMiddleware<FeedTypeMiddleware>();

        app.UseCors(ConfigurePaGettoServer.CorsPolicy);

        app.UseOperationCancelledMiddleware();
        app.UseMiddleware<MaliciousPackageMiddleware>();

        app.UseEndpoints(endpoints =>
        {
            var pagetto = new PaGettoEndpointBuilder();

            pagetto.MapEndpoints(endpoints);
        });

        app.UseHealthChecks(options.HealthCheck.Path,
            new HealthCheckOptions
            {
                ResponseWriter = async (context, report) =>
                {
                    await report.FormatAsJson(context.Response.Body, options.Statistics.ListConfiguredServices, options.HealthCheck.StatusPropertyName,
                        context.RequestAborted);
                },
                Predicate = check => check.IsConfigured(options)
            }
        );
    }
}
