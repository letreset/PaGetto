using System;
using System.Collections.Generic;
using PaGetto.Core.Entities;

namespace PaGetto.Core.Feeds;

public class FeedContext : IFeedContext
{
    public Feed CurrentFeed { get; private set; }
    public bool IsDefaultRoute { get; private set; }
    public IReadOnlyList<Feed> GroupMembers { get; private set; } = [];
    public Feed GroupMirrorMember { get; private set; }

    public void Set(Feed feed, bool isDefaultRoute)
    {
        CurrentFeed = feed;
        IsDefaultRoute = isDefaultRoute;
        GroupMembers = [];
        GroupMirrorMember = null;
    }

    /// <summary>
    /// Sets what the current request reads through the current feed, a group feed.
    /// </summary>
    public void SetGroupMembers(IReadOnlyList<Feed> members, Feed mirrorMember)
    {
        ArgumentNullException.ThrowIfNull(members);

        GroupMembers = members;
        GroupMirrorMember = mirrorMember;
    }
}
