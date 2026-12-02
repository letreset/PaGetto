using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using PaGetto.Core.Authentication;
using PaGetto.Core.Configuration;
using PaGetto.Core.Entities;
using PaGetto.Core.Feeds;
using PaGetto.Web.Middleware;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

namespace PaGetto.Web.Tests.Middleware;

public class FeedResolutionMiddlewareFacts
{
    public class InvokeAsync
    {
        private readonly Mock<IFeedService> _feeds = new();
        private readonly Mock<IPermissionService> _permissions = new();
        private readonly FeedContext _feedContext = new();
        private readonly PaGettoOptions _options = new() { Authentication = new NugetAuthenticationOptions { Mode = AuthenticationMode.Local } };
        private bool _nextCalled;

        private Task<HttpContext> RunAsync(string path)
        {
            return RunAsync(new DefaultHttpContext(), path);
        }

        private async Task<HttpContext> RunAsync(HttpContext context, string path)
        {
            context.Request.Path = path;
            var middleware = new FeedResolutionMiddleware(_ =>
            {
                _nextCalled = true;
                return Task.CompletedTask;
            });

            var options = new Mock<IOptionsSnapshot<PaGettoOptions>>();
            options.Setup(o => o.Value).Returns(_options);

            await middleware.InvokeAsync(context, _feeds.Object, _feedContext, _permissions.Object, options.Object);
            return context;
        }

        [Theory]
        [InlineData("/feeds")]
        [InlineData("/feeds/")]
        public async Task PathWithoutSlugReturns404(string path)
        {
            var context = await RunAsync(path);

            Assert.Equal(404, context.Response.StatusCode);
            Assert.False(_nextCalled);
            _feeds.Verify(f => f.GetFeedBySlugAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task KnownSlugMovesTheSlugIntoPathBase()
        {
            var feed = new Feed { Slug = "dev" };
            _feeds.Setup(f => f.GetFeedBySlugAsync("dev", It.IsAny<CancellationToken>())).ReturnsAsync(feed);

            var context = await RunAsync("/feeds/dev/v3/index.json");

            Assert.True(_nextCalled);
            Assert.Equal("/feeds/dev", context.Request.PathBase);
            Assert.Equal("/v3/index.json", context.Request.Path);
            Assert.Same(feed, _feedContext.CurrentFeed);
            Assert.False(_feedContext.IsDefaultRoute);
        }

        [Fact]
        public async Task UnknownSlugForSignedInCallerReturns404()
        {
            var context = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "bob")], "Test")),
            };

            await RunAsync(context, "/feeds/nope/v3/search");

            Assert.Equal(404, context.Response.StatusCode);
            Assert.False(_nextCalled);
        }

        [Fact]
        public async Task UnknownSlugForAnonymousCallerContinuesWithStandInFeed()
        {
            var context = await RunAsync("/feeds/nope/v3/search");

            Assert.True(_nextCalled);
            Assert.Equal("/feeds/nope", context.Request.PathBase);
            Assert.Equal("/v3/search", context.Request.Path);
            Assert.Equal("nope", _feedContext.CurrentFeed.Slug);
            Assert.NotEqual(Feed.DefaultId, _feedContext.CurrentFeed.Id);
        }

        [Fact]
        public async Task GroupReadsOnlyTheMembersTheCallerMayPull()
        {
            var userId = Guid.NewGuid();
            var group = new Feed { Id = Guid.NewGuid(), Slug = "all", IsGroup = true };
            var open = new Feed { Id = Guid.NewGuid(), Slug = "open" };
            var closed = new Feed { Id = Guid.NewGuid(), Slug = "closed", Mirrors = [new FeedMirror { Enabled = true, PackageSource = "https://api.nuget.org/v3/index.json" }] };
            var mirrored = new Feed { Id = Guid.NewGuid(), Slug = "mirrored", Mirrors = [new FeedMirror { Enabled = true, PackageSource = "https://api.nuget.org/v3/index.json" }] };
            _feeds.Setup(f => f.GetFeedBySlugAsync("all", It.IsAny<CancellationToken>())).ReturnsAsync(group);
            _feeds.Setup(f => f.GetGroupMembersAsync(group, It.IsAny<CancellationToken>())).ReturnsAsync(new List<Feed> { open, closed, mirrored });
            _permissions.Setup(p => p.CanPullAsync(userId, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((Guid _, Guid feedId, CancellationToken _) => feedId != closed.Id);

            var context = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId.ToString())], "Test")),
            };
            await RunAsync(context, "/feeds/all/v3/index.json");

            Assert.True(_nextCalled);
            Assert.Same(group, _feedContext.CurrentFeed);
            Assert.Equal([open, mirrored], _feedContext.GroupMembers);

            // The mirrors are the first mirrored member's; the caller can't pull it, so there are none.
            Assert.Null(_feedContext.GroupMirrorMember);
        }

        [Fact]
        public async Task GroupUsesTheMirrorsOfTheFirstMemberThatHasAny()
        {
            var group = new Feed { Id = Guid.NewGuid(), Slug = "all", IsGroup = true };
            var plain = new Feed { Id = Guid.NewGuid(), Slug = "plain" };
            var disabled = new Feed { Id = Guid.NewGuid(), Slug = "disabled", Mirrors = [new FeedMirror { Enabled = false, PackageSource = "https://a.example" }] };
            var mirrored = new Feed { Id = Guid.NewGuid(), Slug = "mirrored", Mirrors = [new FeedMirror { Enabled = true, PackageSource = "https://b.example" }] };
            _options.Authentication.Mode = AuthenticationMode.Legacy;
            _feeds.Setup(f => f.GetFeedBySlugAsync("all", It.IsAny<CancellationToken>())).ReturnsAsync(group);
            _feeds.Setup(f => f.GetGroupMembersAsync(group, It.IsAny<CancellationToken>())).ReturnsAsync(new List<Feed> { plain, disabled, mirrored });

            await RunAsync("/feeds/all/v3/index.json");

            Assert.Equal([plain, disabled, mirrored], _feedContext.GroupMembers);
            Assert.Same(mirrored, _feedContext.GroupMirrorMember);
        }

        [Fact]
        public async Task OtherPathsUseTheDefaultFeed()
        {
            var feed = new Feed { Slug = Feed.DefaultSlug };
            _feeds.Setup(f => f.GetDefaultFeedAsync(It.IsAny<CancellationToken>())).ReturnsAsync(feed);

            await RunAsync("/v3/index.json");

            Assert.True(_nextCalled);
            Assert.Same(feed, _feedContext.CurrentFeed);
            Assert.True(_feedContext.IsDefaultRoute);
        }
    }
}
