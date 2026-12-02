using System;

namespace PaGetto.Core.Entities;

/// <summary>
/// A feed that a group feed (<see cref="Feed.IsGroup"/>) serves. A group reads its members in
/// <see cref="SortOrder"/> order; a member is a feed of the group's type that is not a group itself.
/// </summary>
public class FeedGroupMember
{
    public int Id { get; set; }
    public Guid GroupFeedId { get; set; }
    public Guid MemberFeedId { get; set; }
    public int SortOrder { get; set; }

    public Feed GroupFeed { get; set; }
    public Feed MemberFeed { get; set; }
}
