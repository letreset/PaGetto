using System;
using System.Collections.Generic;
using Microsoft.Extensions.DependencyInjection;
using PaGetto.Core.Entities;
using PaGetto.Core.FeedTypes;

// The contract version this extension is built against; PaGetto refuses one it doesn't support.
[assembly: PaGettoExtension(PaGettoExtensionAttribute.CurrentContractVersion)]

namespace TemplateFeedType;

/// <summary>
/// A feed type for project templates: zip archives with a <c>template.json</c>.
/// </summary>
public sealed class TemplateFeedType : FeedTypeExtension
{
    /// <summary>
    /// Stored in the database with each feed, so it never changes.
    /// </summary>
    public const FeedType TypeValue = (FeedType)1000;

    public override FeedType Type => TypeValue;

    public override string Key => "Template";

    public override string DisplayName => "Template";

    public override IComparer<string> VersionComparer { get; } = Comparer<string>.Create(CompareVersions);

    public override string ConnectView => "_ConnectTemplate";

    public override void ConfigureServices(IServiceCollection services)
    {
        services.AddTransient<TemplatePackageService>();
    }

    public override string GetClientUrl(string feedUrl)
    {
        return feedUrl + "/templates";
    }

    public override FeedTypePackage ReadPackage(string manifestJson)
    {
        var manifest = TemplateManifest.ParseOrNull(manifestJson);

        return new FeedTypePackage
        {
            Name = manifest?.Name,
            License = manifest?.License,
            Links = manifest?.Homepage == null ? null : new Dictionary<string, string> { ["homepage"] = manifest.Homepage },
            Facts = manifest?.Author == null ? [] : [KeyValuePair.Create("Author", manifest.Author)],
        };
    }

    public override string GetDownloadUrl(string feedUrl, string name, string version)
    {
        return $"{GetClientUrl(feedUrl)}/{name}/{version}.zip";
    }

    public override IReadOnlyList<FeedTypeInstallCommand> GetInstallCommands(string feedUrl, string name, string version)
    {
        return [new FeedTypeInstallCommand("curl", [$"curl -O {GetDownloadUrl(feedUrl, name, version)}"])];
    }

    // Any string must be accepted; those that are no versions come first.
    private static int CompareVersions(string x, string y)
    {
        Version.TryParse(x, out var xVersion);
        Version.TryParse(y, out var yVersion);

        var result = Comparer<Version>.Default.Compare(xVersion, yVersion);
        return result != 0 ? result : string.CompareOrdinal(x, y);
    }
}
