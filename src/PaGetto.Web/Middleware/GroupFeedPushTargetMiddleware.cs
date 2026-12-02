using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using PaGetto.Core.Feeds;

namespace PaGetto.Web.Middleware;

/// <summary>
/// Sends a request that may change a group feed (any method but GET and HEAD, unless the endpoint
/// is a <see cref="GroupFeedReadAttribute"/>) to the group's push target, so a publish, unlist or
/// delete through the group URL acts on that member, with its permissions and settings. A group
/// without a push target is left in place, and refuses the change as a read-only feed. Runs after
/// routing, which finds the endpoint, and before authorization, which checks the target.
/// </summary>
public class GroupFeedPushTargetMiddleware
{
    private readonly RequestDelegate _next;

    public GroupFeedPushTargetMiddleware(RequestDelegate next)
    {
        _next = next ?? throw new ArgumentNullException(nameof(next));
    }

    public async Task InvokeAsync(HttpContext context, FeedContext feedContext, IFeedService feedService)
    {
        var group = feedContext.CurrentFeed;
        if (group is { IsGroup: true, PushTargetFeedId: { } targetId } && IsChange(context))
        {
            var target = await feedService.GetFeedByIdAsync(targetId, context.RequestAborted);
            if (target is { IsGroup: false } && target.Type == group.Type)
            {
                feedContext.Set(target, feedContext.IsDefaultRoute);
            }
        }

        await _next(context);
    }

    private static bool IsChange(HttpContext context)
    {
        var method = context.Request.Method;
        if (HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method))
        {
            return false;
        }

        return context.GetEndpoint()?.Metadata.GetMetadata<GroupFeedReadAttribute>() == null;
    }
}
