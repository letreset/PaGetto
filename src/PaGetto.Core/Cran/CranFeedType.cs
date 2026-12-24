using System.Collections.Generic;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PaGetto.Core.Entities;
using PaGetto.Core.FeedTypes;

namespace PaGetto.Core.Cran;

/// <summary>
/// The CRAN feed type, defined by the same contract as the feed types of extensions.
/// </summary>
public sealed class CranFeedType : FeedTypeExtension
{
    public override FeedType Type => FeedType.Cran;

    public override string Key => nameof(FeedType.Cran);

    public override string DisplayName => "R";

    public override IComparer<string> VersionComparer => CranVersion.StringComparer;

    public override string PackageUrlType => "cran";

    public override string OsvEcosystem => "CRAN";

    public override string ConnectView => "_ConnectCran";

    public override string DownloadLabel => UiText("Download tarball");

    public override string MirrorExample => "https://cloud.r-project.org";

    public override string MirrorHelp => UiText("Upstream CRAN-like repositories such as https://cloud.r-project.org, queried in order. The first mirror whose index has a package serves it, older versions come from its archive, and a version is stored in this feed on its first download, after its source package is checked against the mirror's MD5. Only source packages are mirrored. Versions uploaded to this feed come first.");

    public override string UpstreamIndexName => "PACKAGES.gz";

    public override string OverwriteHelp => UiText("Whether pushing an existing version replaces it. R has no prerelease versions, so only Allow all replaces a version.");

    public override void ConfigureServices(IServiceCollection services)
    {
        services.TryAddTransient<ICranPackageService, CranPackageService>();
        services.TryAddTransient<CranUpstreamClient>();
    }

    public override string GetClientUrl(string feedUrl)
    {
        return feedUrl + "/cran";
    }

    public override FeedTypePackage ReadPackage(string manifestJson)
    {
        var manifest = CranManifestSummary.Parse(manifestJson);

        var facts = new List<KeyValuePair<string, string>>();
        if (!string.IsNullOrEmpty(manifest.Maintainer))
        {
            facts.Add(KeyValuePair.Create(UiText("Maintainer"), manifest.Maintainer));
        }

        if (manifest.NeedsCompilation)
        {
            facts.Add(KeyValuePair.Create(UiText("Compiled code"), (string)null));
        }

        return new FeedTypePackage
        {
            Name = manifest.Name,
            License = manifest.License,
            Requirements = manifest.RVersion == null ? [] : [KeyValuePair.Create("R", manifest.RVersion)],
            Dependencies = manifest.Dependencies,
            Links = manifest.Links,
            Facts = facts,
        };
    }

    public override string GetDownloadUrl(string feedUrl, string name, string version)
    {
        return $"{GetClientUrl(feedUrl)}/src/contrib/{CranFileName.Create(name, version)}";
    }

    public override IReadOnlyList<FeedTypeInstallCommand> GetInstallCommands(string feedUrl, string name, string version)
    {
        // install.packages installs the current version; renv installs a given one.
        var repository = GetClientUrl(feedUrl);
        return
        [
            new FeedTypeInstallCommand("R", [$"install.packages(\"{name}\", repos = \"{repository}\")"]),
            new FeedTypeInstallCommand("renv", [$"renv::install(\"{name}@{version}\", repos = \"{repository}\")"]),
        ];
    }

    /// <summary>
    /// Marks text the web UI translates, for UiTextFacts to find.
    /// </summary>
    private static string UiText(string text)
    {
        return text;
    }
}
