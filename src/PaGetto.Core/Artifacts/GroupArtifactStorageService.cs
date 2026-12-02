using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using PaGetto.Core.Feeds;

namespace PaGetto.Core.Artifacts;

/// <summary>
/// Stores the content of a group feed's packages where its members do: content is read from the
/// member that serves the version, and stored in the member a change goes to (see
/// <see cref="FeedGroupRouter"/>). Other feeds are passed through.
/// </summary>
public class GroupArtifactStorageService : IArtifactStorageService
{
    private readonly ArtifactStorageService _storage;
    private readonly FeedGroupRouter _groups;

    public GroupArtifactStorageService(ArtifactStorageService storage, FeedGroupRouter groups)
    {
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
        _groups = groups ?? throw new ArgumentNullException(nameof(groups));
    }

    public async Task SaveAsync(string feedSlug, string name, string version, Stream archive, Stream readme, CancellationToken cancellationToken)
    {
        var slug = await GetTargetSlugAsync(feedSlug, name, version, cancellationToken);
        await _storage.SaveAsync(slug, name, version, archive, readme, cancellationToken);
    }

    public async Task SaveReadmeAsync(string feedSlug, string name, string version, Stream readme, CancellationToken cancellationToken)
    {
        var slug = await GetTargetSlugAsync(feedSlug, name, version, cancellationToken);
        await _storage.SaveReadmeAsync(slug, name, version, readme, cancellationToken);
    }

    public async Task<Stream> GetArchiveStreamAsync(string feedSlug, string name, string version, CancellationToken cancellationToken)
    {
        var slug = await GetOwnerSlugOrNullAsync(feedSlug, name, version, cancellationToken);
        return slug == null ? null : await _storage.GetArchiveStreamAsync(slug, name, version, cancellationToken);
    }

    public async Task<Stream> GetReadmeStreamAsync(string feedSlug, string name, string version, CancellationToken cancellationToken)
    {
        var slug = await GetOwnerSlugOrNullAsync(feedSlug, name, version, cancellationToken);
        return slug == null ? null : await _storage.GetReadmeStreamAsync(slug, name, version, cancellationToken);
    }

    public async Task DeleteAsync(string feedSlug, string name, string version, CancellationToken cancellationToken)
    {
        var slug = await GetTargetSlugAsync(feedSlug, name, version, cancellationToken);
        await _storage.DeleteAsync(slug, name, version, cancellationToken);
    }

    public async Task SaveFileAsync(string feedSlug, string name, string version, string fileName, Stream content, CancellationToken cancellationToken)
    {
        var slug = await GetTargetSlugAsync(feedSlug, name, version, cancellationToken);
        await _storage.SaveFileAsync(slug, name, version, fileName, content, cancellationToken);
    }

    public async Task<Stream> GetFileStreamAsync(string feedSlug, string name, string version, string fileName, CancellationToken cancellationToken)
    {
        var slug = await GetOwnerSlugOrNullAsync(feedSlug, name, version, cancellationToken);
        return slug == null ? null : await _storage.GetFileStreamAsync(slug, name, version, fileName, cancellationToken);
    }

    public async Task DeleteFileAsync(string feedSlug, string name, string version, string fileName, CancellationToken cancellationToken)
    {
        var slug = await GetTargetSlugAsync(feedSlug, name, version, cancellationToken);
        await _storage.DeleteFileAsync(slug, name, version, fileName, cancellationToken);
    }

    /// <summary>
    /// The slug to read a version's content from: the member that serves it, or null when no
    /// member does. Any feed other than the group the request reads is itself.
    /// </summary>
    private async Task<string> GetOwnerSlugOrNullAsync(string feedSlug, string name, string version, CancellationToken cancellationToken)
    {
        if (_groups.GetMembersOrNull(feedSlug) is not { } members)
        {
            return feedSlug;
        }

        return (await _groups.FindArtifactOwnerAsync(members, name, version, cancellationToken))?.Slug;
    }

    private async Task<string> GetTargetSlugAsync(string feedSlug, string name, string version, CancellationToken cancellationToken)
    {
        if (_groups.GetMembersOrNull(feedSlug) is not { } members)
        {
            return feedSlug;
        }

        return (await _groups.FindArtifactTargetAsync(members, name, version, cancellationToken))?.Slug ?? feedSlug;
    }
}
