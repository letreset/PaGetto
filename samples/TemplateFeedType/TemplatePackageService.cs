using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using PaGetto.Core;
using PaGetto.Core.Artifacts;
using PaGetto.Core.Entities;
using PaGetto.Core.Extensions;
using PaGetto.Core.Feeds;

namespace TemplateFeedType;

/// <summary>
/// Stores and reads templates with the services every feed type shares.
/// </summary>
public class TemplatePackageService
{
    private readonly IArtifactDatabase _artifacts;
    private readonly IArtifactStorageService _storage;
    private readonly IFeedSettingsResolver _feedSettings;
    private readonly SystemTime _time;

    public TemplatePackageService(IArtifactDatabase artifacts, IArtifactStorageService storage, IFeedSettingsResolver feedSettings, SystemTime time)
    {
        _artifacts = artifacts;
        _storage = storage;
        _feedSettings = feedSettings;
        _time = time;
    }

    /// <summary>
    /// The listed versions of every template, by name.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> GetIndexAsync(Feed feed, CancellationToken cancellationToken)
    {
        var versions = await _artifacts.FindAllVersionsAsync(feed.Id, cancellationToken);

        return versions
            .Where(v => v.Listed)
            .GroupBy(v => v.Artifact.Name)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyList<string>)ArtifactVersionOrder.SortDescending(feed.Type, g).Select(v => v.Version).ToList());
    }

    /// <returns>The archive, or null if the feed doesn't have the version.</returns>
    public async Task<Stream> DownloadOrNullAsync(Feed feed, string name, string version, CancellationToken cancellationToken)
    {
        name = ArtifactNames.GetStoredName(feed.Type, name);
        var stored = await _artifacts.FindVersionOrNullAsync(feed.Id, name, version, cancellationToken);
        if (stored == null)
        {
            return null;
        }

        await _artifacts.AddDownloadAsync(feed.Id, name, stored.Version, cancellationToken);
        return await _storage.GetArchiveStreamAsync(feed.Slug, name, stored.Version, cancellationToken);
    }

    /// <returns>False if the version exists and the feed doesn't allow replacing it.</returns>
    /// <exception cref="InvalidDataException">The archive is not a valid template.</exception>
    /// <exception cref="ArtifactFileTooLargeException">The archive is larger than the feed allows.</exception>
    public async Task<bool> UploadAsync(Feed feed, string name, string version, Stream archive, CancellationToken cancellationToken)
    {
        using var content = await ArtifactFileContent.ReadAsync(archive, _feedSettings.GetMaxPackageSizeBytes(feed), cancellationToken);

        var manifest = TemplateManifest.Read(content.Stream);
        if (manifest.Name != name || manifest.Version != version)
        {
            throw new InvalidDataException($"The archive is {manifest.Name} {manifest.Version}, not {name} {version}.");
        }

        var storedName = ArtifactNames.GetStoredName(feed.Type, name);
        if (await _artifacts.FindVersionOrNullAsync(feed.Id, storedName, version, cancellationToken) != null)
        {
            if (!_feedSettings.CanOverwrite(feed, isPrerelease: false))
            {
                return false;
            }

            await ArtifactPublisher.RemoveAsync(_artifacts, _storage, feed, storedName, version, cancellationToken);
        }

        var row = new ArtifactVersion
        {
            Version = version,
            Listed = true,
            Description = manifest.Description,
            MetadataJson = JsonSerializer.Serialize(manifest, JsonSerializerOptions.Web),
            ContentHash = content.Sha256,
            Size = content.Size,
            Published = _time.UtcNow,
        };

        return await ArtifactPublisher.AddAsync(_artifacts, _storage, feed, storedName, row, content.Stream, readme: null, cancellationToken) == ArtifactAddResult.Success;
    }
}
