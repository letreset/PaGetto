using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using PaGetto.Core.Entities;
using PaGetto.Core.Feeds;
using PaGetto.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace PaGetto.Tests;

/// <summary>
/// Creating a group feed on Admin &gt; Feeds and choosing its members on its settings page.
/// </summary>
public class WebUiGroupFeedTests : IDisposable
{
    private const string Password = "LocalPassword123!";

    private readonly PaGettoApplication _app;

    public WebUiGroupFeedTests(ITestOutputHelper output)
    {
        _app = new PaGettoApplication(output, null, dict =>
        {
            dict["Authentication:Mode"] = "Local";
        });
    }

    [Fact]
    public async Task CreatedGroupOpensItsSettingsWhereItsMembersAreSaved()
    {
        var first = await _app.CreateFeedAsync("first");
        var second = await _app.CreateFeedAsync("second");
        await WebUiSession.SeedLocalUserAsync(_app, "admin", Password, isAdmin: true);
        using var admin = await WebUiSession.SignInAsync(_app, "admin", Password);

        using (var create = await admin.PostFormAsync("/Admin/Feeds", "Create", new Dictionary<string, string>
        {
            { "NewSlug", "all" },
            { "NewName", "All packages" },
            { "NewType", nameof(FeedType.NuGet) },
            { "NewIsGroup", "true" },
        }))
        {
            Assert.Equal(HttpStatusCode.Redirect, create.StatusCode);
            Assert.Equal("/admin/feeds/all/settings", create.Headers.Location?.OriginalString, ignoreCase: true);
        }

        var page = await admin.GetStringAsync("/Admin/Feeds/all/Settings");
        Assert.Contains("id=\"members\"", page);
        Assert.DoesNotContain("id=\"mirrors\"", page);

        using (var save = await admin.PostFormAsync("/Admin/Feeds/all/Settings", null, new Dictionary<string, string>
        {
            { "Name", "All packages" },
            { "GroupMemberIds[0]", second.Id.ToString() },
            { "GroupMemberIds[1]", first.Id.ToString() },
            { "PushTargetFeedId", first.Id.ToString() },
        }))
        {
            Assert.Contains("Settings saved.", await save.Content.ReadAsStringAsync());
        }

        using var scope = _app.Services.CreateScope();
        var feeds = scope.ServiceProvider.GetRequiredService<IFeedService>();
        var group = await feeds.GetFeedBySlugAsync("all", CancellationToken.None);
        Assert.True(group.IsGroup);
        Assert.Equal(first.Id, group.PushTargetFeedId);
        Assert.Equal([second.Id, first.Id], (await feeds.GetGroupMembersAsync(group, CancellationToken.None)).Select(f => f.Id));
    }

    [Fact]
    public async Task PushTargetOutsideTheMembersIsRefused()
    {
        var first = await _app.CreateFeedAsync("first");
        var second = await _app.CreateFeedAsync("second");
        using (var scope = _app.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IFeedService>().CreateFeedAsync(
                new Feed { Slug = "all", Name = "all", IsGroup = true }, CancellationToken.None);
        }

        await WebUiSession.SeedLocalUserAsync(_app, "admin", Password, isAdmin: true);
        using var admin = await WebUiSession.SignInAsync(_app, "admin", Password);

        using var save = await admin.PostFormAsync("/Admin/Feeds/all/Settings", null, new Dictionary<string, string>
        {
            { "Name", "all" },
            { "GroupMemberIds[0]", first.Id.ToString() },
            { "PushTargetFeedId", second.Id.ToString() },
        });

        Assert.Contains("The push target must be a member of the group.", await save.Content.ReadAsStringAsync());
    }

    public void Dispose()
    {
        _app.Dispose();
    }
}
