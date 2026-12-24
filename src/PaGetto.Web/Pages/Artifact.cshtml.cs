using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Markdig;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PaGetto.Core.Artifacts;
using PaGetto.Core.Authentication;
using PaGetto.Core.Cargo;
using PaGetto.Core.CocoaPods;
using PaGetto.Core.Composer;
using PaGetto.Core.Conan;
using PaGetto.Core.Conda;
using PaGetto.Core.Configuration;
using PaGetto.Core.Entities;
using PaGetto.Core.FeedTypes;
using PaGetto.Core.Feeds;
using PaGetto.Core.Go;
using PaGetto.Core.Hex;
using PaGetto.Core.Ivy;
using PaGetto.Core.Maven;
using PaGetto.Core.Npm;
using PaGetto.Core.Oci;
using PaGetto.Core.Pub;
using PaGetto.Core.PyPI;
using PaGetto.Core.RubyGems;
using PaGetto.Core.Swift;
using PaGetto.Core.Terraform;
using PaGetto.Core.VsCode;
using PaGetto.Core.Vsix;
using PaGetto.Core.Vulnerabilities;
using PaGetto.Web.Audit;
using PaGetto.Web.Authentication;

namespace PaGetto.Web.Pages;

/// <summary>
/// The page of a package of a feed that is not a NuGet feed. It shows the versions stored in the
/// feed; versions that only a mirror has appear once they have been downloaded.
/// </summary>
public class ArtifactModel : PageModel
{
    // Readmes come from package authors and from mirrors, so their raw HTML is not rendered.
    private static readonly MarkdownPipeline _markdownPipeline = new MarkdownPipelineBuilder()
        .UseAdvancedExtensions()
        .DisableHtml()
        .Build();

    private readonly IArtifactDatabase _artifacts;
    private readonly IArtifactStorageService _storage;
    private readonly IFeedContext _feedContext;
    private readonly IPermissionService _permissions;
    private readonly IFeedSettingsResolver _feedSettings;
    private readonly WebAuditLog _audit;
    private readonly IOptionsSnapshot<NugetAuthenticationOptions> _authOptions;
    private readonly IVulnerabilityService _vulnerabilities;

    public ArtifactModel(
        IArtifactDatabase artifacts,
        IArtifactStorageService storage,
        IFeedContext feedContext,
        IPermissionService permissions,
        IFeedSettingsResolver feedSettings,
        WebAuditLog audit,
        IOptionsSnapshot<NugetAuthenticationOptions> authOptions,
        IVulnerabilityService vulnerabilities)
    {
        _artifacts = artifacts ?? throw new ArgumentNullException(nameof(artifacts));
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
        _feedContext = feedContext ?? throw new ArgumentNullException(nameof(feedContext));
        _permissions = permissions ?? throw new ArgumentNullException(nameof(permissions));
        _feedSettings = feedSettings ?? throw new ArgumentNullException(nameof(feedSettings));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _authOptions = authOptions ?? throw new ArgumentNullException(nameof(authOptions));
        _vulnerabilities = vulnerabilities ?? throw new ArgumentNullException(nameof(vulnerabilities));
    }

    public bool Found { get; private set; }

    /// <summary>
    /// The package name from the URL. It is only shown as encoded text.
    /// </summary>
    public string Name { get; private set; }

    /// <summary>
    /// The name in the links to the package's pages: the stored name. Routing lowercases URLs, which
    /// keeps the escaped path of a Go module but would turn its module path into another module.
    /// </summary>
    public string Id { get; private set; }

    /// <summary>
    /// The requested version when the package has no such version; the page then says so instead
    /// of showing another version.
    /// </summary>
    public string VersionNotFound { get; private set; }

    /// <summary>
    /// The version the page shows.
    /// </summary>
    public ArtifactVersion Version { get; private set; }

    /// <summary>
    /// The known vulnerabilities of the shown version, most severe first.
    /// </summary>
    public IReadOnlyList<PackageVulnerability> Vulnerabilities { get; private set; } = [];

    /// <summary>
    /// Whether <see cref="Version"/> is the version shown by default.
    /// </summary>
    public bool IsLatest { get; private set; }

    /// <summary>
    /// All versions stored in the feed, newest first.
    /// </summary>
    public IReadOnlyList<ArtifactVersion> Versions { get; private set; }

    public long TotalDownloads { get; private set; }
    public DateTime LastUpdated { get; private set; }
    public HtmlString Readme { get; private set; }

    /// <summary>
    /// The manifest of a Dart package. Null on feeds of other types.
    /// </summary>
    public PubspecSummary Pubspec { get; private set; }

    /// <summary>
    /// The manifest of an npm package. Null on feeds of other types.
    /// </summary>
    public NpmManifestSummary NpmManifest { get; private set; }

    /// <summary>
    /// The manifest of a Maven version, read from its POM. Null on feeds of other types.
    /// </summary>
    public MavenPomSummary MavenPom { get; private set; }

    /// <summary>
    /// The manifest of an Ivy revision, read from its ivy.xml. Null on feeds of other types.
    /// </summary>
    public IvyManifestSummary IvyManifest { get; private set; }

    /// <summary>
    /// The manifest of a Python version, read from its core metadata. Null on feeds of other types.
    /// </summary>
    public PyPIManifestSummary PyPIManifest { get; private set; }

    /// <summary>
    /// The manifest of a crate version. Null on feeds of other types.
    /// </summary>
    public CargoManifestSummary CargoManifest { get; private set; }

    /// <summary>
    /// The <c>go.mod</c> file of a module version. Null on feeds of other types.
    /// </summary>
    public GoModFile GoMod { get; private set; }

    /// <summary>
    /// The manifest of a gem version, from its gemspecs. Null on feeds of other types.
    /// </summary>
    public RubyGemsManifestSummary RubyGemsManifest { get; private set; }

    /// <summary>
    /// The manifest of a Hex package version. Null on feeds of other types.
    /// </summary>
    public HexManifest HexManifest { get; private set; }

    /// <summary>
    /// The manifest of a Composer package version. Null on feeds of other types.
    /// </summary>
    public ComposerManifestSummary ComposerManifest { get; private set; }

    /// <summary>
    /// The podspec of a pod version. Null on feeds of other types.
    /// </summary>
    public CocoaPodsManifestSummary CocoaPodsManifest { get; private set; }

    /// <summary>
    /// The manifest of a Swift package release. Null on feeds of other types.
    /// </summary>
    public SwiftManifestSummary SwiftManifest { get; private set; }

    /// <summary>
    /// The definition of the feed's type, for CRAN and the feed types of extensions. Null on feeds of other types.
    /// </summary>
    public FeedTypeExtension Extension { get; private set; }

    /// <summary>
    /// What the <see cref="Extension"/> read from the version's manifest. Null on feeds of other types.
    /// </summary>
    public FeedTypePackage ExtensionPackage { get; private set; }

    /// <summary>
    /// The manifest of a Visual Studio extension version. Null on feeds of other types.
    /// </summary>
    public VsixManifest VsixManifest { get; private set; }

    /// <summary>
    /// The manifest of a VS Code extension version, with the manifest of the file of each platform. Null on feeds of other types.
    /// </summary>
    public VsCodeVersionManifest VsCodeManifest { get; private set; }

    /// <summary>
    /// The manifest of an OCI manifest version (an image, an index or an artifact such as a Helm
    /// chart). Null on feeds of other types.
    /// </summary>
    public OciManifest OciManifest { get; private set; }

    /// <summary>
    /// The manifest of a Conan recipe version. Null on feeds of other types.
    /// </summary>
    public ConanManifest ConanManifest { get; private set; }

    /// <summary>
    /// The recipe revisions of a Conan recipe version with their binaries, newest first; the binaries
    /// of the latest revision with what their <c>conaninfo.txt</c> says. Empty on feeds of other types.
    /// </summary>
    public IReadOnlyList<ConanRevisionSummary> ConanRevisions { get; private set; } = [];

    /// <summary>
    /// The manifest of a conda version, with the index entries of its package files. Null on feeds of other types.
    /// </summary>
    public CondaManifest CondaManifest { get; private set; }

    /// <summary>
    /// The manifest of a Terraform module or provider version. Null on feeds of other types.
    /// </summary>
    public TerraformManifest TerraformManifest { get; private set; }

    /// <summary>
    /// The tags of an OCI repository, which point at its manifests. Empty on feeds of other types.
    /// </summary>
    public IReadOnlyList<ArtifactTag> Tags { get; private set; } = [];

    /// <summary>
    /// The files of the version, for ecosystems whose versions have several (Maven, Ivy, PyPI, RubyGems). Empty
    /// otherwise. The core metadata stored next to a wheel is left out.
    /// </summary>
    public IReadOnlyList<ArtifactFile> Files { get; private set; } = [];

    /// <summary>
    /// Whether the Manage section and the Relist links are shown: the user may delete from the feed,
    /// and the feed is not read-only.
    /// </summary>
    public bool CanManage { get; private set; }

    public async Task<IActionResult> OnGetAsync(string id, string version, CancellationToken cancellationToken)
    {
        var authMode = _authOptions.Value.Mode;
        if (FeedAccessGuard.RequiresSignIn(HttpContext, authMode)) return Page();

        var denied = await FeedAccessGuard.CheckReadAccessAsync(
            HttpContext, _feedContext, _permissions, authMode, cancellationToken);
        if (denied != null) return denied;

        var feed = _feedContext.CurrentFeed;
        if (feed.Type == FeedType.NuGet) return NotFound();

        // The links to a package, e.g. of the recycle bin and webhooks, lead to the file's page.
        if (feed.Type == FeedType.Generic) return RedirectToPage("/Browse", new { path = DecodeName(id) });

        CanManage = !_feedSettings.GetIsReadOnlyMode(feed)
            && await FeedAccessGuard.CanDeleteFromCurrentFeedAsync(HttpContext, _feedContext, _permissions, authMode, cancellationToken);

        Name = id = DecodeName(id);

        var versions = await _artifacts.FindVersionsAsync(feed.Id, ArtifactNames.GetStoredName(feed.Type, id), cancellationToken);
        if (versions.Count == 0)
        {
            return Page();
        }

        var storedName = Name = Id = versions[0].Artifact.Name;

        var tags = await _artifacts.FindTagsAsync(feed.Id, Name, cancellationToken);
        var latest = ArtifactVersionOrder.GetLatest(feed.Type, versions, tags);
        if (string.IsNullOrEmpty(version))
        {
            Version = latest;
        }
        else
        {
            Version = versions.FirstOrDefault(v => string.Equals(v.Version, version, StringComparison.OrdinalIgnoreCase));
            if (Version == null)
            {
                VersionNotFound = version;
                return Page();
            }
        }

        Found = true;
        IsLatest = Version == latest;
        Versions = ArtifactVersionOrder.SortDescending(feed.Type, versions);
        TotalDownloads = versions.Sum(v => v.Downloads);
        LastUpdated = versions.Max(v => v.Published);
        Vulnerabilities = await _vulnerabilities.GetForArtifactVersionAsync(Version.Key, cancellationToken);

        if (feed.Type == FeedType.Pub)
        {
            Pubspec = PubspecSummary.Parse(Version.MetadataJson);
        }
        else if (feed.Type == FeedType.Npm)
        {
            NpmManifest = NpmManifestSummary.Parse(Version.MetadataJson);
        }
        else if (feed.Type == FeedType.Maven)
        {
            MavenPom = MavenPomSummary.Parse(Version.MetadataJson);
            Files = await _artifacts.FindFilesAsync(feed.Id, Name, Version.Version, cancellationToken);

            // The coordinates as published; the stored name is lowercased.
            Name = MavenPom.Coordinates ?? Name;
        }
        else if (feed.Type == FeedType.Ivy)
        {
            IvyManifest = IvyManifestSummary.Parse(Version.MetadataJson);
            Files = await _artifacts.FindFilesAsync(feed.Id, Name, Version.Version, cancellationToken);

            // The module as published; the stored name is lowercased.
            Name = IvyManifest.Name ?? Name;
        }
        else if (feed.Type == FeedType.PyPI)
        {
            PyPIManifest = PyPIManifestSummary.Parse(Version.MetadataJson);
            Files = (await _artifacts.FindFilesAsync(feed.Id, Name, Version.Version, cancellationToken))
                .Where(f => !PyPIPackageService.IsMetadataFile(f.FileName))
                .ToList();

            // The name as published; the stored name is normalized.
            Name = PyPIManifest.Name ?? Name;
        }
        else if (feed.Type == FeedType.Cargo)
        {
            CargoManifest = CargoManifestSummary.Parse(Version.MetadataJson);

            // The name as published; the stored name is lowercased.
            Name = CargoManifest.Name ?? Name;
        }
        else if (feed.Type == FeedType.Go)
        {
            var manifest = GoModuleManifest.Parse(Version.MetadataJson);
            GoMod = GoModFile.Parse(manifest.Mod);

            // The module path; the stored name is escaped.
            Name = manifest.Module ?? (GoModulePath.TryUnescape(Name, out var modulePath) ? modulePath : Name);
        }
        else if (feed.Type == FeedType.RubyGems)
        {
            RubyGemsManifest = RubyGemsManifestSummary.Parse(Version.MetadataJson);
            Files = await _artifacts.FindFilesAsync(feed.Id, Name, Version.Version, cancellationToken);

            // The name as published; the stored name is lowercased.
            Name = RubyGemsManifest.Name ?? Name;
        }
        else if (feed.Type == FeedType.Hex)
        {
            HexManifest = HexManifest.Parse(Version.MetadataJson);
        }
        else if (feed.Type == FeedType.Composer)
        {
            ComposerManifest = ComposerManifestSummary.Parse(Version.MetadataJson);
        }
        else if (feed.Type == FeedType.CocoaPods)
        {
            CocoaPodsManifest = CocoaPodsManifestSummary.Parse(Version.MetadataJson);

            // The name as published; the stored name is escaped.
            Name = CocoaPodsPodName.TryUnescape(Name, out var podName) ? podName : Name;
        }
        else if (feed.Type == FeedType.Swift)
        {
            SwiftManifest = SwiftManifestSummary.Parse(Version.MetadataJson);

            // The identifier as published; the stored name is lowercased.
            Name = SwiftManifest.Id ?? Name;
        }
        else if (feed.Type == FeedType.Vsix)
        {
            VsixManifest = VsixManifest.Parse(Version.MetadataJson);

            // The name Visual Studio shows; the identifier is in the About card.
            Name = VsixManifest.DisplayName ?? VsixManifest.Id ?? Name;
        }
        else if (feed.Type == FeedType.Oci)
        {
            OciManifest = OciManifest.FromMetadataJson(Version.MetadataJson);
            Tags = tags.OrderBy(t => t.Name, StringComparer.Ordinal).ToList();
        }
        else if (feed.Type == FeedType.Conan)
        {
            ConanManifest = ConanManifest.Parse(Version.MetadataJson);
            ConanRevisions = ConanRevisionSummary.FromFiles(await _artifacts.FindFilesAsync(feed.Id, storedName, Version.Version, cancellationToken));
            await ReadConanPackageInfoAsync(feed, storedName, cancellationToken);

            // The reference as Conan shows it; the stored name is lowercased.
            Name = ConanManifest.Name is { } conanName
                ? ConanManifest.User == null ? conanName : $"{conanName}@{ConanManifest.User}/{ConanManifest.Channel}"
                : Name;
        }
        else if (feed.Type == FeedType.Conda)
        {
            CondaManifest = CondaManifest.Parse(Version.MetadataJson);
        }
        else if (feed.Type == FeedType.Terraform)
        {
            TerraformManifest = TerraformManifest.Parse(Version.MetadataJson);

            // The address as published; the stored name is lowercased.
            Name = TerraformManifest.Kind == null ? Name : TerraformManifest.Address;
        }
        else if (feed.Type == FeedType.VsCode)
        {
            VsCodeManifest = VsCodeVersionManifest.Parse(Version.MetadataJson);

            // The name VS Code shows; the identifier is in the About card.
            Name = VsCodeManifest.Main?.DisplayName ?? VsCodeManifest.Main?.Id ?? Name;
        }
        else if (FeedTypeRegistry.FindOrNull(feed.Type) is { } extension)
        {
            Extension = extension;
            ExtensionPackage = extension.ReadPackage(Version.MetadataJson);

            // The name as published; the stored name is normalized.
            Name = ExtensionPackage.Name ?? Name;
        }

        if (Version.HasReadme)
        {
            await using var readmeStream = await _storage.GetReadmeStreamAsync(feed.Slug, storedName, Version.Version, cancellationToken);
            using var reader = new StreamReader(readmeStream);

            Readme = new HtmlString(Markdown.ToHtml(await reader.ReadToEndAsync(cancellationToken), _markdownPipeline));
        }

        return Page();
    }

    /// <summary>
    /// Reads the settings and options of the binaries of the latest recipe revision.
    /// </summary>
    private async Task ReadConanPackageInfoAsync(Feed feed, string storedName, CancellationToken cancellationToken)
    {
        // conaninfo.txt is a few hundred bytes; a larger one is not read.
        const int maxInfoBytes = 64 * 1024;

        foreach (var binary in ConanRevisions.FirstOrDefault()?.Binaries ?? [])
        {
            await using var stream = await _storage.GetFileStreamAsync(feed.Slug, storedName, Version.Version, binary.InfoFileName, cancellationToken);
            if (stream == null)
            {
                continue;
            }

            var buffer = new char[maxInfoBytes];
            using var reader = new StreamReader(stream);
            var read = await reader.ReadBlockAsync(buffer, cancellationToken);
            binary.Info = ConanPackageInfo.Parse(new string(buffer, 0, read));
        }
    }

    public async Task<IActionResult> OnPostUnlistAsync(string id, string version, CancellationToken cancellationToken)
    {
        return await ManageVersionAsync(
            "unlist", id, version,
            (feed, name) => _artifacts.SetListedAsync(feed.Id, name, version, listed: false, cancellationToken),
            RedirectToPage(new { id = DecodeName(id), version }),
            cancellationToken);
    }

    public async Task<IActionResult> OnPostRelistAsync(string id, string version, CancellationToken cancellationToken)
    {
        return await ManageVersionAsync(
            "relist", id, version,
            (feed, name) => _artifacts.SetListedAsync(feed.Id, name, version, listed: true, cancellationToken),
            RedirectToPage(new { id = DecodeName(id), version }),
            cancellationToken);
    }

    public async Task<IActionResult> OnPostDeleteAsync(string id, string version, CancellationToken cancellationToken)
    {
        return await ManageVersionAsync(
            "delete", id, version,
            (feed, name) => ArtifactPublisher.DeleteAsync(_artifacts, _storage, _feedSettings, feed, name, version, WebAuditLog.GetActor(HttpContext), cancellationToken),
            // version = null drops the ambient route value; without it the redirect would point at
            // the version that was just deleted.
            RedirectToPage(new { id = DecodeName(id), version = (string)null }),
            cancellationToken);
    }

    /// <summary>
    /// Runs an unlist, relist or delete from the Manage section and writes its audit line
    /// (<c>package_{action}_{succeeded,unauthorized,read_only,not_found}</c>), like the NuGet package page.
    /// </summary>
    private async Task<IActionResult> ManageVersionAsync(
        string action,
        string id,
        string version,
        Func<Feed, string, Task<bool>> operation,
        IActionResult success,
        CancellationToken cancellationToken)
    {
        var feed = _feedContext.CurrentFeed;
        var authMode = _authOptions.Value.Mode;

        if (feed.Type == FeedType.NuGet || string.IsNullOrEmpty(id) || string.IsNullOrEmpty(version))
        {
            return NotFound();
        }

        id = DecodeName(id);

        if (!await FeedAccessGuard.CanDeleteFromCurrentFeedAsync(HttpContext, _feedContext, _permissions, authMode, cancellationToken))
        {
            await _audit.PackageAsync(HttpContext, LogLevel.Warning, $"package_{action}_unauthorized", feed.Slug, id, version);
            return StatusCode(StatusCodes.Status403Forbidden);
        }

        if (_feedSettings.GetIsReadOnlyMode(feed))
        {
            await _audit.PackageAsync(HttpContext, LogLevel.Warning, $"package_{action}_read_only", feed.Slug, id, version);
            return StatusCode(StatusCodes.Status403Forbidden);
        }

        var found = await operation(feed, ArtifactNames.GetStoredName(feed.Type, id));
        await _audit.PackageAsync(
            HttpContext,
            found ? LogLevel.Information : LogLevel.Warning,
            found ? $"package_{action}_succeeded" : $"package_{action}_not_found",
            feed.Slug, id, version);

        return found ? success : NotFound();
    }

    /// <summary>
    /// A scoped npm name has a slash, which is in the URL as <c>%2F</c>. ASP.NET Core leaves that
    /// encoded in route values.
    /// </summary>
    private static string DecodeName(string id)
    {
        return id.Replace("%2F", "/", StringComparison.OrdinalIgnoreCase);
    }
}
