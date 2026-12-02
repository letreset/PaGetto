using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using PaGetto.Core.Entities;

namespace PaGetto.Core.Feeds;

public interface IFeedService
{
    Task<Feed> GetDefaultFeedAsync(CancellationToken cancellationToken);
    Task<Feed> GetFeedByIdAsync(Guid feedId, CancellationToken cancellationToken);
    Task<Feed> GetFeedBySlugAsync(string slug, CancellationToken cancellationToken);
    Task<List<Feed>> GetAllFeedsAsync(CancellationToken cancellationToken);
    Task<Feed> CreateFeedAsync(Feed feed, CancellationToken cancellationToken);
    Task<Feed> UpdateFeedAsync(Feed feed, CancellationToken cancellationToken);
    Task<bool> DeleteFeedAsync(Guid feedId, CancellationToken cancellationToken);
    Task ReorderFeedsAsync(IReadOnlyList<Guid> orderedFeedIds, CancellationToken cancellationToken);
    Task EnsureDefaultFeedExistsAsync(CancellationToken cancellationToken);

    /// <summary>
    /// The members of a group feed, in the group's order, each with its mirrors.
    /// </summary>
    Task<List<Feed>> GetGroupMembersAsync(Feed group, CancellationToken cancellationToken);

    /// <summary>
    /// Replaces the members and the push target of a group feed.
    /// </summary>
    /// <param name="group">The group feed, as read from this service.</param>
    /// <param name="memberIds">The members, in order: feeds of the group's type that are not groups.</param>
    /// <param name="pushTargetId">The member that receives what is pushed to the group, or null for none.</param>
    /// <param name="cancellationToken">A token to cancel the task.</param>
    /// <exception cref="ArgumentException">A member or the push target is not allowed.</exception>
    Task SetGroupMembersAsync(Feed group, IReadOnlyList<Guid> memberIds, Guid? pushTargetId, CancellationToken cancellationToken);
}
