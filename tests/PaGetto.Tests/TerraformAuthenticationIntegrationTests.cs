using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using PaGetto.Core.Authentication;
using PaGetto.Core.Entities;
using PaGetto.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace PaGetto.Tests;

/// <summary>
/// A Terraform feed with user accounts: Terraform and OpenTofu send a personal access token as a
/// bearer token to the registry API, but nothing to the download links it answers, which carry a
/// token of their own. Uploads need the push permission.
/// </summary>
public class TerraformAuthenticationIntegrationTests : IDisposable
{
    private const string Feed = "infra";
    private const string Module = "acme/network/aws";
    private const string Password = "TestPassword123!";

    private readonly PaGettoApplication _app;
    private readonly HttpClient _client;

    public TerraformAuthenticationIntegrationTests(ITestOutputHelper output)
    {
        _app = new PaGettoApplication(output, null, dict =>
        {
            dict["Authentication:Mode"] = "Local";
        });
        _client = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
    }

    [Theory]
    [InlineData("feeds/infra/terraform/modules/v1/acme/network/aws/versions")]
    [InlineData("feeds/infra/terraform/providers/v1/acme/example/versions")]
    [InlineData("feeds/infra/.well-known/terraform.json")]
    // Feeds that don't exist answer the same, so feeds can't be probed.
    [InlineData("feeds/missing/terraform/modules/v1/acme/network/aws/versions")]
    [InlineData("feeds/missing/.well-known/terraform.json")]
    public async Task AnonymousRequestIsChallenged(string path)
    {
        await _app.CreateTerraformFeedAsync(Feed);

        using var response = await _client.GetAsync(path);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task TheDiscoveryDocumentAtTheRootIsAnonymous()
    {
        await _app.CreateTerraformFeedAsync(Feed);

        var document = JsonNode.Parse(await _client.GetStringAsync(".well-known/terraform.json"))!;

        Assert.Equal($"/feeds/{Feed}/terraform/providers/v1/", document["providers.v1"]!.GetValue<string>());
    }

    [Fact]
    public async Task AReaderDownloadsWithATokenAndTheLinkWorksWithoutOne()
    {
        var feed = await _app.CreateTerraformFeedAsync(Feed);
        var publisher = await CreateUserAsync(feed, "publisher", canPush: true);
        var reader = await CreateUserAsync(feed, "reader", canPush: false);

        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", publisher);
        await _client.PublishModuleAsync(Feed, Module, "1.0.0");

        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", reader);
        using var download = await _client.GetAsync(TerraformTestClient.ModuleUrl(Feed, Module, "1.0.0/download"));
        Assert.Equal(HttpStatusCode.NoContent, download.StatusCode);

        using var anonymous = _app.CreateClient();
        var archive = await anonymous.GetByteArrayAsync(TerraformTestClient.Local(Assert.Single(download.Headers.GetValues("X-Terraform-Get"))));
        Assert.Equal(TerraformTestClient.ModuleArchive(), archive);
    }

    [Fact]
    public async Task UploadsNeedThePushPermission()
    {
        var feed = await _app.CreateTerraformFeedAsync(Feed);
        var reader = await CreateUserAsync(feed, "reader", canPush: false);

        using (var anonymous = await _client.PutAsync(TerraformTestClient.ModuleUrl(Feed, Module, "1.0.0"), new ByteArrayContent(TerraformTestClient.ModuleArchive())))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        }

        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", reader);
        using (var module = await _client.PutAsync(TerraformTestClient.ModuleUrl(Feed, Module, "1.0.0"), new ByteArrayContent(TerraformTestClient.ModuleArchive())))
        {
            Assert.Equal(HttpStatusCode.Forbidden, module.StatusCode);
            Assert.Contains("permission", await module.Content.ReadAsStringAsync());
        }

        using var form = TerraformTestClient.ProviderUpload("example", "1.0.0");
        using var provider = await _client.PostAsync(TerraformTestClient.ProviderUrl(Feed, "acme/example", "1.0.0"), form);
        Assert.Equal(HttpStatusCode.Forbidden, provider.StatusCode);
    }

    /// <summary>
    /// Creates a local account that can read the feed, and push to it if asked.
    /// </summary>
    /// <returns>The account's personal access token.</returns>
    private async Task<string> CreateUserAsync(Feed feed, string username, bool canPush)
    {
        using var scope = _app.Services.CreateScope();
        var userService = scope.ServiceProvider.GetRequiredService<IUserService>();
        var permissionService = scope.ServiceProvider.GetRequiredService<IPermissionService>();
        var tokenService = scope.ServiceProvider.GetRequiredService<ITokenService>();

        var user = await userService.CreateLocalUserAsync(
            username, username, null, Password, canLoginToUI: false, createdByUserId: null, CancellationToken.None);

        await permissionService.GrantPermissionAsync(user.Id, PrincipalType.User, feed.Id, canPush: canPush, canPull: true, CancellationToken.None);

        var token = await tokenService.CreateTokenAsync(user.Id, "terraform", DateTime.UtcNow.AddDays(1), CancellationToken.None);
        return token.PlaintextToken;
    }

    public void Dispose()
    {
        _client.Dispose();
        _app.Dispose();
    }
}
