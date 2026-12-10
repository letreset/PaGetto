using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using PaGetto.Core.Artifacts;
using PaGetto.Core.Cargo;
using PaGetto.Core.Configuration;
using PaGetto.Core.Entities;
using PaGetto.Core.Extensions;
using PaGetto.Core.Feeds;
using PaGetto.Core.Upstream;

namespace PaGetto.Core.Terraform;

public partial class TerraformRegistryService : ITerraformRegistryService
{
    private const long BytesPerMiB = 1024L * 1024;

    // The most read of a checksums file, a signature or a registry manifest.
    private const long MaxSmallFileBytes = BytesPerMiB;

    private const string ShaSumsSuffix = "_SHA256SUMS";
    private const string SignatureSuffix = "_SHA256SUMS.sig";
    private const string RegistryManifestSuffix = "_manifest.json";

    private readonly IArtifactDatabase _artifacts;
    private readonly IArtifactStorageService _storage;
    private readonly TerraformUpstreamClient _upstream;
    private readonly PackageMirrorLock _mirrorLock;
    private readonly IFeedSettingsResolver _feedSettings;
    private readonly SystemTime _time;
    private readonly ILogger<TerraformRegistryService> _logger;

    public TerraformRegistryService(
        IArtifactDatabase artifacts,
        IArtifactStorageService storage,
        TerraformUpstreamClient upstream,
        PackageMirrorLock mirrorLock,
        IFeedSettingsResolver feedSettings,
        SystemTime time,
        ILogger<TerraformRegistryService> logger)
    {
        _artifacts = artifacts ?? throw new ArgumentNullException(nameof(artifacts));
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
        _upstream = upstream ?? throw new ArgumentNullException(nameof(upstream));
        _mirrorLock = mirrorLock ?? throw new ArgumentNullException(nameof(mirrorLock));
        _feedSettings = feedSettings ?? throw new ArgumentNullException(nameof(feedSettings));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<IReadOnlyList<string>> ListModuleVersionsOrNullAsync(
        Feed feed, string @namespace, string name, string system, CancellationToken cancellationToken)
    {
        if (!IsValidModule(@namespace, name, system))
        {
            return null;
        }

        var local = await _artifacts.FindVersionsAsync(feed.Id, TerraformNames.GetModuleName(@namespace, name, system), cancellationToken);
        var upstream = IsPublished(local)
            ? []
            : await _upstream.ListModuleVersionsAsync(feed, @namespace, name, system, cancellationToken);

        if (local.Count == 0 && upstream.Count == 0)
        {
            return null;
        }

        return MergeVersions(local, upstream).Select(v => v.Version).ToList();
    }

    public async Task<TerraformModuleDownload> GetModuleDownloadOrNullAsync(
        Feed feed, string @namespace, string name, string system, string version, CancellationToken cancellationToken)
    {
        if (!IsValidModule(@namespace, name, system) || !TerraformNames.IsValidVersion(version))
        {
            return null;
        }

        var storedName = TerraformNames.GetModuleName(@namespace, name, system);
        var local = await _artifacts.FindVersionsAsync(feed.Id, storedName, cancellationToken);
        var stored = FindVersion(local, version);
        if (stored != null)
        {
            return new TerraformModuleDownload { Release = ToRelease(stored) };
        }

        if (IsPublished(local))
        {
            return null;
        }

        var listed = (await _upstream.ListModuleVersionsAsync(feed, @namespace, name, system, cancellationToken))
            .FirstOrDefault(v => string.Equals(v.Version, version, StringComparison.OrdinalIgnoreCase));
        if (listed == null)
        {
            return null;
        }

        return await MirrorModuleAsync(feed, @namespace, name, system, listed, cancellationToken);
    }

    public async Task<TerraformPublishResult> PublishModuleAsync(
        Feed feed, string @namespace, string name, string system, string version, Stream archive, long maxBytes, CancellationToken cancellationToken)
    {
        if (!IsValidModule(@namespace, name, system))
        {
            return Result(TerraformPublishStatus.InvalidRequest,
                $"{@namespace}/{name}/{system} is not a valid module address: the namespace and name are letters, digits, '-' and '_', " +
                "and the system (the provider the module is for, such as aws) is letters and digits.");
        }

        if (!TerraformNames.IsValidVersion(version))
        {
            return InvalidVersion(version);
        }

        ArtifactFileContent content;
        try
        {
            content = await ArtifactFileContent.ReadAsync(archive, maxBytes, cancellationToken);
        }
        catch (ArtifactFileTooLargeException)
        {
            return Result(TerraformPublishStatus.TooLarge, $"The archive is larger than the feed's limit of {maxBytes / BytesPerMiB} MiB.");
        }

        using (content)
        {
            string extension;
            string readme;
            try
            {
                (extension, readme) = await TerraformModuleArchiveReader.ReadAsync(content.Stream, requireConfiguration: true, cancellationToken);
            }
            catch (InvalidTerraformPackageException e)
            {
                LogInvalidPackage(e, feed.Slug);
                return Result(TerraformPublishStatus.InvalidPackage, e.Message);
            }

            var storedName = TerraformNames.GetModuleName(@namespace, name, system);
            if (!await MakeRoomAsync(feed, storedName, version, cancellationToken))
            {
                return AlreadyExists($"{@namespace}/{name}/{system}", version);
            }

            var manifest = new TerraformManifest
            {
                Kind = TerraformManifest.ModuleKind,
                Namespace = @namespace,
                Name = name,
                System = system,
                Version = version,
                File = $"{@namespace}-{name}-{system}-{version}{extension}",
            };

            var result = await StoreAsync(feed, storedName, manifest, content.Sha256, readme, [(manifest.File, content)], cachedFrom: null, cancellationToken);
            if (result == ArtifactAddResult.AlreadyExists)
            {
                return AlreadyExists(manifest.Address, version);
            }

            LogPublished(manifest.Address, version, feed.Slug);
        }

        return Result(TerraformPublishStatus.Success, null);
    }

    public async Task<IReadOnlyList<TerraformVersionInfo>> ListProviderVersionsOrNullAsync(
        Feed feed, string @namespace, string type, CancellationToken cancellationToken)
    {
        if (!IsValidProvider(@namespace, type))
        {
            return null;
        }

        var local = await _artifacts.FindVersionsAsync(feed.Id, TerraformNames.GetProviderName(@namespace, type), cancellationToken);
        var upstream = IsPublished(local)
            ? []
            : await _upstream.ListProviderVersionsAsync(feed, @namespace, type, cancellationToken);

        if (local.Count == 0 && upstream.Count == 0)
        {
            return null;
        }

        return MergeVersions(local, upstream);
    }

    public async Task<TerraformRelease> GetProviderReleaseOrNullAsync(
        Feed feed, string @namespace, string type, string version, CancellationToken cancellationToken)
    {
        if (!IsValidProvider(@namespace, type) || !TerraformNames.IsValidVersion(version))
        {
            return null;
        }

        var storedName = TerraformNames.GetProviderName(@namespace, type);
        var local = await _artifacts.FindVersionsAsync(feed.Id, storedName, cancellationToken);
        var stored = FindVersion(local, version);
        if (stored != null)
        {
            return ToRelease(stored);
        }

        if (IsPublished(local))
        {
            return null;
        }

        var listed = (await _upstream.ListProviderVersionsAsync(feed, @namespace, type, cancellationToken))
            .FirstOrDefault(v => string.Equals(v.Version, version, StringComparison.OrdinalIgnoreCase));
        if (listed == null)
        {
            return null;
        }

        return await MirrorProviderVersionAsync(feed, @namespace, type, listed, cancellationToken);
    }

    public async Task<TerraformPublishResult> PublishProviderAsync(
        Feed feed, string @namespace, string type, string version, IReadOnlyList<TerraformUploadedFile> files, string signingKey, CancellationToken cancellationToken)
    {
        if (!IsValidProvider(@namespace, type))
        {
            return Result(TerraformPublishStatus.InvalidRequest,
                $"{@namespace}/{type} is not a valid provider address: the namespace and type are letters, digits and single hyphens between them.");
        }

        if (!TerraformNames.IsValidVersion(version))
        {
            return InvalidVersion(version);
        }

        TerraformSigningKey key;
        IReadOnlyDictionary<string, string> sums;
        List<TerraformPlatform> platforms;
        List<string> protocols;
        TerraformUploadedFile shaSums;
        TerraformUploadedFile signature;
        try
        {
            key = TerraformSigningKey.Read(signingKey);

            shaSums = files.FirstOrDefault(f => f.FileName.EndsWith(ShaSumsSuffix, StringComparison.Ordinal))
                ?? throw new InvalidTerraformPackageException($"The checksums file (terraform-provider-{type}_{version}{ShaSumsSuffix}) is missing.");
            signature = files.FirstOrDefault(f => f.FileName.EndsWith(SignatureSuffix, StringComparison.Ordinal))
                ?? throw new InvalidTerraformPackageException($"The signature of the checksums file (terraform-provider-{type}_{version}{SignatureSuffix}) is missing.");
            var registryManifest = files.FirstOrDefault(f => f.FileName.EndsWith(RegistryManifestSuffix, StringComparison.Ordinal));

            sums = TerraformShaSums.Parse(await ReadTextAsync(shaSums.Content, cancellationToken));
            protocols = registryManifest == null ? [.. TerraformManifest.DefaultProtocols] : ReadProtocols(await ReadTextAsync(registryManifest.Content, cancellationToken));

            platforms = [];
            foreach (var file in files.Where(f => f != shaSums && f != signature && f != registryManifest))
            {
                if (!TerraformNames.TryParseProviderZipName(file.FileName, type, version, out var os, out var arch))
                {
                    throw new InvalidTerraformPackageException(
                        $"{file.FileName} is not a package of this version. Packages are named terraform-provider-{type}_{version}_{{os}}_{{arch}}.zip.");
                }

                if (!sums.TryGetValue(file.FileName, out var sum) || sum != file.Content.Sha256)
                {
                    throw new InvalidTerraformPackageException($"The checksums file has no line for {file.FileName} with its SHA-256 {file.Content.Sha256}.");
                }

                if (platforms.Any(p => p.Os == os && p.Arch == arch))
                {
                    throw new InvalidTerraformPackageException($"There are two packages for {os}_{arch}.");
                }

                platforms.Add(new TerraformPlatform { Os = os, Arch = arch, FileName = file.FileName, Shasum = sum });
            }

            if (platforms.Count == 0)
            {
                throw new InvalidTerraformPackageException($"The version has no packages (terraform-provider-{type}_{version}_{{os}}_{{arch}}.zip).");
            }
        }
        catch (InvalidTerraformPackageException e)
        {
            LogInvalidPackage(e, feed.Slug);
            return Result(TerraformPublishStatus.InvalidPackage, e.Message);
        }

        var storedName = TerraformNames.GetProviderName(@namespace, type);
        var manifest = new TerraformManifest
        {
            Kind = TerraformManifest.ProviderKind,
            Namespace = @namespace,
            Type = type,
            Version = version,
            Protocols = protocols,
            Platforms = platforms,
            SigningKeys = [key],
        };

        if (!await MakeRoomAsync(feed, storedName, version, cancellationToken))
        {
            return AlreadyExists(manifest.Address, version);
        }

        var stored = new List<(string, ArtifactFileContent)>
        {
            (TerraformNames.GetShaSumsName(type, version), shaSums.Content),
            (TerraformNames.GetShaSumsSignatureName(type, version), signature.Content),
        };
        stored.AddRange(platforms.Select(p => (p.FileName, files.First(f => f.FileName == p.FileName).Content)));

        var result = await StoreAsync(feed, storedName, manifest, shaSums.Content.Sha256, readme: null, stored, cachedFrom: null, cancellationToken);
        if (result == ArtifactAddResult.AlreadyExists)
        {
            return AlreadyExists(manifest.Address, version);
        }

        LogPublished(manifest.Address, version, feed.Slug);
        return Result(TerraformPublishStatus.Success, null);
    }

    public async Task<Stream> GetFileStreamOrNullAsync(Feed feed, string storedName, string version, string fileName, CancellationToken cancellationToken)
    {
        var file = await FindFileAsync(feed, storedName, version, fileName, cancellationToken);
        if (file == null)
        {
            // A mirrored provider version's packages are stored on their first download.
            var stored = await _artifacts.FindVersionOrNullAsync(feed.Id, storedName, version, cancellationToken);
            var manifest = stored == null ? null : TerraformManifest.Parse(stored.MetadataJson);
            var platform = manifest?.Platforms?.FirstOrDefault(p => string.Equals(p.FileName, fileName, StringComparison.OrdinalIgnoreCase));
            if (platform == null || stored.CachedFrom == null || manifest.IsModule)
            {
                return null;
            }

            file = await MirrorProviderPackageAsync(feed, stored, manifest, platform, cancellationToken);
            if (file == null)
            {
                return null;
            }
        }

        if (TerraformNames.IsModule(storedName) || file.FileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            await _artifacts.AddDownloadAsync(feed.Id, storedName, version, cancellationToken);
        }

        return await _storage.GetFileStreamAsync(feed.Slug, storedName, version, file.FileName, cancellationToken);
    }

    private async Task<TerraformModuleDownload> MirrorModuleAsync(
        Feed feed, string @namespace, string name, string system, TerraformVersionInfo listed, CancellationToken cancellationToken)
    {
        var storedName = TerraformNames.GetModuleName(@namespace, name, system);
        using var mirrorLock = await _mirrorLock.AcquireAsync(feed.Id, storedName, listed.Version, cancellationToken);

        // A concurrent request may have mirrored the version while we waited for the lock.
        var stored = await _artifacts.FindVersionOrNullAsync(feed.Id, storedName, listed.Version, cancellationToken);
        if (stored != null)
        {
            return new TerraformModuleDownload { Release = ToRelease(stored) };
        }

        var (location, baseUrl) = await _upstream.GetModuleLocationAsync(feed, listed.Mirror, @namespace, name, system, listed.Version, cancellationToken);
        if (location == null)
        {
            return null;
        }

        var passThrough = new TerraformModuleDownload
        {
            Location = Uri.TryCreate(baseUrl, location, out var absolute) && absolute.Scheme is "http" or "https" ? absolute.AbsoluteUri : location,
        };

        var source = TerraformModuleSource.TryParse(location, baseUrl);
        if (source == null)
        {
            LogModuleNotStored(storedName, listed.Version, location);
            return passThrough;
        }

        try
        {
            var maxBytes = _feedSettings.GetMaxPackageSizeBytes(feed);
            using var downloaded = await _upstream.DownloadAsync(feed, listed.Mirror, source.ArchiveUrl, maxBytes, cancellationToken);
            if (downloaded == null)
            {
                return passThrough;
            }

            using var content = source.IsGitHubArchive
                ? await RepackAsync(downloaded, source.Subdirectory, maxBytes, cancellationToken)
                : null;
            var archive = content ?? downloaded;
            var (extension, readme) = await TerraformModuleArchiveReader.ReadAsync(archive.Stream, requireConfiguration: false, cancellationToken);

            var manifest = new TerraformManifest
            {
                Kind = TerraformManifest.ModuleKind,
                Namespace = @namespace,
                Name = name,
                System = system,
                Version = listed.Version,
                File = $"{@namespace}-{name}-{system}-{listed.Version}{extension}",
            };

            var result = await StoreAsync(
                feed, storedName, manifest, archive.Sha256, readme, [(manifest.File, archive)], listed.Mirror.PackageSource.AbsoluteUri, cancellationToken);
            LogMirrored(storedName, listed.Version, listed.Mirror.PackageSource, result);

            // AlreadyExists means another instance stored the version meanwhile, so it is available.
            stored = await _artifacts.FindVersionOrNullAsync(feed.Id, storedName, listed.Version, cancellationToken);
            return stored == null ? passThrough : new TerraformModuleDownload { Release = ToRelease(stored) };
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            LogMirrorFailed(e, storedName, listed.Version);
            return passThrough;
        }
    }

    private static async Task<ArtifactFileContent> RepackAsync(ArtifactFileContent repository, string subdirectory, long maxBytes, CancellationToken cancellationToken)
    {
        var path = Path.GetTempFileName();
        try
        {
            await using (var output = new FileStream(path, FileMode.Create, FileAccess.Write))
            {
                await TerraformGitHubArchive.RepackAsync(repository.Stream, subdirectory, output, cancellationToken);
            }

            await using var input = new FileStream(path, FileMode.Open, FileAccess.Read);
            return await ArtifactFileContent.ReadAsync(input, maxBytes, cancellationToken);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private async Task<TerraformRelease> MirrorProviderVersionAsync(
        Feed feed, string @namespace, string type, TerraformVersionInfo listed, CancellationToken cancellationToken)
    {
        var storedName = TerraformNames.GetProviderName(@namespace, type);
        using var mirrorLock = await _mirrorLock.AcquireAsync(feed.Id, storedName, listed.Version, cancellationToken);

        var stored = await _artifacts.FindVersionOrNullAsync(feed.Id, storedName, listed.Version, cancellationToken);
        if (stored != null)
        {
            return ToRelease(stored);
        }

        var first = listed.Platforms.FirstOrDefault();
        if (first == null)
        {
            return null;
        }

        try
        {
            // Any platform's answer names the checksums, signature and keys of the whole version.
            var package = await _upstream.GetProviderPackageOrNullAsync(
                feed, listed.Mirror, @namespace, type, listed.Version, first.Os, first.Arch, cancellationToken);
            if (package == null
                || !Uri.TryCreate(GetString(package, "shasums_url"), UriKind.Absolute, out var sumsUrl)
                || !Uri.TryCreate(GetString(package, "shasums_signature_url"), UriKind.Absolute, out var signatureUrl))
            {
                LogMirroredProviderInvalid(storedName, listed.Version, listed.Mirror.PackageSource);
                return null;
            }

            using var sums = await _upstream.DownloadAsync(feed, listed.Mirror, sumsUrl, MaxSmallFileBytes, cancellationToken);
            using var signature = await _upstream.DownloadAsync(feed, listed.Mirror, signatureUrl, MaxSmallFileBytes, cancellationToken);
            if (sums == null || signature == null)
            {
                return null;
            }

            var checksums = TerraformShaSums.Parse(await ReadTextAsync(sums, cancellationToken));
            var platforms = listed.Platforms
                .Select(p =>
                {
                    var match = checksums.FirstOrDefault(c =>
                        TerraformNames.TryParseProviderZipName(c.Key, type, listed.Version, out var os, out var arch)
                        && string.Equals(os, p.Os, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(arch, p.Arch, StringComparison.OrdinalIgnoreCase));
                    return new TerraformPlatform { Os = p.Os, Arch = p.Arch, FileName = match.Key, Shasum = match.Value };
                })
                .Where(p => p.FileName != null)
                .ToList();

            var protocols = (package["protocols"] as JsonArray)?.Select(p => GetString(p)).Where(p => p != null).ToList();
            var manifest = new TerraformManifest
            {
                Kind = TerraformManifest.ProviderKind,
                Namespace = @namespace,
                Type = type,
                Version = listed.Version,
                Protocols = listed.Protocols.Count > 0 ? [.. listed.Protocols] : protocols ?? [.. TerraformManifest.DefaultProtocols],
                Platforms = platforms,
                SigningKeys = ReadSigningKeys(package),
            };

            var result = await StoreAsync(
                feed,
                storedName,
                manifest,
                sums.Sha256,
                readme: null,
                [(TerraformNames.GetShaSumsName(type, listed.Version), sums), (TerraformNames.GetShaSumsSignatureName(type, listed.Version), signature)],
                listed.Mirror.PackageSource.AbsoluteUri,
                cancellationToken);
            LogMirrored(storedName, listed.Version, listed.Mirror.PackageSource, result);

            stored = await _artifacts.FindVersionOrNullAsync(feed.Id, storedName, listed.Version, cancellationToken);
            return stored == null ? null : ToRelease(stored);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            LogMirrorFailed(e, storedName, listed.Version);
            return null;
        }
    }

    /// <summary>
    /// Stores the package of a platform of a mirrored provider version, checked against the
    /// version's checksums file.
    /// </summary>
    /// <returns>The stored file, or null if the mirror doesn't have it.</returns>
    private async Task<ArtifactFile> MirrorProviderPackageAsync(
        Feed feed, ArtifactVersion stored, TerraformManifest manifest, TerraformPlatform platform, CancellationToken cancellationToken)
    {
        var storedName = stored.Artifact.Name;
        var mirrors = _feedSettings.GetMirrorOptions(feed);
        var mirror = mirrors.FirstOrDefault(m => m.PackageSource.AbsoluteUri == stored.CachedFrom) ?? mirrors.FirstOrDefault();
        if (mirror == null)
        {
            return null;
        }

        using var mirrorLock = await _mirrorLock.AcquireAsync(feed.Id, storedName, $"{stored.Version}/{platform.FileName}", cancellationToken);

        var file = await FindFileAsync(feed, storedName, stored.Version, platform.FileName, cancellationToken);
        if (file != null)
        {
            return file;
        }

        try
        {
            var package = await _upstream.GetProviderPackageOrNullAsync(
                feed, mirror, manifest.Namespace, manifest.Type, stored.Version, platform.Os, platform.Arch, cancellationToken);
            if (package == null || !Uri.TryCreate(GetString(package, "download_url"), UriKind.Absolute, out var downloadUrl))
            {
                return null;
            }

            using var content = await _upstream.DownloadAsync(feed, mirror, downloadUrl, _feedSettings.GetMaxPackageSizeBytes(feed), cancellationToken);
            if (content == null)
            {
                return null;
            }

            // Clients check the package against the signed checksums, so it must match them.
            if (!string.Equals(content.Sha256, platform.Shasum, StringComparison.OrdinalIgnoreCase))
            {
                LogChecksumMismatch(storedName, stored.Version, platform.FileName, mirror.PackageSource);
                return null;
            }

            await _storage.SaveFileAsync(feed.Slug, storedName, stored.Version, platform.FileName, content.Stream, cancellationToken);
            await _artifacts.AddOrReplaceFileAsync(feed.Id, storedName, stored.Version, content.ToArtifactFile(platform.FileName, _time.UtcNow), cancellationToken);
            LogMirroredPackage(storedName, stored.Version, platform.FileName, mirror.PackageSource);

            return await FindFileAsync(feed, storedName, stored.Version, platform.FileName, cancellationToken);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            LogMirrorFailed(e, storedName, stored.Version);
            return null;
        }
    }

    /// <summary>
    /// Adds a version, then stores its files. If storing a file fails, the version is removed again.
    /// </summary>
    private async Task<ArtifactAddResult> StoreAsync(
        Feed feed,
        string storedName,
        TerraformManifest manifest,
        string contentHash,
        string readme,
        IReadOnlyList<(string FileName, ArtifactFileContent Content)> files,
        string cachedFrom,
        CancellationToken cancellationToken)
    {
        var result = await ArtifactPublisher.AddAsync(
            _artifacts,
            _storage,
            feed,
            storedName,
            new ArtifactVersion
            {
                Version = manifest.Version,
                IsPrerelease = CargoVersion.TryParse(manifest.Version, out var parsed) && parsed.IsPrerelease,
                Listed = true,
                MetadataJson = manifest.ToJson(),
                ContentHash = contentHash,
                Size = files.Sum(f => f.Content.Size),
                CachedFrom = cachedFrom,
                Published = _time.UtcNow,
            },
            archive: null,
            readme,
            cancellationToken);

        if (result != ArtifactAddResult.Success)
        {
            return result;
        }

        try
        {
            if (readme != null)
            {
                using var readmeStream = new MemoryStream(Encoding.UTF8.GetBytes(readme));
                await _storage.SaveReadmeAsync(feed.Slug, storedName, manifest.Version, readmeStream, cancellationToken);
            }

            foreach (var (fileName, content) in files)
            {
                content.Stream.Position = 0;
                await _storage.SaveFileAsync(feed.Slug, storedName, manifest.Version, fileName, content.Stream, cancellationToken);
                await _artifacts.AddOrReplaceFileAsync(feed.Id, storedName, manifest.Version, content.ToArtifactFile(fileName, _time.UtcNow), cancellationToken);
            }
        }
        catch (Exception)
        {
            await ArtifactPublisher.RemoveAsync(_artifacts, _storage, feed, storedName, manifest.Version, CancellationToken.None);
            throw;
        }

        return result;
    }

    /// <summary>
    /// Removes an existing version the feed's overwrite policy lets a publish replace.
    /// </summary>
    /// <returns>False if the version exists and can't be replaced.</returns>
    private async Task<bool> MakeRoomAsync(Feed feed, string storedName, string version, CancellationToken cancellationToken)
    {
        var existing = await _artifacts.FindVersionOrNullAsync(feed.Id, storedName, version, cancellationToken);
        if (existing == null)
        {
            return true;
        }

        if (!_feedSettings.CanOverwrite(feed, existing.IsPrerelease))
        {
            return false;
        }

        await ArtifactPublisher.RemoveAsync(_artifacts, _storage, feed, storedName, existing.Version, cancellationToken);
        return true;
    }

    private async Task<ArtifactFile> FindFileAsync(Feed feed, string storedName, string version, string fileName, CancellationToken cancellationToken)
    {
        return (await _artifacts.FindFilesAsync(feed.Id, storedName, version, cancellationToken))
            .FirstOrDefault(f => string.Equals(f.FileName, fileName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The feed's listed versions and the mirrors' versions the feed doesn't have (listed or not),
    /// newest first.
    /// </summary>
    private static List<TerraformVersionInfo> MergeVersions(IReadOnlyList<ArtifactVersion> local, IReadOnlyList<TerraformVersionInfo> upstream)
    {
        var stored = local.Select(v => v.Version).ToHashSet(StringComparer.OrdinalIgnoreCase);

        return local
            .Where(v => v.Listed)
            .Select(v =>
            {
                var manifest = TerraformManifest.Parse(v.MetadataJson);
                return new TerraformVersionInfo
                {
                    Version = v.Version,
                    Protocols = manifest.Protocols ?? [.. TerraformManifest.DefaultProtocols],
                    Platforms = manifest.Platforms ?? [],
                };
            })
            .Concat(upstream.Where(v => !stored.Contains(v.Version)))
            .OrderByDescending(v => v.Version, CargoVersion.StringComparer)
            .ToList();
    }

    private static ArtifactVersion FindVersion(IReadOnlyList<ArtifactVersion> versions, string version)
    {
        return versions.FirstOrDefault(v => string.Equals(v.Version, version, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Whether a version was published to the feed rather than stored from a mirror. Then the
    /// mirrors are not asked, so a mirror's package of the same name can't take its place.
    /// </summary>
    private static bool IsPublished(IReadOnlyList<ArtifactVersion> versions)
    {
        return versions.Any(v => v.CachedFrom == null);
    }

    private static TerraformRelease ToRelease(ArtifactVersion version)
    {
        return new TerraformRelease { Version = version, Manifest = TerraformManifest.Parse(version.MetadataJson) };
    }

    private static List<TerraformSigningKey> ReadSigningKeys(JsonObject package)
    {
        return ((package["signing_keys"] as JsonObject)?["gpg_public_keys"] as JsonArray)?
            .OfType<JsonObject>()
            .Where(k => GetString(k, "ascii_armor") != null)
            .Select(k => new TerraformSigningKey
            {
                KeyId = GetString(k, "key_id"),
                AsciiArmor = GetString(k, "ascii_armor"),
                TrustSignature = GetString(k, "trust_signature"),
                Source = GetString(k, "source"),
                SourceUrl = GetString(k, "source_url"),
            })
            .ToList() ?? [];
    }

    /// <summary>
    /// The protocols of a provider's registry manifest
    /// (<c>{"version": 1, "metadata": {"protocol_versions": ["6.0"]}}</c>, what GoReleaser publishes).
    /// </summary>
    private static List<string> ReadProtocols(string registryManifest)
    {
        try
        {
            var protocols = (JsonNode.Parse(registryManifest)?["metadata"]?["protocol_versions"] as JsonArray)?
                .Select(p => GetString(p))
                .Where(p => p != null)
                .ToList();

            return protocols is { Count: > 0 } ? protocols : [.. TerraformManifest.DefaultProtocols];
        }
        catch (JsonException e)
        {
            throw new InvalidTerraformPackageException("The registry manifest is not valid JSON.", e);
        }
    }

    private static async Task<string> ReadTextAsync(ArtifactFileContent content, CancellationToken cancellationToken)
    {
        if (content.Size > MaxSmallFileBytes)
        {
            throw new InvalidTerraformPackageException($"A checksums or manifest file is larger than {MaxSmallFileBytes / BytesPerMiB} MiB.");
        }

        content.Stream.Position = 0;
        using var reader = new StreamReader(content.Stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        var text = await reader.ReadToEndAsync(cancellationToken);
        content.Stream.Position = 0;
        return text;
    }

    private static bool IsValidModule(string @namespace, string name, string system)
    {
        return TerraformNames.IsValidModulePart(@namespace) && TerraformNames.IsValidModulePart(name) && TerraformNames.IsValidSystem(system);
    }

    private static bool IsValidProvider(string @namespace, string type)
    {
        return TerraformNames.IsValidProviderPart(@namespace) && TerraformNames.IsValidProviderPart(type);
    }

    private static string GetString(JsonObject item, string property)
    {
        return GetString(item?[property]);
    }

    private static string GetString(JsonNode node)
    {
        return node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
    }

    private static TerraformPublishResult Result(TerraformPublishStatus status, string message)
    {
        return new TerraformPublishResult { Status = status, Message = message };
    }

    private static TerraformPublishResult InvalidVersion(string version)
    {
        return Result(TerraformPublishStatus.InvalidRequest, $"{version} is not a semantic version without a leading v, such as 1.0.0 or 2.1.0-beta.1.");
    }

    private static TerraformPublishResult AlreadyExists(string address, string version)
    {
        return Result(TerraformPublishStatus.AlreadyExists, $"Version {version} of {address} already exists.");
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "A Terraform module or provider published to feed {FeedSlug} is invalid")]
    private partial void LogInvalidPackage(Exception exception, string feedSlug);

    [LoggerMessage(Level = LogLevel.Information, Message = "Published Terraform {PackageName} {PackageVersion} to feed {FeedSlug}")]
    private partial void LogPublished(string packageName, string packageVersion, string feedSlug);

    [LoggerMessage(Level = LogLevel.Information, Message = "Mirrored Terraform {PackageName} {PackageVersion} from {PackageSource} with result {Result}")]
    private partial void LogMirrored(string packageName, string packageVersion, Uri packageSource, ArtifactAddResult result);

    [LoggerMessage(Level = LogLevel.Information, Message = "Mirrored {FileName} of Terraform provider {PackageName} {PackageVersion} from {PackageSource}")]
    private partial void LogMirroredPackage(string packageName, string packageVersion, string fileName, Uri packageSource);

    [LoggerMessage(Level = LogLevel.Information, Message = "The Terraform module {PackageName} {PackageVersion} is downloaded from {Location}, which is not stored")]
    private partial void LogModuleNotStored(string packageName, string packageVersion, string location);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The mirrored provider {PackageName} {PackageVersion} from {PackageSource} has no checksums or signature")]
    private partial void LogMirroredProviderInvalid(string packageName, string packageVersion, Uri packageSource);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{FileName} of {PackageName} {PackageVersion} from {PackageSource} does not match the version's checksums")]
    private partial void LogChecksumMismatch(string packageName, string packageVersion, string fileName, Uri packageSource);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to mirror Terraform {PackageName} {PackageVersion}")]
    private partial void LogMirrorFailed(Exception exception, string packageName, string packageVersion);
}
