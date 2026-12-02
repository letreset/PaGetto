using System;

namespace PaGetto.Web;

/// <summary>
/// Marks an action that answers a request other than GET or HEAD without changing the feed, such
/// as a search sent as a POST. On a group feed it reads the members like a GET does, rather than
/// going to the group's push target (see <see cref="Middleware.GroupFeedPushTargetMiddleware"/>).
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class GroupFeedReadAttribute : Attribute
{
}
