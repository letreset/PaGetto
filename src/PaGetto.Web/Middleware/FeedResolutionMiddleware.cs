using System;
using System.Linq;
using System.Threading.Tasks;
using PaGetto.Core.Authentication;
using PaGetto.Core.Configuration;
using PaGetto.Core.Entities;
using PaGetto.Core.Feeds;
using PaGetto.Web.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace PaGetto.Web.Middleware;

public class FeedResolutionMiddleware
{
    private const string RootPathBaseItemKey = "PaGetto.RootPathBase";

    private readonly RequestDelegate _next;

    public FeedResolutionMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(
        HttpContext context,
        IFeedService feedService,
        FeedContext feedContext,
        IPermissionService permissionService,
        IOptionsSnapshot<PaGettoOptions> options)
    {
        var cancellationToken = context.RequestAborted;

        if (context.Request.Path.StartsWithSegments("/feeds", out var remaining))
        {
            // Extract the slug from the next path segment
            var remainingStr = remaining.Value ?? string.Empty;
            if (remainingStr.Length <= 1)
            {
                // "/feeds" or "/feeds/": there is no slug to resolve.
                context.Response.StatusCode = 404;
                return;
            }

            var slugEnd = remainingStr.IndexOf('/', 1);
            string slug;
            string afterSlug;

            if (slugEnd < 0)
            {
                // Path is exactly /feeds/{slug} with no trailing path
                slug = remainingStr.TrimStart('/');
                afterSlug = "/";
            }
            else
            {
                slug = remainingStr[1..slugEnd];
                afterSlug = remainingStr[slugEnd..];
            }

            var feed = await feedService.GetFeedBySlugAsync(slug, cancellationToken);
            if (feed == null)
            {
                if (slug.Length == 0 || context.User.Identity?.IsAuthenticated == true)
                {
                    context.Response.StatusCode = 404;
                    return;
                }

                // A 404 here would tell an anonymous caller that the slug doesn't exist, while an
                // existing feed asks for credentials. Continue with a stand-in feed instead, so the
                // request gets the same challenge or sign-in prompt as a protected feed.
                feed = new Feed { Id = Guid.NewGuid(), Slug = slug, Name = slug };
            }

            context.Items[RootPathBaseItemKey] = context.Request.PathBase;
            context.Request.PathBase = context.Request.PathBase.Add($"/feeds/{slug}");
            context.Request.Path = afterSlug;
            feedContext.Set(feed, isDefaultRoute: false);

            if (feed.IsGroup)
            {
                await SetGroupMembersAsync(context, feed, feedService, feedContext, permissionService, options.Value);
            }
        }
        else
        {
            var defaultFeed = await feedService.GetDefaultFeedAsync(cancellationToken);
            feedContext.Set(defaultFeed, isDefaultRoute: true);
        }

        await _next(context);
    }

    /// <summary>
    /// Sets the members a request to a group feed reads: those the caller may pull.
    /// </summary>
    private static async Task SetGroupMembersAsync(
        HttpContext context,
        Feed group,
        IFeedService feedService,
        FeedContext feedContext,
        IPermissionService permissionService,
        PaGettoOptions options)
    {
        var members = await feedService.GetGroupMembersAsync(group, context.RequestAborted);
        var authMode = options.Authentication?.Mode ?? AuthenticationMode.Legacy;
        var readable = await FeedAccessGuard.FilterAccessibleFeedsAsync(context, members, permissionService, authMode, context.RequestAborted);

        // The mirrors are those of the first member that has any, so they don't depend on the
        // caller; a caller who can't pull that member gets none.
        var mirrorMember = members.FirstOrDefault(m => m.Mirrors.Any(r => r.Enabled && !string.IsNullOrEmpty(r.PackageSource)));
        feedContext.SetGroupMembers(readable, mirrorMember != null && readable.Contains(mirrorMember) ? mirrorMember : null);
    }

    /// <summary>
    /// The application's base path (the configured PathBase), without the /feeds/{slug}
    /// segment this middleware appends to <see cref="HttpRequest.PathBase"/> on feed routes.
    /// </summary>
    public static PathString GetRootPathBase(HttpContext context)
    {
        return context.Items.TryGetValue(RootPathBaseItemKey, out var value) && value is PathString rootPathBase
            ? rootPathBase
            : context.Request.PathBase;
    }
}
