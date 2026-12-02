using System.Collections.Generic;
using PaGetto.Core.Entities;

namespace PaGetto.Core.Feeds;

public interface IFeedContext
{
    Feed CurrentFeed { get; }
    bool IsDefaultRoute { get; }

    /// <summary>
    /// The members of <see cref="CurrentFeed"/>, when it is a group feed, that the caller may read,
    /// in the group's order. Empty for other feeds.
    /// </summary>
    IReadOnlyList<Feed> GroupMembers { get; }

    /// <summary>
    /// The member whose mirrors a group feed uses, and in which the versions it fetches from them
    /// are stored: the group's first member that has enabled mirrors, when the caller may read it.
    /// Null when there is none, or for other feeds.
    /// </summary>
    Feed GroupMirrorMember { get; }
}
