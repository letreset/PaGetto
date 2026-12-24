using System.Collections.Generic;
using Microsoft.Extensions.DependencyInjection;
using PaGetto.Core.Entities;

namespace PaGetto.Core.FeedTypes;

/// <summary>
/// A feed type defined outside the shared code: what PaGetto needs to know about an ecosystem to
/// store, list, show and scan its packages. An extension derives one public class with a
/// parameterless constructor from it. The packages are stored with the services of
/// <see cref="Artifacts"/>, and the protocol of the ecosystem's clients is served by MVC controllers
/// of the extension that have attribute routes and a <c>[FeedType]</c> attribute.
/// </summary>
/// <remarks>
/// One instance serves every request, so its members must be thread-safe and must not keep state.
/// This class, <see cref="FeedTypePackage"/>, <see cref="FeedTypeInstallCommand"/> and the services
/// named in the documentation are the extension contract; see <see cref="PaGettoExtensionAttribute"/>.
/// </remarks>
public abstract class FeedTypeExtension
{
    /// <summary>
    /// The first value an extension may use as its <see cref="Type"/>. PaGetto's own feed types stay below it.
    /// </summary>
    public const int FirstExtensionType = 1000;

    /// <summary>
    /// The value that identifies the feed type, <see cref="FirstExtensionType"/> or higher, e.g.
    /// <c>(FeedType)1000</c>. It is stored in the database with each feed, so it must never change.
    /// </summary>
    public abstract FeedType Type { get; }

    /// <summary>
    /// The name of the feed type in the API, webhooks, bundles and metrics, e.g. <c>Cran</c>: ASCII
    /// letters and digits, starting with a letter. It must never change either.
    /// </summary>
    public abstract string Key { get; }

    /// <summary>
    /// The name of the ecosystem in the web UI.
    /// </summary>
    public abstract string DisplayName { get; }

    /// <summary>
    /// Orders the version strings of the ecosystem, lowest first. It must accept any string.
    /// </summary>
    public abstract IComparer<string> VersionComparer { get; }

    /// <summary>
    /// Whether a version is stored as files (<see cref="Entities.ArtifactFile"/>) rather than as one archive.
    /// </summary>
    public virtual bool StoresFiles => false;

    /// <summary>
    /// The type of the ecosystem's package URLs (purl), or null when it has none.
    /// </summary>
    public virtual string PackageUrlType => null;

    /// <summary>
    /// The ecosystem's name in the OSV vulnerability database, or null to not scan its packages.
    /// </summary>
    public virtual string OsvEcosystem => null;

    /// <summary>
    /// The Razor partial view of the Connect page, or null for a page that shows the client URL. A
    /// Razor class library brings its own, e.g. <c>Pages/Shared/_ConnectTemplate.cshtml</c>.
    /// </summary>
    public virtual string ConnectView => null;

    /// <summary>
    /// The label of the package page's download button.
    /// </summary>
    public virtual string DownloadLabel => "Download archive";

    /// <summary>
    /// An example of a mirror's URL, or null when the feed type has no mirrors.
    /// </summary>
    public virtual string MirrorExample => null;

    /// <summary>
    /// What the settings page says about mirrors, or null when the feed type has none.
    /// </summary>
    public virtual string MirrorHelp => null;

    /// <summary>
    /// The name of the index the mirrors are read by, when it covers all of a mirror's packages, or
    /// null. A feed then has the setting for how long it is cached.
    /// </summary>
    public virtual string UpstreamIndexName => null;

    /// <summary>
    /// What the settings page says about overwriting versions.
    /// </summary>
    public virtual string OverwriteHelp => "Whether pushing an existing version replaces it.";

    /// <summary>
    /// Registers the services of the ecosystem, e.g. its package service.
    /// </summary>
    public virtual void ConfigureServices(IServiceCollection services)
    {
    }

    /// <summary>
    /// The name a package is stored under, for a name as a user or a link gives it. The stored name
    /// of a package must map to itself.
    /// </summary>
    public virtual string GetStoredName(string name)
    {
        return name.ToLowerInvariant();
    }

    /// <summary>
    /// The URL clients are configured with.
    /// </summary>
    /// <param name="feedUrl">The feed's root URL without a trailing slash, e.g. <c>https://example.com/feeds/internal</c>.</param>
    public abstract string GetClientUrl(string feedUrl);

    /// <summary>
    /// Reads the manifest stored with a version (<see cref="ArtifactVersion.MetadataJson"/>), which may be null.
    /// </summary>
    public abstract FeedTypePackage ReadPackage(string manifestJson);

    /// <summary>
    /// The URL a version is downloaded from, or null when it is not one file.
    /// </summary>
    /// <param name="feedUrl">The feed's root URL without a trailing slash.</param>
    /// <param name="name">The package's name as published.</param>
    /// <param name="version">The version.</param>
    public virtual string GetDownloadUrl(string feedUrl, string name, string version)
    {
        return null;
    }

    /// <summary>
    /// The ways to install a version, at least one. The package list copies the first.
    /// </summary>
    /// <param name="feedUrl">The feed's root URL without a trailing slash.</param>
    /// <param name="name">The package's name as published.</param>
    /// <param name="version">The version.</param>
    public abstract IReadOnlyList<FeedTypeInstallCommand> GetInstallCommands(string feedUrl, string name, string version);
}
