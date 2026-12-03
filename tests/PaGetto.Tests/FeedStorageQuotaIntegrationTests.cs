using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PaGetto.Core.Entities;
using PaGetto.Core.Feeds;
using PaGetto.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace PaGetto.Tests;

/// <summary>
/// A feed's storage quota counts the size of its packages and refuses pushes that would go over it.
/// </summary>
public class FeedStorageQuotaIntegrationTests : IDisposable
{
    private const long Mib = 1024 * 1024;

    private readonly PaGettoApplication _app;
    private readonly HttpClient _client;

    public FeedStorageQuotaIntegrationTests(ITestOutputHelper output)
    {
        _app = new PaGettoApplication(output);
        _client = _app.CreateClient();
    }

    [Fact]
    public async Task UsageCountsThePushedPackages()
    {
        var feed = await _app.CreateFeedAsync("quota");
        Assert.Equal(HttpStatusCode.Created, await PushAsync("feeds/quota/api/v2/package"));

        using var scope = _app.Services.CreateScope();
        var usage = scope.ServiceProvider.GetRequiredService<IFeedStorageUsageService>();
        var context = scope.ServiceProvider.GetRequiredService<IContext>();
        var size = await context.Packages.Where(p => p.FeedId == feed.Id).Select(p => p.Size).SingleAsync();

        Assert.True(size > 0);
        Assert.Equal(size, await usage.GetUsedBytesAsync(feed.Id, CancellationToken.None));
        Assert.Equal(size, (await usage.GetUsedBytesByFeedAsync(CancellationToken.None))[feed.Id]);
    }

    [Fact]
    public async Task PushToAFullFeedIsRefusedButDeletesStillWork()
    {
        var feed = await _app.CreateFeedAsync("quota");
        Assert.Equal(HttpStatusCode.Created, await PushAsync("feeds/quota/api/v2/package"));
        await SetQuotaAndUsageAsync(feed.Id, quotaMiB: 1, usedBytes: Mib);

        using (var push = await PushResponseAsync("feeds/quota/api/v2/package"))
        {
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, push.StatusCode);
            Assert.Contains("storage quota of 1 MiB", push.ReasonPhrase);
        }

        using var delete = await _client.DeleteAsync("feeds/quota/api/v2/package/TestData/1.2.3");
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
    }

    [Fact]
    public async Task OtherFeedsAreNotLimited()
    {
        var feed = await _app.CreateFeedAsync("quota");
        await _app.CreateFeedAsync("other");
        Assert.Equal(HttpStatusCode.Created, await PushAsync("feeds/quota/api/v2/package"));
        await SetQuotaAndUsageAsync(feed.Id, quotaMiB: 1, usedBytes: Mib);

        Assert.Equal(HttpStatusCode.Created, await PushAsync("feeds/other/api/v2/package"));
    }

    private async Task SetQuotaAndUsageAsync(Guid feedId, uint quotaMiB, long usedBytes)
    {
        using var scope = _app.Services.CreateScope();
        var feeds = scope.ServiceProvider.GetRequiredService<IFeedService>();
        var feed = (await feeds.GetAllFeedsAsync(CancellationToken.None)).Single(f => f.Id == feedId);
        feed.StorageQuotaMiB = quotaMiB;
        await feeds.UpdateFeedAsync(feed, CancellationToken.None);

        var context = scope.ServiceProvider.GetRequiredService<IContext>();
        await context.Packages
            .Where(p => p.FeedId == feedId)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.Size, usedBytes));
    }

    private async Task<HttpStatusCode> PushAsync(string path)
    {
        using var response = await PushResponseAsync(path);
        return response.StatusCode;
    }

    private async Task<HttpResponseMessage> PushResponseAsync(string path)
    {
        using var content = new MultipartFormDataContent();
        content.Add(new StreamContent(TestResources.GetResourceStream(TestResources.Package)), "package", "package.nupkg");

        return await _client.PutAsync(path, content);
    }

    public void Dispose()
    {
        _client.Dispose();
        _app.Dispose();
    }
}
