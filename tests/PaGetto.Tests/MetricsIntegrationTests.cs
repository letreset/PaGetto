using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Metrics;
using PaGetto.Core.Diagnostics;
using PaGetto.Core.Entities;
using PaGetto.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace PaGetto.Tests;

public class MetricsIntegrationTests
{
    private readonly ITestOutputHelper _output;

    public MetricsIntegrationTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void MetricsAreExportedWhenAnOtlpEndpointIsSet()
    {
        using var app = new PaGettoApplication(_output, null, config => config["OTEL_EXPORTER_OTLP_ENDPOINT"] = "http://localhost:4317");

        Assert.NotNull(app.Services.GetService<MeterProvider>());
    }

    [Fact]
    public void MetricsAreOffByDefault()
    {
        using var app = new PaGettoApplication(_output);

        Assert.Null(app.Services.GetService<MeterProvider>());
    }

    [Fact]
    public async Task PrometheusEndpointIsOffByDefault()
    {
        using var app = new PaGettoApplication(_output);
        using var client = app.CreateClient();

        using var response = await client.GetAsync("metrics");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task PrometheusEndpointServesTheMetricsOfPaGetto()
    {
        using var app = new PaGettoApplication(_output, null, config => config["Prometheus:Enabled"] = "true");
        using var client = app.CreateClient();
        PaGettoMetrics.RecordPackageStored(FeedType.NuGet, mirrored: false);

        using var response = await client.GetAsync("metrics");
        var content = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/plain", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("pagetto_packages_stored", content);
        Assert.Contains("otel_scope_name=\"PaGetto\"", content);
    }

    [Fact]
    public async Task PrometheusEndpointUsesTheConfiguredPath()
    {
        using var app = new PaGettoApplication(_output, null, config =>
        {
            config["Prometheus:Enabled"] = "true";
            config["Prometheus:Path"] = "/internal/metrics";
        });
        using var client = app.CreateClient();

        using var configured = await client.GetAsync("internal/metrics");
        using var standard = await client.GetAsync("metrics");

        Assert.Equal(HttpStatusCode.OK, configured.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, standard.StatusCode);
    }

    [Theory]
    [InlineData(null, null, HttpStatusCode.Unauthorized)]
    [InlineData("Bearer", "wrong", HttpStatusCode.Unauthorized)]
    [InlineData("Basic", "scrape-token", HttpStatusCode.Unauthorized)]
    [InlineData("Bearer", "scrape-token", HttpStatusCode.OK)]
    public async Task PrometheusEndpointRequiresTheConfiguredToken(string scheme, string token, HttpStatusCode expected)
    {
        using var app = new PaGettoApplication(_output, null, config =>
        {
            config["Prometheus:Enabled"] = "true";
            config["Prometheus:Token"] = "scrape-token";
        });
        using var client = app.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "metrics");
        if (scheme != null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue(scheme, token);
        }

        using var response = await client.SendAsync(request);

        Assert.Equal(expected, response.StatusCode);
        Assert.Equal(expected == HttpStatusCode.Unauthorized, response.Headers.WwwAuthenticate.ToString() == "Bearer");
    }

    [Theory]
    [InlineData(9090, StatusCodes.Status200OK)]
    [InlineData(8080, StatusCodes.Status404NotFound)]
    public async Task PrometheusEndpointIsOnlyServedOnItsPort(int port, int expected)
    {
        using var app = new PaGettoApplication(_output, null, config =>
        {
            config["Prometheus:Enabled"] = "true";
            config["Prometheus:Port"] = "9090";
        });

        var context = await app.Server.SendAsync(request =>
        {
            request.Request.Method = HttpMethods.Get;
            request.Request.Path = "/metrics";
            request.Connection.LocalPort = port;
        });

        Assert.Equal(expected, context.Response.StatusCode);
    }
}
