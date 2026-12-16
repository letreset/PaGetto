using System;
using System.Globalization;
using System.IO;
using System.Linq;
using McMaster.Extensions.CommandLineUtils;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PaGetto.Core.Transfer;

namespace PaGetto;

public partial class Program
{
    /// <summary>
    /// The <c>bundle export</c> and <c>bundle import</c> commands.
    /// </summary>
    private static void AddBundleCommands(CommandLineApplication app, IHost host)
    {
        app.Command("bundle", bundle =>
        {
            bundle.Description = "Carries packages to a server without a network connection.";
            bundle.OnExecute(() =>
            {
                bundle.ShowHelp();
                return 1;
            });

            bundle.Command("export", export =>
            {
                export.Description = "Writes package versions into a bundle. The server may keep running.";
                var file = export.Argument("bundle", "The bundle to write (a .zip file that doesn't exist yet).").IsRequired();
                var feeds = export.Option("--feed", "The slug of a feed to export. Can be repeated; every feed by default.", CommandOptionType.MultipleValue);
                var packages = export.Option("--package", "A package to export. Can be repeated; every package by default.", CommandOptionType.MultipleValue);
                var since = export.Option("--since", "Only versions stored or changed since this UTC date or time, e.g. 2026-12-01.", CommandOptionType.SingleValue);

                export.OnExecuteAsync(async cancellationToken =>
                {
                    DateTime? changedSince = null;
                    if (since.HasValue())
                    {
                        if (!DateTime.TryParse(since.Value(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
                        {
                            await export.Error.WriteLineAsync($"'{since.Value()}' is not a date. Use e.g. 2026-12-01 or 2026-12-01T08:00.");
                            return 1;
                        }

                        changedSince = parsed;
                    }

                    if (File.Exists(file.Value))
                    {
                        await export.Error.WriteLineAsync($"{file.Value} exists already.");
                        return 1;
                    }

                    using var scope = host.Services.CreateScope();
                    var options = new BundleExportOptions { Feeds = feeds.Values, Packages = packages.Values, ChangedSinceUtc = changedSince };

                    BundleManifest manifest;
                    try
                    {
                        await using var output = new FileStream(file.Value, FileMode.CreateNew);
                        manifest = await scope.ServiceProvider.GetRequiredService<BundleService>().ExportAsync(options, output, cancellationToken);
                    }
                    catch (ArgumentException e)
                    {
                        File.Delete(file.Value);
                        await export.Error.WriteLineAsync(e.Message);
                        return 1;
                    }
                    catch
                    {
                        File.Delete(file.Value);
                        throw;
                    }

                    var versions = manifest.Feeds.Sum(f => f.Packages.Sum(p => p.Versions.Count));
                    await export.Out.WriteLineAsync($"Wrote {file.Value}: {versions} versions of {manifest.Feeds.Count(f => f.Packages.Count > 0)} feeds.");
                    foreach (var skipped in manifest.Skipped)
                    {
                        await export.Error.WriteLineAsync($"Left out, since some of its content is not stored: {skipped}");
                    }

                    return manifest.Skipped.Count == 0 ? 0 : 1;
                });
            });

            bundle.Command("import", import =>
            {
                import.Description = "Stores the versions of a bundle in the feeds of the same slug. The server may keep running.";
                var file = import.Argument("bundle", "The bundle to import.").IsRequired();
                var overwrite = import.Option("--overwrite", "Replace versions a feed has with other content.", CommandOptionType.NoValue);
                var createFeeds = import.Option("--create-feeds", "Create the feeds this server doesn't have.", CommandOptionType.NoValue);

                import.OnExecuteAsync(async cancellationToken =>
                {
                    using var scope = host.Services.CreateScope();
                    var options = new BundleImportOptions { Overwrite = overwrite.HasValue(), CreateFeeds = createFeeds.HasValue(), Actor = "command-line" };

                    BundleImportResult result;
                    try
                    {
                        await using var input = File.OpenRead(file.Value);
                        result = await scope.ServiceProvider.GetRequiredService<BundleService>().ImportAsync(input, options, cancellationToken);
                    }
                    catch (Exception e) when (e is InvalidDataException or FileNotFoundException)
                    {
                        await import.Error.WriteLineAsync(e.Message);
                        return 1;
                    }

                    foreach (var feed in result.CreatedFeeds)
                    {
                        await import.Out.WriteLineAsync($"Created feed {feed}.");
                    }

                    await import.Out.WriteLineAsync($"Added {result.Added} versions and updated {result.Updated}; {result.Unchanged} were there already.");
                    foreach (var conflict in result.Conflicts)
                    {
                        await import.Error.WriteLineAsync($"Kept, since the feed has it with other content (use --overwrite to replace it): {conflict}");
                    }

                    foreach (var failure in result.Failures)
                    {
                        await import.Error.WriteLineAsync($"Failed: {failure}");
                    }

                    return result.Conflicts.Count + result.Failures.Count == 0 ? 0 : 1;
                });
            });
        });
    }
}
