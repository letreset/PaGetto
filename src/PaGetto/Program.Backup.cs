using System;
using System.IO;
using PaGetto.Core.Backup;
using McMaster.Extensions.CommandLineUtils;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace PaGetto;

public partial class Program
{
    /// <summary>
    /// The <c>backup</c>, <c>restore</c> and <c>check</c> commands.
    /// </summary>
    private static void AddBackupCommands(CommandLineApplication app, IHost host)
    {
        app.Command("backup", backup =>
        {
            backup.Description = "Writes the database (SQLite only) and the storage into one archive. The server may keep running.";
            var archive = backup.Argument("archive", "The archive to write (a .zip file that doesn't exist yet).").IsRequired();

            backup.OnExecuteAsync(async cancellationToken =>
            {
                if (File.Exists(archive.Value))
                {
                    await backup.Error.WriteLineAsync($"{archive.Value} exists already.");
                    return 1;
                }

                using var scope = host.Services.CreateScope();
                var service = scope.ServiceProvider.GetRequiredService<BackupService>();
                if (!service.IncludesDatabase)
                {
                    await backup.Out.WriteLineAsync(
                        "The database is not SQLite, so the archive holds the storage only. Back up the database with its own tools first.");
                }

                BackupManifest manifest;
                try
                {
                    await using var output = new FileStream(archive.Value, FileMode.CreateNew);
                    manifest = await service.CreateAsync(output, cancellationToken);
                }
                catch
                {
                    File.Delete(archive.Value);
                    throw;
                }

                await backup.Out.WriteLineAsync(
                    $"Wrote {archive.Value}: {(manifest.IncludesDatabase ? "the database and " : string.Empty)}{manifest.StorageFileCount} storage files.");
                if (manifest.SkippedStorageFileCount > 0)
                {
                    // Usually files deleted meanwhile, but the archive is incomplete either way.
                    await backup.Error.WriteLineAsync(
                        $"Skipped {manifest.SkippedStorageFileCount} storage files that could not be read (see the log).");
                    return 1;
                }

                return 0;
            });
        });

        app.Command("restore", restore =>
        {
            restore.Description = "Restores a backup written by the backup command. Stop the server first.";
            var archive = restore.Argument("archive", "The archive to restore.").IsRequired();
            var overwrite = restore.Option(
                "--overwrite",
                "Replace an existing SQLite database file, and storage files that have other content.",
                CommandOptionType.NoValue);

            restore.OnExecuteAsync(async cancellationToken =>
            {
                using var scope = host.Services.CreateScope();
                var service = scope.ServiceProvider.GetRequiredService<BackupService>();

                BackupRestoreResult result;
                try
                {
                    await using var input = File.OpenRead(archive.Value);
                    result = await service.RestoreAsync(input, overwrite.HasValue(), cancellationToken);
                }
                catch (Exception e) when (e is InvalidOperationException or InvalidDataException or FileNotFoundException)
                {
                    await restore.Error.WriteLineAsync(e.Message);
                    return 1;
                }

                if (!result.DatabaseRestored)
                {
                    await restore.Out.WriteLineAsync(
                        $"The backup holds no database (it was taken from a {result.Manifest.DatabaseType} server). Restore the database with its own tools.");
                }

                await restore.Out.WriteLineAsync(
                    $"Restored {(result.DatabaseRestored ? "the database and " : string.Empty)}{result.StorageFileCount} storage files.");
                if (result.ConflictingFiles.Count > 0)
                {
                    await restore.Error.WriteLineAsync(
                        $"Kept {result.ConflictingFiles.Count} storage files that already exist with other content (see the log). Use --overwrite to replace them.");
                    return 1;
                }

                return 0;
            });
        });

        app.Command("check", check =>
        {
            check.Description = "Reports package versions whose content is missing from the storage, and content of no package version.";

            check.OnExecuteAsync(async cancellationToken =>
            {
                using var scope = host.Services.CreateScope();
                var checker = scope.ServiceProvider.GetRequiredService<StorageConsistencyChecker>();
                var report = await checker.CheckAsync(cancellationToken);

                await check.Out.WriteLineAsync($"Missing content: {report.MissingContent.Count}");
                foreach (var item in report.MissingContent)
                {
                    await check.Out.WriteLineAsync($"  {item}");
                }

                await check.Out.WriteLineAsync($"Orphaned content: {report.OrphanedContent.Count}");
                foreach (var item in report.OrphanedContent)
                {
                    await check.Out.WriteLineAsync($"  {item}");
                }

                return report.IsConsistent ? 0 : 1;
            });
        });
    }
}
