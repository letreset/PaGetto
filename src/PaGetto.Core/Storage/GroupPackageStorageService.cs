using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using NuGet.Versioning;
using PaGetto.Core.Entities;
using PaGetto.Core.Feeds;

namespace PaGetto.Core.Storage;

/// <summary>
/// Stores the content of a group feed's NuGet packages where its members do: content is read from
/// the member that serves the version, and stored in the member a change goes to (see
/// <see cref="FeedGroupRouter"/>). Other feeds are passed through.
/// </summary>
public class GroupPackageStorageService : IPackageStorageService
{
    private readonly PackageStorageService _storage;
    private readonly FeedGroupRouter _groups;

    public GroupPackageStorageService(PackageStorageService storage, FeedGroupRouter groups)
    {
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
        _groups = groups ?? throw new ArgumentNullException(nameof(groups));
    }

    public async Task SavePackageContentAsync(
        string feedSlug,
        Package package,
        Stream packageStream,
        Stream nuspecStream,
        Stream readmeStream,
        Stream iconStream,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(package);

        var slug = await GetTargetSlugAsync(feedSlug, package.Id, package.Version, cancellationToken);
        await _storage.SavePackageContentAsync(slug, package, packageStream, nuspecStream, readmeStream, iconStream, cancellationToken);
    }

    public async Task<Stream> GetPackageStreamAsync(string feedSlug, string id, NuGetVersion version, CancellationToken cancellationToken)
    {
        var slug = await GetOwnerSlugOrNullAsync(feedSlug, id, version, cancellationToken);
        return slug == null ? null : await _storage.GetPackageStreamAsync(slug, id, version, cancellationToken);
    }

    public async Task<Stream> GetNuspecStreamAsync(string feedSlug, string id, NuGetVersion version, CancellationToken cancellationToken)
    {
        var slug = await GetOwnerSlugOrNullAsync(feedSlug, id, version, cancellationToken);
        return slug == null ? null : await _storage.GetNuspecStreamAsync(slug, id, version, cancellationToken);
    }

    public async Task<Stream> GetReadmeStreamAsync(string feedSlug, string id, NuGetVersion version, CancellationToken cancellationToken)
    {
        var slug = await GetOwnerSlugOrNullAsync(feedSlug, id, version, cancellationToken);
        return slug == null ? null : await _storage.GetReadmeStreamAsync(slug, id, version, cancellationToken);
    }

    public async Task<Stream> GetIconStreamAsync(string feedSlug, string id, NuGetVersion version, CancellationToken cancellationToken)
    {
        var slug = await GetOwnerSlugOrNullAsync(feedSlug, id, version, cancellationToken);
        return slug == null ? null : await _storage.GetIconStreamAsync(slug, id, version, cancellationToken);
    }

    public async Task DeleteAsync(string feedSlug, string id, NuGetVersion version, CancellationToken cancellationToken)
    {
        var slug = await GetTargetSlugAsync(feedSlug, id, version, cancellationToken);
        await _storage.DeleteAsync(slug, id, version, cancellationToken);
    }

    private async Task<string> GetOwnerSlugOrNullAsync(string feedSlug, string id, NuGetVersion version, CancellationToken cancellationToken)
    {
        if (_groups.GetMembersOrNull(feedSlug) is not { } members)
        {
            return feedSlug;
        }

        return (await _groups.FindPackageOwnerAsync(members, id, version, cancellationToken))?.Slug;
    }

    private async Task<string> GetTargetSlugAsync(string feedSlug, string id, NuGetVersion version, CancellationToken cancellationToken)
    {
        if (_groups.GetMembersOrNull(feedSlug) is not { } members)
        {
            return feedSlug;
        }

        return (await _groups.FindPackageTargetAsync(members, id, version, cancellationToken))?.Slug ?? feedSlug;
    }
}
